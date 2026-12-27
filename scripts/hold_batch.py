"""Setup only: put an open batch on hold, or remove its hold. The app itself can do neither.

    VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/hold_batch.py                                 which batches are on hold
    VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/hold_batch.py hold FULL-BATCH-ID "REASON"     show the batch, change nothing
    VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/hold_batch.py release FULL-BATCH-ID "REASON"  the same, for removing a hold

Add --yes to make the change. The owner of the batch sees the reason, and it stays in the batch's history.
"""
from __future__ import annotations

import sys
from pathlib import Path
from uuid import UUID

import psycopg
from dotenv import dotenv_values

from hosted import refuse_unless_allowed

ROOT = Path(__file__).resolve().parents[1]


def show(conn: psycopg.Connection, batch: UUID | None = None) -> str:
    rows = conn.execute("select id, revision, status, held_reason from app.batches where case when %(id)s::uuid is null then held_at is not null else id = %(id)s end order by created_at",
                        {"id": batch}).fetchall()
    return "\n".join(f"{i}  revision {r}, {'on hold: ' + why if why else 'not on hold, ' + s}" for i, r, s, why in rows) or "No such batch."


def change(conn: psycopg.Connection, action: str, batch: UUID, reason: str) -> str:
    conn.execute("select app.hold_batch(%s, %s)" if action == "hold" else "select app.release_batch(%s, %s)", (batch, reason))
    return show(conn, batch)


def main() -> None:
    args = [a for a in sys.argv[1:] if a != "--yes"]
    if args and (len(args) != 3 or args[0] not in ("hold", "release")):
        sys.exit(__doc__)
    try:
        batch = UUID(args[1]) if args else None
    except ValueError:
        sys.exit("Give the full batch ID, not a part of it.")
    refuse_unless_allowed()
    with psycopg.connect(dotenv_values(ROOT / ".env")["DATABASE_URL"], sslmode="verify-full", sslrootcert=ROOT / "supabase/prod-ca-2021.crt", connect_timeout=15) as conn:
        print(show(conn, batch) if batch else show(conn).replace("No such batch.", "No batch is on hold."))
        if batch and "--yes" in sys.argv:
            try:
                print("Now:", change(conn, args[0], batch, args[2]))
            except (psycopg.errors.RaiseException, psycopg.errors.CheckViolation) as e:
                sys.exit(f"Nothing was changed: {e.diag.message_primary}.")
        elif batch:
            print(f"Nothing was changed. Add --yes to {args[0]} this batch.")


if __name__ == "__main__":
    main()
