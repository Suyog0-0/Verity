"""Phase 0 integration check. Read-only. Never prints secrets.

Run from the repo root:  VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/check_setup.py
Each check prints PASS, FAIL, BLOCKED (a credential in .env is missing) or UNAVAILABLE
(the provider is overloaded: HTTP 503/504). Exit code: 0 only if every check passed,
1 if anything failed, 2 if nothing failed but something was blocked or unavailable.
"""
from __future__ import annotations

import asyncio
import json
import os
import smtplib
import ssl
import sys
from pathlib import Path

import httpx
from dotenv import load_dotenv
from pydantic import BaseModel, field_validator

from hosted import refuse_unless_allowed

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
    """The structured reply every model must produce. Checked by the model service, like any schema."""
    ok: bool
    answer: int

    @field_validator("answer")
    @classmethod
    def must_be_five(cls, value: int) -> int:
        if value != 5:
            raise ValueError("2+3 must be 5")
        return value


PROMPT = 'Synthetic setup check. Return JSON only: {"ok": true, "answer": <the value of 2+3>}'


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
    # (psycopg then sends BEGIN READ ONLY). verify-full also checks that the server really is Supabase.
    with psycopg.connect(url, connect_timeout=15, sslmode="verify-full", sslrootcert=ROOT / "supabase/prod-ca-2021.crt") as conn:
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
    record("supabase.postgres_ssl", "PASS" if ssl_on and read_only == "on" else "FAIL", f"client link ssl={ssl_on} (verify-full); transaction read-only={read_only}")
    for name in ("VERITY_API_DB", "VERITY_WORKER_DB", "VERITY_READER_DB"):
        if value := env(name):
            strict = "sslmode=verify-full" in value or "SSL Mode=VerifyFull" in value
            record(f"supabase.{name.lower()}_ssl", "PASS" if strict else "FAIL", "checks the server's certificate" if strict else "must use verify-full; see provision_db_roles.py")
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


# ---------- Models: through the same module the worker uses ----------
sys.path.insert(0, str(ROOT / "worker"))
from verity_worker.llm import (AllModelsUnavailable, ErrorKind, GeminiProvider, ModelService,  # noqa: E402
                               OllamaProvider, parse_chain)

# External or local-availability problems: not a pass, but not our bug either.
NOT_OUR_FAULT = {ErrorKind.UNAVAILABLE.value, ErrorKind.TIMEOUT.value, ErrorKind.RATE_LIMITED.value}


def run_chain(chain, providers):
    try:
        return asyncio.run(ModelService(chain, providers).generate(PROMPT, Probe)), None
    except AllModelsUnavailable as exc:
        return None, exc


def check_models() -> None:
    chain_text = env("MODEL_CHAIN")
    if not chain_text:
        return record("models", "BLOCKED", "MODEL_CHAIN not set in .env")
    chain = parse_chain(chain_text)
    key, base = env("GEMINI_API_KEY"), env("OLLAMA_BASE_URL")
    providers = {"gemini": GeminiProvider(key), "ollama": OllamaProvider(base)}

    if key:
        from google import genai

        lister = genai.Client(api_key=key)  # keep a reference: a collected client closes mid-listing
        listed = {m.name.removeprefix("models/") for m in lister.models.list()}
        for provider, model in chain:
            if provider == "gemini":
                record(f"gemini.list.{model}", "PASS" if model in listed else "FAIL",
                       "listed by the API" if model in listed else "NOT in the live model list")

    for provider, model in chain:
        if provider == "gemini" and not key:
            record(f"model.{model}", "BLOCKED", "GEMINI_API_KEY not set in .env")
            continue
        if provider == "ollama" and not base:
            record(f"model.ollama:{model}", "BLOCKED", "OLLAMA_BASE_URL not set (expected in the cloud)")
            continue
        name = f"model.{model}" if provider == "gemini" else f"model.ollama:{model}"
        result, failure = run_chain([(provider, model)], providers)
        if result:
            record(name, "PASS", f"answered by {result.model}; structured output valid ({result.calls} call(s))")
        else:
            last = failure.attempts[-1]
            status = "UNAVAILABLE" if last.outcome in NOT_OUR_FAULT else "FAIL"
            record(name, status, ", ".join(f"{a.outcome}" + (f" {a.status}" if a.status else "") for a in failure.attempts))

    # Fallback: a deliberately unknown first model must fail, then the real chain takes over.
    invalid = ("gemini", "gemini-verity-invalid-model") if key else ("ollama", "verity-invalid-model")
    result, failure = run_chain([invalid, *chain], providers)
    attempts = (result or failure).attempts
    trail = " -> ".join(f"{a.model}={a.outcome}" + (f" {a.status}" if a.status else "") for a in attempts)
    if result and attempts[0].outcome == ErrorKind.MODEL_NOT_FOUND.value:
        record("model.fallback", "PASS", f"{trail} (validated)")
    else:
        record("model.fallback", "FAIL", trail)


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
        refuse_unless_allowed()
        sys.exit(main())
