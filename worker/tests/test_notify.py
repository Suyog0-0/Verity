"""Outbox and email tests. SMTP is always fake. The database is the throwaway one from scripts/test_db.sh."""
from __future__ import annotations

import json
import logging
import os
import re
import smtplib
import threading
import time
import uuid
from html import unescape

import psycopg
import pytest

from verity_worker import emails, notify, service

DB = os.environ.get("VERITY_TEST_DB")
needs_db = pytest.mark.skipif(not DB, reason="needs a database: run scripts/test_db.sh")
PAYLOAD = {"batchId": "0199aaaa-0000-7000-8000-000000000000", "revision": 2, "dataset": "customers", "sizeBytes": 2048,
           "uploadedAt": "2026-12-22T10:30:00+00:00", "missing": ["policies"]}
ROW = {"id": uuid.UUID(int=7), "event_type": "upload_accepted", "recipient": "owner@example.com", "payload": PAYLOAD}


def url(role: str) -> str:
    return f"postgresql://{role}:test-only@{DB}/postgres"


@pytest.fixture
def admin():
    with psycopg.connect(url("supabase_admin"), autocommit=True) as conn:
        conn.execute("update app.email_outbox set status = 'sent' where status <> 'sent'")  # each test starts with an empty queue
        yield conn


@pytest.fixture
def worker():
    with notify.connect(url("verity_worker")) as conn:
        yield conn


def queue(admin) -> uuid.UUID:
    owner, batch = uuid.uuid4(), uuid.uuid4()
    admin.execute("insert into app.batches (id, owner_id, expected_datasets) values (%s, %s, array['customers'])", (batch, owner))
    return admin.execute(
        "insert into app.email_outbox (owner_id, batch_id, event_type, dedupe_key, recipient, payload) "
        "values (%s, %s, 'upload_accepted', %s, 'owner@example.com', %s) returning id",
        (owner, batch, f"arrival:{uuid.uuid4()}", json.dumps(PAYLOAD))).fetchone()[0]


def state(admin, row_id) -> tuple:
    return admin.execute("select status, attempts, last_error from app.email_outbox where id = %s", (row_id,)).fetchone()


def fail(exc):
    def deliver(_msg):
        raise exc
    return deliver


@needs_db
def test_successful_send_is_recorded_once(admin, worker):
    row_id, sent = queue(admin), []
    assert notify.drain(worker, "verity@example.com", sent.append) == 1
    assert notify.drain(worker, "verity@example.com", sent.append) == 0
    assert state(admin, row_id) == ("sent", 1, None)
    assert [m["To"] for m in sent] == ["owner@example.com"]
    assert admin.execute("select sent_at is not null from app.email_outbox where id = %s", (row_id,)).fetchone()[0]


@needs_db
def test_duplicate_event_cannot_queue_a_second_email(admin):
    row_id = queue(admin)
    with pytest.raises(psycopg.errors.UniqueViolation):
        admin.execute("insert into app.email_outbox (owner_id, batch_id, event_type, dedupe_key, recipient, payload) "
                      "select owner_id, batch_id, event_type, dedupe_key, recipient, payload from app.email_outbox where id = %s", (row_id,))


@needs_db
def test_five_failures_with_growing_waits_then_dead(admin, worker):
    row_id, waits = queue(admin), []
    for attempt in range(1, 6):
        notify.drain(worker, "v@example.com", fail(TimeoutError()))
        assert state(admin, row_id) == ("dead" if attempt == 5 else "pending", attempt, "smtp_timeout")
        if attempt < 5:
            waits.append(admin.execute("select round(extract(epoch from next_attempt_at - now()) / 60)::int from app.email_outbox where id = %s", (row_id,)).fetchone()[0])
            assert notify.drain(worker, "v@example.com", fail(AssertionError("too early"))) == 0
            admin.execute("update app.email_outbox set next_attempt_at = now() where id = %s", (row_id,))
    assert waits == [1, 5, 30, 120]
    assert worker.execute("select worker_api.next_outbox_at() as t").fetchone()["t"] is None  # nothing left to wait for


