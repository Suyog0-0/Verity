"""Phase 0 integration check. Read-only. Never prints secrets.

Run from the repo root:  uv run --project worker python scripts/check_setup.py
Each check prints PASS, FAIL, BLOCKED (a credential in .env is missing) or UNAVAILABLE
(the provider is overloaded: HTTP 503/504). Exit code: 0 only if every check passed,
1 if anything failed, 2 if nothing failed but something was blocked or unavailable.
"""
from __future__ import annotations

import json
import os
import smtplib
import ssl
import sys
from pathlib import Path

import httpx
from dotenv import load_dotenv
from pydantic import BaseModel, ValidationError

ROOT = Path(__file__).resolve().parents[1]
load_dotenv(ROOT / ".env")

PLACEHOLDER_MARKERS = ("your-", "YOUR-", "xxxx")
results: list[tuple[str, str, str]] = []


def env(name: str) -> str | None:
    value = os.environ.get(name, "").strip()
    return None if not value or any(m in value for m in PLACEHOLDER_MARKERS) else value


def describe(exc: Exception) -> str:
    """Error class plus HTTP code/status. Never the message, which can echo request details."""
    return f"{type(exc).__name__} {getattr(exc, 'code', '') or ''} {getattr(exc, 'status', '') or ''}".strip()


def overloaded(exc: Exception) -> bool:
    return getattr(exc, "code", None) in (503, 504)


def record(check: str, status: str, detail: str) -> None:
    results.append((check, status, detail))
    print(f"[{status:11}] {check}: {detail}", flush=True)


class Probe(BaseModel):
    """The structured reply every model must produce."""
    ok: bool
    answer: int


PROMPT = 'Return JSON only: {"ok": true, "answer": <the value of 2+3>}'


def valid_probe(text: str) -> bool:
    try:
        probe = Probe.model_validate_json(text)
    except ValidationError:
        return False
    return probe.ok and probe.answer == 5


# ---------- Supabase ----------
def check_jwks() -> None:
    url = env("SUPABASE_JWKS_URL") or "https://jhcjobfdlledimlbcoie.supabase.co/auth/v1/.well-known/jwks.json"
    keys = httpx.get(url, timeout=15).raise_for_status().json()["keys"]
    algs = sorted({k.get("alg") for k in keys})
    record("supabase.jwks", "PASS" if "ES256" in algs else "FAIL", f"{len(keys)} key(s), algorithms {algs}")


def check_postgres() -> None:
    url = env("DATABASE_URL")
    if not url:
        return record("supabase.postgres", "BLOCKED", "DATABASE_URL not set in .env")
    import psycopg

    # The Supabase pooler drops startup "options", so read-only is set per transaction
    # (psycopg then sends BEGIN READ ONLY). sslmode=require refuses an unencrypted link.
    with psycopg.connect(url, connect_timeout=15, sslmode="require") as conn:
        conn.read_only = True
        version, user, num = conn.execute(
            "select version(), current_user, current_setting('server_version_num')"
        ).fetchone()
        # pg_stat_ssl would describe the pooler->database hop; this is our own link.
        ssl_on = bool(conn.pgconn.ssl_in_use)
        read_only = conn.execute("show transaction_read_only").fetchone()[0]
        tables = conn.execute(
            """select table_schema || '.' || table_name from information_schema.tables
               where table_schema not in ('pg_catalog','information_schema') and table_schema not like 'pg\\_%'
               and table_schema in ('public','app','analytics','ask','worker_api')
               order by 1 limit 50"""
        ).fetchall()
    record("supabase.postgres_ssl", "PASS" if ssl_on and read_only == "on" else "FAIL", f"client link ssl={ssl_on} (sslmode=require); transaction read-only={read_only}")
    record("supabase.postgres", "PASS", f"{version.split(' on ')[0]} (server_version_num {num}) as {user}")
    record("supabase.tables", "PASS", f"{len(tables)} app-visible table(s): {[t[0] for t in tables] or 'none'}")


def check_storage() -> None:
    key, secret = env("SUPABASE_S3_ACCESS_KEY_ID"), env("SUPABASE_S3_SECRET_ACCESS_KEY")
    if not (key and secret):
        return record("supabase.storage_s3", "BLOCKED", "S3 access keys not set in .env")
    import boto3
    from botocore.config import Config

    s3 = boto3.client(
        "s3",
        endpoint_url=env("SUPABASE_S3_ENDPOINT"),
        region_name=env("SUPABASE_S3_REGION"),
        aws_access_key_id=key,
        aws_secret_access_key=secret,
        config=Config(s3={"addressing_style": "path"}, connect_timeout=15, read_timeout=15),
    )
    names = [b["Name"] for b in s3.list_buckets().get("Buckets", [])]
    record("supabase.storage_s3", "PASS", f"list_buckets ok: {names or 'no buckets yet'}")


# ---------- Models ----------
def gemini_call(client, model: str) -> tuple[bool, str]:
    from google.genai import types

    resp = client.models.generate_content(
        model=model,
        contents=PROMPT,
        config=types.GenerateContentConfig(
            response_mime_type="application/json", temperature=0, max_output_tokens=1024  # thinking models spend tokens before answering
        ),
    )
    return valid_probe(resp.text or ""), resp.model_version or model


