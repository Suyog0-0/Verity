"""Setup only: choose who may approve or reject prepared results. The app itself can never change this list.

    VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/approvers.py                 how many people are on the list
    VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/approvers.py add EMAIL       put an existing account on the list
    VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/approvers.py remove EMAIL    take it off again; decisions already made stay

People on the list decide only about their own batches.
"""
from __future__ import annotations

import sys
from pathlib import Path

import psycopg
from dotenv import dotenv_values

from hosted import refuse_unless_allowed

ROOT = Path(__file__).resolve().parents[1]


def change(conn: psycopg.Connection, action: str | None = None, email: str = "") -> str:
    if action:
        user = conn.execute("select id from auth.users where lower(email) = lower(%s)", (email,)).fetchone()
        if not user:
            return "No account has that email address. Nothing was changed."
        conn.execute("insert into app.approvers (user_id) values (%s) on conflict do nothing" if action == "add" else "delete from app.approvers where user_id = %s", user)
    return f"{conn.execute('select count(*) from app.approvers').fetchone()[0]} account(s) can approve or reject."


def main() -> None:
    args = sys.argv[1:]
    if args and (len(args) != 2 or args[0] not in ("add", "remove")):
        sys.exit(__doc__)
    refuse_unless_allowed()
    with psycopg.connect(dotenv_values(ROOT / ".env")["DATABASE_URL"], sslmode="verify-full", sslrootcert=ROOT / "supabase/prod-ca-2021.crt", connect_timeout=15) as conn:
        print(change(conn, *args))


if __name__ == "__main__":
    main()