@needs_db
@pytest.mark.parametrize("attempts, expected", [(2, ("sending", 3)), (5, ("dead", 5))])
def test_row_abandoned_while_sending_is_recovered(admin, worker, attempts, expected):
    row_id = queue(admin)
    admin.execute("update app.email_outbox set status = 'sending', attempts = %s, claim_token = gen_random_uuid(), "
                  "lock_until = now() - interval '1 second' where id = %s", (attempts, row_id))
    worker.execute("select * from worker_api.claim_outbox()")
    status, tries, error = state(admin, row_id)
    assert (status, tries) == expected and "lock expired" in error


@needs_db
def test_a_late_worker_cannot_overwrite_the_result(admin, worker):
    row_id = queue(admin)
    worker.execute("select * from worker_api.claim_outbox()")
    late = worker.execute("select worker_api.finish_outbox(%s, %s, null) as s", (row_id, uuid.uuid4())).fetchone()["s"]
    assert late == "lost_claim" and state(admin, row_id)[0] == "sending"


def tries(admin, row_id) -> list:
    return admin.execute("select attempt, result, error from app.email_attempts where email_id = %s order by id", (row_id,)).fetchall()


@needs_db
def test_every_attempt_is_recorded_with_its_result(admin, worker):
    row_id = queue(admin)
    notify.drain(worker, "v@example.com", fail(TimeoutError()))
    admin.execute("update app.email_outbox set next_attempt_at = now() where id = %s", (row_id,))
    worker.execute("select * from worker_api.claim_outbox()")  # and then this worker stops
    assert tries(admin, row_id) == [(1, "failed", "smtp_timeout"), (2, None, None)]
    admin.execute("update app.email_outbox set lock_until = now() - interval '1 second' where id = %s", (row_id,))
    notify.drain(worker, "v@example.com", lambda _msg: None)
    assert tries(admin, row_id) == [(1, "failed", "smtp_timeout"), (2, "interrupted", None), (3, "accepted", None)]


@needs_db
def test_the_website_shows_the_subject_that_was_sent(admin):
    batch = {"batchId": PAYLOAD["batchId"], "revision": 1, "finishedAt": "2026-12-22T10:30:00+00:00", "message": "why"}
    totals = {"totals": dict.fromkeys(("received", "clean", "set_aside", "duplicates"), 1)}
    cases = [("upload_accepted", PAYLOAD), ("preparation_finished", batch | totals | {"status": "ready_for_review"}), ("preparation_finished", batch | {"status": "blocked"}),
             ("load_finished", batch | {"status": "loaded", "counts": {}}), ("load_finished", batch | {"status": "failed"})]
    assert {kind for kind, _ in cases} == set(notify.TEMPLATES)
    for kind, payload in cases:
        shown = admin.execute("select app.email_subject(%s, %s)", (kind, json.dumps(payload))).fetchone()[0]
        assert shown == notify.build_email(ROW | {"event_type": kind, "payload": payload}, "v@example.com")["Subject"]


@needs_db
def test_two_workers_never_claim_the_same_email(admin, worker):
    queue(admin)
    with notify.connect(url("verity_worker")) as other, worker.transaction():
        first = worker.execute("select * from worker_api.claim_outbox()").fetchall()
        assert len(first) == 1 and other.execute("select * from worker_api.claim_outbox()").fetchall() == []


