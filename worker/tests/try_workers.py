"""Sends one made-up batch through the workers started by scripts/workers.sh and checks every step. Run it with: ./scripts/workers.sh try"""
import hashlib
import json
import os
import time
import urllib.request
import uuid

import psycopg
from psycopg.types.json import Jsonb
from test_load import decide, rows
from test_prepare_db import decide_output, decide_plan, person, seal, url

STORE = os.environ["STAND_INS"]
ROWS = 200


def wait(what: str, check, seconds: int = 240):
    began = time.monotonic()
    while not (found := check()):
        if time.monotonic() - began > seconds:
            raise SystemExit(f"FAILED: {what} didn't happen within {seconds} seconds. See ./scripts/workers.sh status and logs.")
        time.sleep(0.5)
    print(f"ok  {what} ({time.monotonic() - began:.0f}s)", flush=True)
    return found


def mails_about(batch) -> list[str]:
    return [m for m in json.load(urllib.request.urlopen(f"{STORE}/mail")) if str(batch)[:8] in m]


with psycopg.connect(url("supabase_admin"), autocommit=True) as db:
    def one(sql, *args):
        return (db.execute(sql, args).fetchone() or [None])[0]

    wait("all three workers are alive", lambda: one("select count(*) from app.workers where seen_at > now() - interval '2 minutes'") == 3, 90)

    body = ("customer_id,age,gender,region,join_date\n" + "".join(f"C1{i:04d},4{i % 10},female,West,2020-01-01\n" for i in range(ROWS))
            + "C10000,40,female,West,2020-01-01\nC19999,250,male,South,2020-01-01\n"
            + "C18888,40,male,N.,2020-01-01\nC18889,41,male,N.,2020-01-01\n").encode()  # one exact copy, one impossible age and one spelling only a person can explain
    path = f"incoming/{uuid.uuid4()}/customers.csv"
    urllib.request.urlopen(urllib.request.Request(f"{STORE}/verity-data/{path}", body, method="PUT")).close()
    owner, batch = seal(db, hashlib.sha256(body).hexdigest(), path=path, size=len(body))
    db.execute("select pg_notify('verity_prepare', '')")
    print(f"    test batch {batch}")

    run = one("select id from app.runs where batch_id = %s", batch) or wait("prepare claimed the batch", lambda: one("select id from app.runs where batch_id = %s", batch))
    now = lambda: one("select status from app.runs where id = %s", run)
    wait("prepare asked what “N.” means", lambda: now() == "awaiting_answers")
    question = one("select id from app.questions where run_id = %s", run)
    assert person(owner, "answer_question", batch, question, Jsonb({"map": {"N.": "North"}}), None) == person(owner, "submit_answers", batch, run) == "ok"
    wait("prepare proposed a plan", lambda: now() == "awaiting_approval")
    time.sleep(3)
    assert now() == "awaiting_approval" and not one("select count(*) from app.run_steps where run_id = %s and status = 'executing'", run)
    print("ok  nothing is cleaned before the plan is approved")
    assert decide_plan(db, {"batch_id": batch, "run_id": run}) == "ok"
    wait("prepare handed over the cleaned files", lambda: now() == "awaiting_output_review")
    time.sleep(3)
    assert now() == "awaiting_output_review" and not one("select count(*) from app.run_steps where run_id = %s and status = 'validating_outputs'", run)
    print("ok  Great Expectations doesn't start before the cleaned files are approved")
    assert decide_output(db, {"batch_id": batch, "run_id": run}) == "ok"
    wait("prepare finished after approval", lambda: one("select finished_at from app.runs where id = %s", run))
    assert now() == "ready_for_review", one("select outcome_code from app.runs where id = %s", run)
    assert one("select count(*) from app.run_steps where run_id = %s and status = 'executing'", run) == 1
    print("ok  the approved files were checked, and nothing was cleaned a second time")
    totals = one("select report->'totals' from app.runs where id = %s", run)
    assert (totals["received"], totals["clean"], totals["duplicates"], totals["set_aside"]) == (ROWS + 4, ROWS + 2, 1, 1), totals
    print(f"ok  the prepared result is right: {totals}")

    time.sleep(3)
    assert not one("select count(*) from app.loads where batch_id = %s", batch) and rows(db, owner)[0] == 0
    print("ok  nothing is loaded before approval")
    assert decide(owner, batch, run) == "ok"
    wait("load finished after approval", lambda: one("select status from app.loads where batch_id = %s and finished_at is not null", batch) == "loaded", 90)
    assert rows(db, owner) == (ROWS + 2, 0, 0, 1), rows(db, owner)
    print(f"ok  analytics holds exactly {ROWS + 2} rows, loaded once")

    db.execute("insert into app.email_outbox (owner_id, batch_id, event_type, dedupe_key, recipient, payload) values (%s, %s, 'upload_accepted', %s, 'owner@example.com', %s)",
               (owner, batch, f"arrival:{uuid.uuid4()}", Jsonb({"dataset": "customers", "batchId": str(batch), "revision": 1, "sizeBytes": len(body),
                                                               "uploadedAt": "2026-01-01T00:00:00+00:00", "missing": []})))
    wait("three emails reached the test mailbox", lambda: len(mails_about(batch)) >= 3, 90)
    time.sleep(3)
    assert len(mails_about(batch)) == 3 and one("select count(*) from app.email_outbox where batch_id = %s and status <> 'sent'", batch) == 0
    print("ok  each email arrived once, and none left this computer")
print("PASSED")
