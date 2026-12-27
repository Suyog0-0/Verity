"""One-time setup: give verity_api, verity_worker and verity_reader a password and save their connection strings in .env.

    VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/provision_db_roles.py

Skips a role whose line is already in .env. To rotate a password, delete that line and run it again.
Postgres receives only a salted hash, and nothing secret is printed.
"""
from __future__ import annotations

import os
import secrets
from pathlib import Path
from urllib.parse import quote

import psycopg
from dotenv import dotenv_values
from psycopg import sql

from hosted import refuse_unless_allowed

ROOT = Path(__file__).resolve().parents[1]
ENV, CA = ROOT / ".env", ROOT / "supabase/prod-ca-2021.crt"


def main() -> None:
    refuse_unless_allowed()
    env = dotenv_values(ENV)
    with psycopg.connect(env["DATABASE_URL"], sslmode="verify-full", sslrootcert=CA, connect_timeout=15) as conn:
        info = conn.info
        for role, name in (("verity_api", "VERITY_API_DB"), ("verity_worker", "VERITY_WORKER_DB"), ("verity_reader", "VERITY_READER_DB")):
            if env.get(name):
                print(f"{name}: already set, left alone")
                continue
            password = secrets.token_urlsafe(32)
            hashed = conn.pgconn.encrypt_password(password.encode(), role.encode(), b"scram-sha-256").decode()
            conn.execute(sql.SQL("alter role {} password {}").format(sql.Identifier(role), sql.Literal(hashed)))
            conn.commit()
            # The session pooler wants "<role>.<project ref>" as the user name.
            user = role + ("." + info.user.split(".", 1)[1] if "." in info.user else "")
            value = (f"Host={info.host};Port={info.port};Database={info.dbname};Username={user};Password={password};SSL Mode=VerifyFull;Root Certificate={CA};Maximum Pool Size=5"
                     if role != "verity_worker" else f"postgresql://{user}:{password}@{info.host}:{info.port}/{info.dbname}?sslmode=verify-full&sslrootcert={quote(str(CA))}")
            with open(os.open(ENV, os.O_WRONLY | os.O_APPEND), "a") as f:
                f.write(f"\n{name}='{value}'\n")
            print(f"{name}: created and saved to .env")


if __name__ == "__main__":
    main()
