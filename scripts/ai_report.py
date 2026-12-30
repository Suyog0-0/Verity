"""Setup only: what the AI did lately, and what is left of each provider's allowance. It reads and changes nothing, and shows no person, batch or text.

    VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/ai_report.py

What is left needs the API's own settings, such as AI_CLOUDFLARE_NEURONS_PER_DAY, in .env or in front of the command. Without them only what was used is shown.
"""
from __future__ import annotations

import os
import sys
from collections.abc import Mapping
from pathlib import Path

import psycopg
from dotenv import dotenv_values

from hosted import refuse_unless_allowed

ROOT = Path(__file__).resolve().parents[1]
UNITS = {"cloudflare": "NEURONS", "groq": "TOKENS"}  # what each provider counts for a day, as in AiQuota.cs


def report(conn: psycopg.Connection, settings: Mapping[str, str | None]) -> str:
    lines = ["AI calls, last 24 hours and last 7 days"]
    calls = conn.execute(
        """
        select purpose, model, coalesce(outcome, 'not finished'), count(*) filter (where created_at > now() - interval '24 hours'), count(*),
               percentile_cont(0.5) within group (order by duration_ms) / 1000
          from app.ai_calls where created_at > now() - interval '7 days' group by 1, 2, 3 order by 1, 2, 5 desc, 3
        """).fetchall()
    for purpose, model, outcome, day, week, seconds in calls:
        lines.append(f"  {purpose}, {model}: {outcome} {day} and {week}" + (f", usually {seconds:.1f} s" if seconds is not None else ""))
    if not calls:
        lines.append("  none")

    lines.append("Providers")
    pools = conn.execute("select pool, blocked, greatest(closed_until, paused_until), greatest(closed_until, paused_until) > now() from app.ai_quota_pools order by 1").fetchall()
    for pool, blocked, until, closed in pools:
        provider = pool.split(":")[0]
        prefix, unit = f"AI_{provider.upper()}_", UNITS.get(provider, "UNITS")
        used = conn.execute("select coalesce(sum(units), 0) from app.ai_quota_uses where pool = %s and created_at > now() - make_interval(secs => %s)",
                            (pool, int(settings.get(f"{prefix}LONG_WINDOW_SECONDS") or 86400))).fetchone()[0]
        limit = settings.get(f"{prefix}{unit}_PER_DAY")
        state = f"BLOCKED until a person has looked: {blocked}" if blocked else f"closed until {until:%Y-%m-%d %H:%M} UTC" if closed else "open"
        lines.append(f"  {pool}: {state}. {used:,.0f} {unit.lower()} used" + (f", {max(0, int(limit) - used):,.0f} of {int(limit):,} left" if limit else ", limit not given"))
    if not pools:
        lines.append("  none was ever asked")
    return "\n".join(lines)


def main() -> None:
    if sys.argv[1:]:
        sys.exit(__doc__)
    refuse_unless_allowed()
    settings = dotenv_values(ROOT / ".env") | os.environ
    with psycopg.connect(settings["DATABASE_URL"], sslmode="verify-full", sslrootcert=ROOT / "supabase/prod-ca-2021.crt", connect_timeout=15, options="-c default_transaction_read_only=on -c timezone=UTC") as conn:
        print(report(conn, settings))


if __name__ == "__main__":
    main()
