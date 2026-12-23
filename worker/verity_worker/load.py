"""Loads approved batches into analytics.

    python -m verity_worker.load                     stay running; Postgres wakes it when a result is approved
    python -m verity_worker.load --once              load what's waiting now, then stop
    python -m verity_worker.load --batch BATCH_ID    load that one batch or nothing at all, then stop

It can only load what a person approved: the database hands over the approved files with their fingerprints, and
decides for itself, in one transaction, whether every row goes in or none does.
"""
from __future__ import annotations

import csv
import hashlib
import io
import logging
import re
import sys
import uuid
from collections.abc import Iterator
from datetime import date
from itertools import batched

import psycopg
from psycopg.types.json import Jsonb

from .prepare.__main__ import SERVER_SETTINGS, S3Files, settings
from .prepare.plan import CHECKS
from .service import connect, go_on, serve, stopping

log = logging.getLogger("verity.load")
ROWS_PER_CALL = 5000


class Refused(Exception):
    """The file isn't what was approved, or breaks the contract. Trying again wouldn't help."""


def valid(value: str, spec: dict) -> bool:
    """The same contract preparation validated against (worker/rules/checks.json), checked again before anything is loaded."""
    kind = spec["kind"]
    if kind == "category":
        return value in spec["values"]
    if kind == "date":
        try:
            return bool(re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}", value)) and bool(date.fromisoformat(value))
        except ValueError:
            return False
    pattern = {"id": spec.get("pattern"), "integer": r"-?[0-9]{1,9}", "number": r"-?[0-9]{1,12}(\.[0-9]+)?"}[kind]
    return bool(re.fullmatch(pattern, value)) and (kind == "id" or spec["min"] <= float(value) <= spec.get("max", float("inf")))


def rows_of(dataset: str, body: bytes) -> Iterator[dict]:
    """Row by row, so a large file doesn't fill the memory, or Refused. Messages name the column and row but never quote a value."""
    columns = CHECKS["datasets"][dataset]["columns"]
    try:
        reader = csv.reader(io.StringIO(body.decode("utf-8"), newline=""), strict=True)
        if next(reader, None) != [*columns, "source_row"]:
            raise Refused(f"The {dataset} file doesn't have the expected columns.")
        for n, values in enumerate(reader, 1):
            row = dict(zip([*columns, "source_row"], values))
            bad = "number of values" if len(values) != len(columns) + 1 else next(
                (c for c, spec in columns.items() if not valid(row[c], spec)), "" if re.fullmatch("[1-9][0-9]{0,8}", row["source_row"]) else "source_row")
            if bad:
                raise Refused(f"Row {n} of the {dataset} file has an unexpected {bad}.")
            yield row
    except (UnicodeDecodeError, csv.Error) as exc:
        raise Refused(f"The {dataset} file isn't valid CSV.") from exc


def load_claimed(conn: psycopg.Connection, row: dict, files) -> str:
    def call(function: str, *args) -> str:
        marks = ", ".join(["%s"] * (len(args) + 2))
        return conn.execute(f"select worker_api.{function}({marks}) as r", (row["load_id"], row["claim_token"], *args)).fetchone()["r"]

    log.info("load %s: batch %s, attempt %s", row["load_id"], row["batch_id"], row["attempt"])
    try:
        for file in row["files"]:
            if not file["name"].endswith(".clean.csv"):
                continue  # rows that were set aside are never loaded
            body = b"".join(files.read(file["path"]))
            if hashlib.sha256(body).hexdigest() != file["sha256"]:
                raise Refused("A stored file is not the one that was approved.")
            dataset = file["name"].removesuffix(".clean.csv")
            for some in batched(rows_of(dataset, body), ROWS_PER_CALL):
                go_on()
                if (answer := call("stage_rows", dataset, Jsonb(some))) != "ok":
                    return answer  # another worker has it, or the batch was revised
        status = call("load_batch")
    except Refused as exc:
        status = call("finish_load", "failed", "file_refused", f"{exc} Nothing was loaded.")
    except psycopg.OperationalError:
        raise  # the claim runs out by itself and the load is picked up again
    except Exception as exc:
        # Only the kind of error is kept: its text could hold a storage address or a row.
        log.warning("load %s: %s", row["load_id"], type(exc).__name__)
        status = call("finish_load", "queued", "load_interrupted", "The approved files couldn't be read or saved. Nothing was loaded.")
    log.info("load %s: %s", row["load_id"], status)
    return status


def drain(conn: psycopg.Connection, files) -> int:
    done = 0
    while not stopping.is_set() and (row := conn.execute("select * from worker_api.claim_load()").fetchone()):
        load_claimed(conn, row, files)
        done += 1
    return done


def main() -> int:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s")
    args, batch = sys.argv[1:], None
    if args[:1] == ["--batch"] and len(args) == 2:
        try:
            batch = uuid.UUID(args[1])
        except ValueError:
            sys.exit("--batch needs a full batch ID, such as 123e4567-e89b-12d3-a456-426614174000. Nothing was claimed.")
    elif args not in ([], ["--once"]):
        sys.exit(__doc__)
    env = settings(SERVER_SETTINGS)
    files = S3Files(env)
    try:
        if not args:
            serve("load", env["VERITY_WORKER_DB"], "verity_load", "next_load_at", lambda conn: drain(conn, files))
            return 0
        with connect(env["VERITY_WORKER_DB"]) as conn:
            if not batch:
                print(f"{drain(conn, files)} load(s) finished")
                return 0
            row = conn.execute("select * from worker_api.claim_batch_load(%s)", (batch,)).fetchone()
            status = load_claimed(conn, row, files) if row else None
        print(f"Batch {batch}: {status}" if status else f"Batch {batch} has nothing to load now: it isn't approved, is already loaded or being "
              "loaded, or is waiting to retry. No other batch was touched.")
        return 0 if status == "loaded" else 1
    except KeyboardInterrupt:
        return 1 if batch else 0


if __name__ == "__main__":
    raise SystemExit(main())