@needs_db
def test_emails_queued_while_offline_or_disconnected_are_sent(admin, monkeypatch):
    """No notification is ever replayed. Reading the table at every start and reconnect is what recovers them."""
    before, during, sent, connects = queue(admin), None, [], []
    real_drain, real_connect = notify.drain, service.connect
    monkeypatch.setattr(notify, "load_dotenv", lambda _: None)
    monkeypatch.setattr(notify, "drain", lambda conn, sender: real_drain(conn, sender, lambda m: sent.append(m["Message-ID"])))
    for name, value in {"VERITY_WORKER_DB": url("verity_worker"), "SMTP_HOST": "localhost", "SMTP_PORT": "1", "SMTP_USER": "v@example.com", "SMTP_APP_PASSWORD": "x"}.items():
        monkeypatch.setenv(name, value)
    monkeypatch.setattr(notify.sys, "argv", ["notify"])

    def connect(db):
        nonlocal during
        connects.append(1)
        if len(connects) == 2:
            during = queue(admin)  # the wake-up for this one goes to nobody
        if len(connects) == 3:
            raise KeyboardInterrupt  # ends main()
        return real_connect(db)

    monkeypatch.setattr(service, "connect", connect)
    thread = threading.Thread(target=notify.main, daemon=True)
    thread.start()

    def cut_when(row_id):
        for _ in range(100):
            if state(admin, row_id)[0] == "sent":
                break
            time.sleep(0.05)
        admin.execute("select pg_terminate_backend(pid) from pg_stat_activity where usename = 'verity_worker'")

    cut_when(before)
    while during is None:
        time.sleep(0.05)
    cut_when(during)
    thread.join(10)
    assert not thread.is_alive()
    assert sent == [f"<{before}@verity>", f"<{during}@verity>"]


@pytest.mark.parametrize("args", [["--batch", str(ROW["id"])], ["--help"], ["--once", "--batch"]])
def test_an_unknown_argument_sends_nothing(args, monkeypatch):
    monkeypatch.setattr(notify, "load_dotenv", lambda _: pytest.fail("it went on"))
    monkeypatch.setattr(notify.sys, "argv", ["notify", *args])
    with pytest.raises(SystemExit, match="--once"):
        notify.main()


def test_email_has_both_formats_and_only_metadata():
    msg = notify.build_email(ROW, "verity@example.com")
    text, html = (msg.get_body((kind,)).get_content() for kind in ("plain", "html"))
    assert msg["Message-ID"] == notify.build_email(ROW, "verity@example.com")["Message-ID"]
    for body in (text, html):
        assert "customers" in body and "2.0 KB" in body and "Still to upload: policies." in body
    assert list(msg.iter_attachments()) == []
    done = notify.build_email({**ROW, "payload": {**PAYLOAD, "missing": []}}, "v@example.com")
    assert "Finish batch" in done.get_body(("plain",)).get_content()


BATCH = PAYLOAD["batchId"]
AT, TOTALS = "2026-12-22T10:30:00+00:00", {"received": 1200, "clean": 1100, "set_aside": 90, "duplicates": 10}
BASE = {"batchId": BATCH, "revision": 2, "finishedAt": AT, "message": "The claims file has no <policy> column."}
SAMPLES = [  # every email Verity can write, in the order a batch would meet them
    ("upload_accepted", PAYLOAD), ("upload_accepted", PAYLOAD | {"missing": []}),
    ("questions_waiting", BASE | {"questions": 3, "required": 2, "datasets": ["customers", "policies"]}),
    ("plan_waiting", BASE | {"version": 1, "fromAnswers": 2}),
    ("result_waiting", BASE | {"totals": TOTALS}),
    ("preparation_finished", BASE | {"status": "ready_for_review", "totals": TOTALS}), ("preparation_finished", BASE | {"status": "blocked"}),
    ("load_finished", {"batchId": BATCH, "finishedAt": AT, "status": "loaded", "counts": {"customers": {"added": 1100, "alreadyThere": 1}}}),
    ("load_finished", {"batchId": BATCH, "finishedAt": AT, "status": "failed", "message": "The database didn’t answer."}),
    ("batch_reopened", BASE | {"revision": 3, "at": AT}), ("batch_held", BASE | {"reason": "Waiting for a new file", "at": AT}),
]