def ollama_call(model: str) -> tuple[bool, str]:
    base = env("OLLAMA_BASE_URL") or "http://localhost:11434"
    r = httpx.post(
        f"{base}/api/chat",
        json={
            "model": model,
            "messages": [{"role": "user", "content": PROMPT}],
            "format": Probe.model_json_schema(),
            "think": False,
            "stream": False,
            "keep_alive": 0,  # unload right away so Spark gets the memory back
            "options": {"num_ctx": 4096, "temperature": 0},
        },
        timeout=180,
    )
    r.raise_for_status()
    return valid_probe(r.json()["message"]["content"]), r.json().get("model", model)


def call_model(entry: str, gemini_client) -> tuple[bool, str]:
    if entry.startswith("ollama:"):
        return ollama_call(entry.removeprefix("ollama:"))
    if gemini_client is None:
        raise RuntimeError("GEMINI_API_KEY not set")
    return gemini_call(gemini_client, entry)


def check_models() -> None:
    chain = (env("MODEL_CHAIN") or "gemini-helium,gemini-3.8-flash,ollama:mimo-v2.6:9b").split(",")
    key = env("GEMINI_API_KEY")
    client = None
    if key:
        from google import genai

        from google.genai import types

        # 30 s per call, one retry: a busy model fails fast and the chain moves on.
        client = genai.Client(api_key=key, http_options=types.HttpOptions(
            timeout=30_000, retry_options=types.HttpRetryOptions(attempts=2)))
        listed = {m.name.removeprefix("models/") for m in client.models.list()}
        for model in [c for c in chain if not c.startswith("ollama:")]:
            record(f"gemini.list.{model}", "PASS" if model in listed else "FAIL",
                   "listed by the API" if model in listed else "NOT in the live model list")
    else:
        record("gemini", "BLOCKED", "GEMINI_API_KEY not set in .env")

    tags = httpx.get(f"{env('OLLAMA_BASE_URL') or 'http://localhost:11434'}/api/tags", timeout=10).raise_for_status().json()
    local = {m["name"] for m in tags.get("models", [])}
    for entry in chain:
        if entry.startswith("ollama:") and entry.removeprefix("ollama:") not in local:
            record(f"ollama.{entry}", "FAIL", "model not installed")

    for entry in chain:
        if not entry.startswith("ollama:") and client is None:
            continue
        try:
            ok, answered_by = call_model(entry, client)
            record(f"model.{entry}", "PASS" if ok else "FAIL",
                   f"answered by {answered_by}; structured output {'valid' if ok else 'INVALID'}")
        except Exception as exc:
            record(f"model.{entry}", "UNAVAILABLE" if overloaded(exc) else "FAIL", describe(exc))

    # Fallback: a deliberately invalid first entry must fail, then the chain moves on.
    invalid = "gemini-verity-invalid-model" if client else "ollama:verity-invalid-model"
    attempts = []
    for entry in [invalid, *chain]:
        if not entry.startswith("ollama:") and client is None:
            attempts.append(f"{entry}=skipped(no key)")
            continue
        try:
            ok, answered_by = call_model(entry, client)
        except Exception as exc:
            attempts.append(f"{entry}={describe(exc)}")
            continue
        if ok:
            record("model.fallback", "PASS",
                   f"{' -> '.join(attempts)} -> answered by {answered_by} (validated)")
            return
        attempts.append(f"{entry}=invalid-output")
    record("model.fallback", "FAIL", " -> ".join(attempts))


# ---------- Email ----------
def check_smtp() -> None:
    user, password = env("SMTP_USER"), env("SMTP_APP_PASSWORD")
    if not (user and password):
        return record("gmail.smtp_login", "BLOCKED", "SMTP_USER / SMTP_APP_PASSWORD not set in .env")
    try:
        with smtplib.SMTP(env("SMTP_HOST") or "smtp.gmail.com", int(env("SMTP_PORT") or 587), timeout=20) as smtp:
            smtp.ehlo()
            smtp.starttls(context=ssl.create_default_context())
            smtp.ehlo()
            smtp.login(user, password)  # login only: no message is sent
        record("gmail.smtp_login", "PASS", "STARTTLS + login succeeded (no email sent)")
    except smtplib.SMTPAuthenticationError as exc:
        record("gmail.smtp_login", "FAIL", f"authentication rejected (code {exc.smtp_code})")


def main() -> int:
    for check in (check_jwks, check_postgres, check_storage, check_models, check_smtp):
        try:
            check()
        except Exception as exc:
            record(check.__name__.removeprefix("check_"), "FAIL", describe(exc))
    counts = {s: sum(1 for _, st, _ in results if st == s) for s in ("PASS", "FAIL", "BLOCKED", "UNAVAILABLE")}
    print(json.dumps(counts))
    if counts["FAIL"]:
        return 1
    return 2 if counts["BLOCKED"] or counts["UNAVAILABLE"] else 0


# Self-check for the error classification (no network): python scripts/check_setup.py --self-test
def _self_test() -> None:
    class E(Exception):
        def __init__(self, code, status):
            self.code, self.status = code, status
    assert overloaded(E(503, "UNAVAILABLE")) and overloaded(E(504, "DEADLINE_EXCEEDED"))
    assert not overloaded(E(400, "INVALID_ARGUMENT")) and not overloaded(E(403, "PERMISSION_DENIED"))
    assert not overloaded(ValueError("x"))
    assert describe(E(503, "UNAVAILABLE")) == "E 503 UNAVAILABLE" and describe(ValueError("secret")) == "ValueError"
    print("self-test ok")


if __name__ == "__main__":
    if "--self-test" in sys.argv:
        _self_test()
    else:
        sys.exit(main())
