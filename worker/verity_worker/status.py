"""Shows whether the workers are alive and what is waiting for them. Changes nothing.

    python -m verity_worker.status    exits with 1 if a worker has been silent for more than 5 minutes
"""
from __future__ import annotations

from datetime import datetime, timedelta, timezone

from .prepare.__main__ import settings
from .service import connect

SILENT = timedelta(minutes=5)


def main() -> int:
    with connect(settings(("VERITY_WORKER_DB",))["VERITY_WORKER_DB"]) as conn:
        rows = conn.execute("select * from worker_api.overview()").fetchall()
    now, silent = datetime.now(timezone.utc), False
    ago = lambda t: f"{(now - t).total_seconds() / 60:,.0f} min ago" if t else "never"
    for r in rows:
        alive = r["working"] > 0 or (r["seen_at"] is not None and now - r["seen_at"] < SILENT)  # it doesn't report in the middle of a job
        silent |= not alive
        print(f"{r['worker']:<8}{'running' if alive else 'NOT RUNNING'}, last seen {ago(r['seen_at'])}" + (f" on {r['host']}, started {ago(r['started_at'])}" if r["host"] else ""))
        print(f"        waiting {r['waiting']} (retrying {r['retrying']}, oldest {ago(r['oldest_waiting'])}), working {r['working']}, "
              f"done {r['done']} (last {ago(r['last_done'])}), failed {r['failed']}")
    return int(silent)


if __name__ == "__main__":
    raise SystemExit(main())
