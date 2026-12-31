"""Runs the preparation engine.

    python -m verity_worker.prepare                     stay running; Postgres wakes it when a batch is finished
    python -m verity_worker.prepare --once              prepare what's waiting now, then stop
    python -m verity_worker.prepare --batch BATCH_ID    prepare that one batch or nothing at all, then stop
    python -m verity_worker.prepare --local IN OUT      plan a folder of CSVs without any database or Storage, and write OUT/plan.json
    python -m verity_worker.prepare --local IN OUT --approve HASH    go on with OUT/plan.json, then with OUT/output.json, if that is its fingerprint

A run stops when it needs a person: for answers, for approval of the exact plan, then for approval of the exact cleaned files.
Nothing is cleaned before the first approval, and nothing is checked by Great Expectations before the second.

Between runs it sleeps until Postgres wakes it or a retry is due, and looks once a minute in case a wake-up was lost.
"""
from __future__ import annotations

import hashlib
import json
import logging
import os
import shutil
import sys
import uuid
from datetime import date
from pathlib import Path

import psycopg
from dotenv import dotenv_values, find_dotenv
from psycopg.types.json import Jsonb

from ..service import connect, refuse_hosted, serve, stopping
from .engine import LostClaim, Run, prepare
from .sandbox import Sandbox

log = logging.getLogger("verity.prepare")
BUCKET = "verity-data"
FINE = ("ready_for_review", "awaiting_answers", "awaiting_approval", "awaiting_output_review")
SERVER_SETTINGS = ("VERITY_WORKER_DB", "SUPABASE_S3_ENDPOINT", "SUPABASE_S3_REGION", "SUPABASE_S3_ACCESS_KEY_ID", "SUPABASE_S3_SECRET_ACCESS_KEY")


def settings(names: tuple[str, ...]) -> dict[str, str]:
    """Only the named settings. The data seed, the answer key's folder and other passwords are never picked up."""
    file = dotenv_values(find_dotenv(usecwd=True))
    found = {n: os.environ.get(n) or file.get(n) or "" for n in names}
    if missing := [n for n in names if not found[n]]:
        sys.exit(f"Not set: {', '.join(missing)}. See .env.example.")
    refuse_hosted(found)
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

    def ask(self, questions):
        self._call("ask_questions", Jsonb(questions))

    def suggestions(self):
        return self._call("run_suggestions")

    def propose(self, plan, facts):
        self._call("propose_plan", Jsonb(plan), Jsonb(facts))

    def review(self, manifest, digest, artifacts):
        self._call("submit_output", Jsonb(manifest), digest, Jsonb(artifacts))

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


def prepare_claimed(conn: psycopg.Connection, row: dict, files_for, sandbox: Sandbox) -> str:
    run = Run(str(row["run_id"]), str(row["owner_id"]), str(row["batch_id"]), row["revision"], row["attempt"], row["sealed_on"].isoformat(),
              row["expected_datasets"], row["files"] or [], row["plan"], row["plan_hash"], row["profile"], row["questions"], row["approval"])
    # The owner first, so every user's results sit under their own prefix. The attempt keeps a stopped worker's files apart.
    prefix = f"preparation/{run.owner_id}/{run.batch_id}/r{run.revision}/{run.run_id}/{run.attempt}"
    log.info("run %s: batch %s revision %s, attempt %s", run.run_id, run.batch_id, run.revision, run.attempt)
    status = prepare(run, DbRecords(conn, row["run_id"], row["claim_token"]), files_for(prefix), sandbox)
    log.info("run %s: %s", run.run_id, status)
    return status


def drain(conn: psycopg.Connection, files_for, sandbox: Sandbox) -> int:
    """Prepare every batch that is due, one at a time."""
    done = 0
    while not stopping.is_set() and (row := conn.execute("select * from worker_api.claim_run()").fetchone()):
        prepare_claimed(conn, row, files_for, sandbox)
        done += 1
    return done


