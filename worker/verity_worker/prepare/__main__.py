"""Runs the preparation engine.

    python -m verity_worker.prepare                     stay running; Postgres wakes it when a batch is finished
    python -m verity_worker.prepare --once              prepare what's waiting now, then stop
    python -m verity_worker.prepare --batch BATCH_ID    prepare that one batch or nothing at all, then stop
    python -m verity_worker.prepare --local IN OUT      prepare a folder of CSVs without any database or Storage

Nothing here polls: between runs it sleeps until Postgres wakes it, or until a retry is due.
"""
from __future__ import annotations

import hashlib
import json
import logging
import os
import shutil
import sys
import time
import uuid
from datetime import date
from pathlib import Path

import psycopg
from dotenv import dotenv_values, find_dotenv
from psycopg.types.json import Jsonb

from ..llm import ModelService
from ..notify import connect
from .engine import LostClaim, Run, prepare
from .sandbox import Sandbox

log = logging.getLogger("verity.prepare")
BUCKET = "verity-data"
MODEL_SETTINGS = ("MODEL_CHAIN", "GEMINI_API_KEY", "OLLAMA_BASE_URL")
SERVER_SETTINGS = ("VERITY_WORKER_DB", "SUPABASE_S3_ENDPOINT", "SUPABASE_S3_REGION", "SUPABASE_S3_ACCESS_KEY_ID", "SUPABASE_S3_SECRET_ACCESS_KEY")


def settings(names: tuple[str, ...]) -> dict[str, str]:
    """Only the named settings. The data seed, the answer key's folder and other passwords are never picked up."""
    file = dotenv_values(find_dotenv(usecwd=True))
    found = {n: os.environ.get(n) or file.get(n) or "" for n in names}
    if missing := [n for n in names if not found[n] and n not in ("GEMINI_API_KEY", "OLLAMA_BASE_URL")]:
        sys.exit(f"Not set: {', '.join(missing)}. See .env.example.")
    return found


class DbRecords:
    """Writes through the database's functions, which check on every call that this worker still holds the run."""

    def __init__(self, conn: psycopg.Connection, run_id, token):
        self.conn, self.run_id, self.token = conn, run_id, token

    def _call(self, function: str, *args) -> str:
        marks = ", ".join(["%s"] * (len(args) + 2))
        answer = self.conn.execute(f"select worker_api.{function}({marks}) as r", (self.run_id, self.token, *args)).fetchone()["r"]
        if answer in ("lost_claim", "superseded"):
            raise LostClaim(answer)
        return answer

    def advance(self, result, following):
        self._call("advance_run", Jsonb(result), following)
        log.info("run %s: %s", self.run_id, following)

    def heartbeat(self):
        self._call("heartbeat_run")

    def finish(self, status, code, message, result, report=None, artifacts=None):
        optional = [None if x is None else Jsonb(x) for x in (result, report, artifacts)]
        try:
            return self._call("finish_run", status, code, message, *optional)
        except LostClaim as lost:
            return str(lost)


class S3Files:
    def __init__(self, env: dict, prefix: str = ""):
        import boto3
        from botocore.config import Config

        self.prefix = prefix
        self.s3 = boto3.client("s3", endpoint_url=env["SUPABASE_S3_ENDPOINT"], region_name=env["SUPABASE_S3_REGION"],
                               aws_access_key_id=env["SUPABASE_S3_ACCESS_KEY_ID"], aws_secret_access_key=env["SUPABASE_S3_SECRET_ACCESS_KEY"],
                               config=Config(s3={"addressing_style": "path"}, connect_timeout=15, read_timeout=60, retries={"max_attempts": 3},
                                             request_checksum_calculation="when_required", response_checksum_validation="when_required"))

    def read(self, path):
        yield from self.s3.get_object(Bucket=BUCKET, Key=path)["Body"].iter_chunks(2**20)

    def write(self, name, source):
        key = f"{self.prefix}/{name}"
        with source.open("rb") as body:
            self.s3.put_object(Bucket=BUCKET, Key=key, Body=body, ContentType="text/csv")
        return key


def prepare_claimed(conn: psycopg.Connection, row: dict, files_for, models: ModelService, sandbox: Sandbox) -> str:
    run = Run(str(row["run_id"]), str(row["owner_id"]), str(row["batch_id"]), row["revision"], row["attempt"], row["sealed_on"].isoformat(),
              row["expected_datasets"], row["files"] or [], row["plan"], row["plan_hash"])
    # The owner first, so every user's results sit under their own prefix. The attempt keeps a stopped worker's files apart.
    prefix = f"preparation/{run.owner_id}/{run.batch_id}/r{run.revision}/{run.run_id}/{run.attempt}"
    log.info("run %s: batch %s revision %s, attempt %s", run.run_id, run.batch_id, run.revision, run.attempt)
    status = prepare(run, DbRecords(conn, row["run_id"], row["claim_token"]), files_for(prefix), models, sandbox)
    log.info("run %s: %s", run.run_id, status)
    return status


