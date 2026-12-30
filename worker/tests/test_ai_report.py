import importlib.util
import uuid
from pathlib import Path

import psycopg

from test_load import needs_db, url


@needs_db
def test_the_owner_sees_calls_failures_and_what_is_left_but_no_person():
    spec = importlib.util.spec_from_file_location("ai_report", Path(__file__).parents[2] / "scripts/ai_report.py")
    script = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(script)
    with psycopg.connect(url("postgres"), options="-c timezone=UTC") as conn:  # never committed
        conn.execute("delete from app.ai_quota_uses; delete from app.ai_quota_pools; delete from app.ai_calls")
        assert "  none\n" in script.report(conn, {}) and "none was ever asked" in script.report(conn, {})
        owner = uuid.uuid4()
        for outcome, age in (("succeeded", "1 hour"), ("succeeded", "2 days"), ("timed_out", "1 hour"), (None, "1 hour"), ("succeeded", "8 days")):
            conn.execute("""insert into app.ai_calls (id, owner_id, purpose, correlation_id, provider, model, prompt_version, created_at, finished_at, outcome, duration_ms)
                values (gen_random_uuid(), %s, 'ask', gen_random_uuid(), 'cloudflare', 'glm', 'p', now() - %s::interval, case when %s::text is not null then now() end, %s, case when %s::text is not null then 4000 end)""",
                (owner, age, outcome, outcome, outcome))
        conn.execute("insert into app.ai_quota_pools (pool, paused_until) values ('cloudflare:main', now() - interval '1 minute'), ('groq:main', '2100-01-01')")
        conn.execute("""insert into app.ai_quota_uses (call_id, pool, created_at, tokens, units) values
            (gen_random_uuid(), 'cloudflare:main', now(), 1, 100), (gen_random_uuid(), 'cloudflare:main', now() - interval '25 hours', 1, 900)""")
        text = script.report(conn, {"AI_CLOUDFLARE_NEURONS_PER_DAY": "8000"})
        for line in ("ask, glm: succeeded 1 and 2, usually 4.0 s", "ask, glm: timed_out 1 and 1", "ask, glm: not finished 1 and 1\n",
                     "cloudflare:main: open. 100 neurons used, 7,900 of 8,000 left", "groq:main: closed until 2100-01-01 00:00 UTC. 0 tokens used, limit not given"):
            assert line in text
        assert str(owner) not in text
        conn.execute("update app.ai_quota_pools set blocked = 'key_rejected' where pool = 'groq:main'")
        assert "groq:main: BLOCKED until a person has looked: key_rejected" in script.report(conn, {})
        conn.rollback()