def prepare_batch(conn: psycopg.Connection, batch: uuid.UUID, files_for, sandbox: Sandbox) -> str | None:
    """One attempt at this batch only. None = the database had nothing to hand over for it, and no other batch is tried."""
    row = conn.execute("select * from worker_api.claim_batch_run(%s)", (batch,)).fetchone()
    return prepare_claimed(conn, row, files_for, sandbox) if row else None


class LocalRun:
    """Records and files for --local: prints each stage and writes everything to one folder."""

    def __init__(self, out: Path):
        self.out = out
        out.mkdir(parents=True, exist_ok=True)

    def advance(self, result, following):
        if following == "generating_rules":
            (self.out / "profile.json").write_text(json.dumps(result))
        print(f"→ {following}")

    def heartbeat(self):
        pass

    def suggestions(self):
        return []

    def propose(self, plan, facts):
        (self.out / "plan.json").write_text(json.dumps({**plan, "facts": facts}, indent=2))
        print(f"→ awaiting_approval: read {self.out / 'plan.json'}, then run the same command with --approve {plan['hash']}")

    def review(self, manifest, digest, artifacts):
        (self.out / "output.json").write_text(json.dumps({"hash": digest, "manifest": manifest, "artifacts": artifacts}, indent=2))
        print(f"→ awaiting_output_review: read the cleaned files in {self.out}, then run the same command with --approve {digest}")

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


def local(source: Path, out: Path, sandbox: Sandbox, approve: str | None = None) -> str:
    """Nobody can answer here, so nothing is asked and every unclear value is set aside. Approving names the plan, then the result, by its fingerprint."""
    files = [{"dataset": p.stem, "uploadId": p.name, "path": str(p), "sha256": hashlib.sha256(p.read_bytes()).hexdigest(),
              "sizeBytes": p.stat().st_size, "accepted": True} for p in sorted(source.glob("*.csv")) if p.stem in ("customers", "policies", "claims")]
    folder = LocalRun(out)
    seen = json.loads((out / "profile.json").read_text()) if approve else None
    frozen = json.loads((out / "plan.json").read_text()) if approve else {"plan": None, "hash": None}
    output = json.loads((out / "output.json").read_text()) if approve and (out / "output.json").exists() else {"hash": None}
    second = approve is not None and approve == output["hash"]
    approval = {"planHash": frozen["hash"] if second else approve, "planVersion": frozen["plan"]["version"], "inputs": frozen["plan"]["inputs"],
                "output": output if second else None} if approve else None
    run = Run(output["manifest"]["run"] if second else str(uuid.uuid4()), "local", "local", 1, 1, date.today().isoformat(), [f["dataset"] for f in files], files,
              frozen["plan"], frozen["hash"], seen, [], approval)
    return prepare(run, folder, folder, sandbox)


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
    elif args[:1] == ["--local"] and (len(args) == 3 or len(args) == 5 and args[3] == "--approve"):
        status = local(Path(args[1]), Path(args[2]), Sandbox(), args[4] if len(args) == 5 else None)
        return 0 if status in FINE else 1
    elif args not in ([], ["--once"]):
        sys.exit(__doc__)
    env = settings(SERVER_SETTINGS)
    sandbox = Sandbox()
    try:
        if batch:
            with connect(env["VERITY_WORKER_DB"]) as conn:
                status = prepare_batch(conn, batch, lambda prefix: S3Files(env, prefix), sandbox)
            print(f"Batch {batch}: {status}" if status else f"Batch {batch} has nothing to prepare now: it doesn't exist, isn't finished, "
                  "is already being prepared, is waiting for you or to retry, or already has a result. No other batch was touched.")
            return 0 if status in FINE else 1
        if args:
            with connect(env["VERITY_WORKER_DB"]) as conn:
                print(f"{drain(conn, lambda prefix: S3Files(env, prefix), sandbox)} run(s) finished")
        else:
            serve("prepare", env["VERITY_WORKER_DB"], "verity_prepare", "next_run_at", lambda conn: drain(conn, lambda prefix: S3Files(env, prefix), sandbox))
    except KeyboardInterrupt:
        return 1 if batch else 0
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