@pytest.mark.parametrize("kind, payload", SAMPLES, ids=[f"{k}-{p.get('status', len(p.get('missing', [])))}" for k, p in SAMPLES])
def test_every_email_says_the_same_in_both_formats_and_works_in_mail_programs(kind, payload):
    words = (emails.TEMPLATES | emails.NOT_QUEUED)[kind](payload)
    text, html = emails.bodies(words, BATCH, "https://site.example/")
    shown = unescape(re.sub(r"<[^>]+>", " ", html.split("<body", 1)[1]))
    for part in (words.heading, words.about, words.next_step, words.action, BATCH, *words.facts, *words.facts.values()):
        assert part in text and part in shown
    link = "https://site.example" + ("/ask" if words.page == "/ask" else f"/batches/{BATCH}")
    assert re.findall(r'href="([^"]+)"', html) == [link] and link in text
    assert not re.search(r"<(script|style|img|link|form)\b|url\(|class=|(?<!max-)width:\d", html)  # what mail programs drop, or what would load something
    assert "<policy>" not in html and "AI" not in text  # escaped, and no model is credited with a person's answers
    assert contrast(*emails.FIELDS[words.turn][:2]) >= 4.5 and contrast(emails.FIELDS[words.turn][0], emails.FIELDS[words.turn][2]) >= 4.5
    assert "http" not in "".join(emails.bodies(words, BATCH))  # no address set: no link, and no broken one


def contrast(a: str, b: str) -> float:
    def light(colour: str) -> float:
        parts = [int(colour[i:i + 2], 16) / 255 for i in (1, 3, 5)]
        r, g, b = (c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4 for c in parts)
        return 0.2126 * r + 0.7152 * g + 0.0722 * b
    dark, bright = sorted((light(a), light(b)))
    return (bright + 0.05) / (dark + 0.05)


def test_a_model_is_named_only_where_one_was_asked():
    plan = BASE | {"version": 1, "fromAnswers": 2}
    assert "Rules from your answers: 2" in emails.bodies(emails.plan(plan), BATCH)[0]
    assert "Rules suggested by an AI model: 1" in emails.bodies(emails.plan(plan | {"suggested": 1}), BATCH)[0]


def test_an_event_that_nothing_queues_is_never_sent():
    assert not set(emails.TEMPLATES) & set(emails.NOT_QUEUED)
    with pytest.raises(ValueError):
        notify.build_email({**ROW, "event_type": "batch_held"}, "v@example.com")


class FakeSmtp:
    calls: list = []

    def __init__(self, host, port, timeout):
        self.calls[:] = [("connect", host, port, timeout)]

    def __enter__(self): return self
    def __exit__(self, *_): return False
    def starttls(self, context): self.calls.append(("starttls", context.check_hostname))
    def login(self, user, _password): self.calls.append(("login", user))
    def send_message(self, _msg): self.calls.append(("send",))


def test_smtp_uses_tls_before_login_and_a_time_limit(monkeypatch):
    monkeypatch.setattr(notify.smtplib, "SMTP", FakeSmtp)
    notify.send(notify.build_email(ROW, "v@example.com"),
                {"SMTP_HOST": "smtp.test", "SMTP_PORT": "587", "SMTP_USER": "v@example.com", "SMTP_APP_PASSWORD": "x"})
    assert FakeSmtp.calls == [("connect", "smtp.test", 587, 30), ("starttls", True), ("login", "v@example.com"), ("send",)]


@pytest.mark.parametrize("exc, label", [
    (smtplib.SMTPAuthenticationError(535, b"5.7.8 bad password for me@gmail.com hunter2"), "smtp_auth_failed (535)"),
    (TimeoutError("timed out"), "smtp_timeout"),
    (ConnectionRefusedError(), "smtp_unreachable"),
    (smtplib.SMTPServerDisconnected("bye"), "smtp_error"),
    (KeyError("dataset"), "unexpected_KeyError"),
    (smtplib.SMTPRecipientsRefused({"owner@example.com": (550, b"no such user")}), "recipient_refused (550)"),
    (smtplib.SMTPRecipientsRefused({}), "recipient_refused"),
])
def test_errors_are_labelled_without_the_servers_text(exc, label):
    assert notify.safe_error(exc) == label


@needs_db
def test_no_secret_or_address_reaches_logs_or_the_database(admin, worker, caplog):
    caplog.set_level(logging.DEBUG)
    row_id = queue(admin)
    notify.drain(worker, "v@example.com", fail(smtplib.SMTPAuthenticationError(535, b"hunter2 rejected for owner@example.com")))
    text = caplog.text + str(state(admin, row_id))
    assert "smtp_auth_failed" in text and "hunter2" not in text and "owner@example.com" not in text