def drain(conn: psycopg.Connection, files_for, models: ModelService, sandbox: Sandbox) -> int:
    """Prepare every batch that is due, one at a time."""
    done = 0
    while row := conn.execute("select * from worker_api.claim_run()").fetchone():
        prepare_claimed(conn, row, files_for, models, sandbox)
        done += 1
    return done


def prepare_batch(conn: psycopg.Connection, batch: uuid.UUID, files_for, models: ModelService, sandbox: Sandbox) -> str | None:
    """One attempt at this batch only. None = the database had nothing to hand over for it, and no other batch is tried."""
    row = conn.execute("select * from worker_api.claim_batch_run(%s)", (batch,)).fetchone()
    return prepare_claimed(conn, row, files_for, models, sandbox) if row else None


def serve(url: str, channel: str, next_at: str, work) -> None:
    """Run work(conn) now, whenever Postgres notifies the channel, and whenever a retry is due."""
    delay = 1
    while True:
        started = time.monotonic()
        try:
            with connect(url) as conn:
                conn.execute(f"listen {channel}")  # before the first look, so nothing slips in between
                log.info("waiting for work")
                while True:
                    work(conn)
                    wait = conn.execute(f"select extract(epoch from worker_api.{next_at}() - now())::float8 as s").fetchone()["s"]
                    for _ in conn.notifies(timeout=None if wait is None else max(wait, 1), stop_after=1):
                        pass
        except psycopg.OperationalError as exc:
            delay = 1 if time.monotonic() - started > 300 else min(delay * 2, 300)
            log.warning("database connection lost (%s); reconnecting in %ss", type(exc).__name__, delay)
            time.sleep(delay)


class LocalRun:
    """Records and files for --local: prints each stage and writes everything to one folder."""

    def __init__(self, out: Path):
        self.out = out
        out.mkdir(parents=True, exist_ok=True)

    def advance(self, result, following):
        print(f"→ {following}")

    def heartbeat(self):
        pass

    def finish(self, status, code, message, result, report=None, artifacts=None):
        (self.out / "report.json").write_text(json.dumps({"status": status, "code": code, "message": message, "report": report}, indent=2))
        print(f"→ {status}" + (f" ({code}): {message}" if code else ""))
        return status

    def read(self, path):
        with open(path, "rb") as f:
            while block := f.read(2**20):
                yield block

    def write(self, name, source):
        return str(shutil.copy(source, self.out / name))


def local(source: Path, out: Path, models: ModelService, sandbox: Sandbox) -> str:
    files = [{"dataset": p.stem, "uploadId": p.name, "path": str(p), "sha256": hashlib.sha256(p.read_bytes()).hexdigest(),
              "sizeBytes": p.stat().st_size, "accepted": True} for p in sorted(source.glob("*.csv")) if p.stem in ("customers", "policies", "claims")]
    run = Run(str(uuid.uuid4()), "local", "local", 1, 1, date.today().isoformat(), [f["dataset"] for f in files], files)
    folder = LocalRun(out)
    return prepare(run, folder, folder, models, sandbox)


def main() -> int:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s")
    args = sys.argv[1:]
    batch = None
    if "--batch" in args:
        if args[0] != "--batch" or len(args) != 2:
            sys.exit(__doc__)
        try:
            batch = uuid.UUID(args[1])
        except ValueError:
            sys.exit("--batch needs a full batch ID, such as 123e4567-e89b-12d3-a456-426614174000. Nothing was claimed.")
    elif args[:1] == ["--local"] and len(args) == 3:
        status = local(Path(args[1]), Path(args[2]), ModelService.from_env(settings(MODEL_SETTINGS)), Sandbox())
        return 0 if status == "ready_for_review" else 1
    elif args not in ([], ["--once"]):
        sys.exit(__doc__)
    env = settings(SERVER_SETTINGS + MODEL_SETTINGS)
    models, sandbox = ModelService.from_env(env), Sandbox()
    try:
        if batch:
            with connect(env["VERITY_WORKER_DB"]) as conn:
                status = prepare_batch(conn, batch, lambda prefix: S3Files(env, prefix), models, sandbox)
            print(f"Batch {batch}: {status}" if status else f"Batch {batch} has nothing to prepare now: it doesn't exist, isn't finished, "
                  "is already being prepared, is waiting to retry, or already has a result. No other batch was touched.")
            return 0 if status == "ready_for_review" else 1
        if args:
            with connect(env["VERITY_WORKER_DB"]) as conn:
                print(f"{drain(conn, lambda prefix: S3Files(env, prefix), models, sandbox)} run(s) finished")
        else:
            serve(env["VERITY_WORKER_DB"], "verity_prepare", "next_run_at", lambda conn: drain(conn, lambda prefix: S3Files(env, prefix), models, sandbox))
    except KeyboardInterrupt:
        return 1 if batch else 0
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
