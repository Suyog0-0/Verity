"""Run records in a throwaway Postgres (scripts/test_db.sh): who may claim, who may write, and what may follow what."""
from __future__ import annotations

import hashlib
import json
import os
import uuid

import psycopg
import pytest
from psycopg.types.json import Jsonb

from test_prepare_engine import FakeSandbox, Folder, Provider, profile, reply, verdict
from verity_worker import notify
from verity_worker.llm import ModelService
from verity_worker.prepare import __main__ as cli, engine

DB = os.environ.get("VERITY_TEST_DB")
pytestmark = pytest.mark.skipif(not DB, reason="needs a database: run scripts/test_db.sh")
RETAINED = uuid.UUID("7e57e3a1-0000-4000-8000-000000000003")
STAGES = ["profiling", "generating_rules", "plan_frozen", "executing", "validating_outputs", "storing"]


def url(role: str) -> str:
    return f"postgresql://{role}:test-only@{DB}/postgres"


@pytest.fixture
def admin():
    with psycopg.connect(url("supabase_admin"), autocommit=True) as conn:
        conn.execute("update app.batches set status = 'collecting', sealed_at = null where status = 'ready_for_processing'")  # nothing waiting
        conn.execute("update app.runs set status = 'superseded', finished_at = now() where finished_at is null")
        yield conn


@pytest.fixture
def worker():
    with notify.connect(url("verity_worker")) as conn:
        yield conn


def seal(admin, sha="a" * 64, datasets=("customers",), batch=None, path="incoming/x.csv", size=10, event_revision=1, upload=None, finished=True):
    """What the API leaves behind when a user presses Finish batch."""
    owner, batch = uuid.uuid4(), batch or uuid.uuid4()
    admin.execute("insert into app.batches (id, owner_id, expected_datasets, status, sealed_at) values (%s, %s, %s, %s, case when %s then now() end)",
                  (batch, owner, list(datasets), "ready_for_processing" if finished else "collecting", finished))
    files = []
    for d in datasets:
        mine = uuid.uuid4()
        admin.execute("insert into app.uploads (id, owner_id, batch_id, revision, dataset, file_name, object_path, sha256, size_bytes, status) "
                      "values (%s, %s, %s, 1, %s, 'x.csv', %s, %s, %s, 'valid')", (mine, owner, batch, d, f"{path}#{mine}" if path == "incoming/x.csv" else path, sha, size))
        files.append({"dataset": d, "uploadId": str(upload or mine), "sha256": sha})
    admin.execute("insert into app.email_outbox (owner_id, batch_id, event_type, dedupe_key, recipient, payload, status) values (%s, %s, 'upload_accepted', %s, 'owner@example.com', '{}', 'sent')",
                  (owner, batch, f"arrival:{uuid.uuid4()}"))
    admin.execute("insert into app.events (owner_id, batch_id, revision, type, dedupe_key, payload) values (%s, %s, %s, 'batch_ready', %s, %s)",
                  (owner, batch, event_revision, f"batch_ready:{batch}:{event_revision}", Jsonb({"files": files})))
    return owner, batch


def claim(conn):
    return conn.execute("select * from worker_api.claim_run()").fetchone()


def move(conn, run, following, result=None, token=None):
    if following == "plan_frozen" and result is None:
        result = {"plan": {"rules": []}, "version": 1, "hash": "b" * 64}
    if following == "storing" and result is None:
        result = {"passed": True}
    return conn.execute("select worker_api.advance_run(%s, %s, %s, %s) as r", (run["run_id"], token or run["claim_token"], Jsonb(result or {}), following)).fetchone()["r"]


def end(conn, run, status, report=None, artifacts=None, code=None, message=None):
    wrap = lambda v: None if v is None else Jsonb(v)
    return conn.execute("select worker_api.finish_run(%s, %s, %s, %s, %s, null, %s, %s) as r",
                        (run["run_id"], run["claim_token"], status, code, message, wrap(report), wrap(artifacts))).fetchone()["r"]


def row(admin, run, columns="status"):
    return admin.execute(f"select {columns} from app.runs where id = %s", (run["run_id"],)).fetchone()


# ---------- Who gets claimed ----------
def test_a_sealed_batch_is_claimed_once_however_often_the_event_arrives(admin, worker):
    owner, batch = seal(admin)
    admin.execute("insert into app.events (owner_id, batch_id, revision, type, dedupe_key, payload) select owner_id, batch_id, revision, type, 'again:' || id, payload "
                  "from app.events where batch_id = %s", (batch,))
    run = claim(worker)
    assert (run["batch_id"], run["owner_id"], run["revision"], run["attempt"]) == (batch, owner, 1, 1)
    assert run["files"][0]["accepted"] and run["expected_datasets"] == ["customers"]
    assert claim(worker) is None
    end(worker, run, "failed", code="x", message="x")
    assert claim(worker) is None  # finished is finished: the same revision never runs again
    assert admin.execute("select count(*) from app.runs where batch_id = %s", (batch,)).fetchone()[0] == 1


def test_batches_that_are_not_ready_are_never_claimed(admin, worker):
    seal(admin, finished=False)
    seal(admin, event_revision=2)  # an event for another revision
    assert claim(worker) is None


def test_the_retained_phase_3_batch_is_never_claimed_even_if_finished(admin, worker):
    seal(admin, batch=RETAINED)
    assert claim(worker) is None
    assert admin.execute("select count(*) from app.runs where batch_id = %s", (RETAINED,)).fetchone()[0] == 0


def test_an_event_cannot_point_at_another_users_file(admin, worker):
    _, other = seal(admin, finished=False)
    theirs = admin.execute("select id from app.uploads where batch_id = %s", (other,)).fetchone()[0]
    seal(admin, upload=theirs)
    f = claim(worker)["files"][0]
    assert not f["accepted"] and f["path"] is None


def test_two_workers_never_get_the_same_run(admin, worker):
    seal(admin), seal(admin)
    with notify.connect(url("verity_worker")) as second:
        a, b = claim(worker), claim(second)
        assert a["run_id"] != b["run_id"] and claim(worker) is None and claim(second) is None


# ---------- Who may write ----------
def test_a_stopped_worker_is_replaced_and_can_no_longer_write(admin, worker):
    seal(admin)
    first = claim(worker)
    for s in STAGES[:3]:
        assert move(worker, first, s) == "ok"
    admin.execute("update app.runs set lease_until = now() - interval '1 second' where id = %s", (first["run_id"],))
    assert move(worker, first, "executing") == "lost_claim"
    second = claim(worker)
    assert second["run_id"] == first["run_id"] and second["attempt"] == 2 and second["plan_hash"] == "b" * 64  # the frozen plan is kept
    assert move(worker, first, "profiling") == "lost_claim" and end(worker, first, "failed") == "lost_claim"
    assert move(worker, second, "profiling") == "ok" and move(worker, second, "plan_frozen", {}) == "ok"
    assert row(admin, second, "plan_version")[0] == 1


def test_three_stops_and_the_run_fails(admin, worker):
    seal(admin)
    for attempt in (1, 2, 3):
        run = claim(worker)
        assert run["attempt"] == attempt
        admin.execute("update app.runs set lease_until = now() - interval '1 second' where id = %s", (run["run_id"],))
    assert claim(worker) is None and row(admin, run, "status, outcome_code") == ("failed", "worker_stopped")


def test_a_retry_waits_and_the_third_problem_is_final(admin, worker):
    seal(admin)
    for expected in ("queued", "queued", "failed"):
        run = claim(worker)
        assert end(worker, run, "queued", code="worker_error", message="x") == expected
        if expected == "queued":
            assert claim(worker) is None and worker.execute("select worker_api.next_run_at() > now() as later").fetchone()["later"]
            admin.execute("update app.runs set lease_until = now() where id = %s", (run["run_id"],))
    assert worker.execute("select worker_api.next_run_at() as t").fetchone()["t"] is None


def test_revising_the_batch_stops_its_run(admin, worker):
    _, batch = seal(admin)
    run = claim(worker)
    admin.execute("update app.batches set status = 'collecting', sealed_at = null, revision = 2 where id = %s", (batch,))
    assert worker.execute("select worker_api.heartbeat_run(%s, %s) as r", (run["run_id"], run["claim_token"])).fetchone()["r"] == "superseded"
    assert row(admin, run) == ("superseded",) and move(worker, run, "profiling") == "lost_claim"


# ---------- What may follow what ----------
def test_stages_cannot_be_skipped(admin, worker):
    seal(admin)
    run = claim(worker)
    for wrong in ("executing", "storing", "ready_for_review", "plan_frozen", "nonsense"):
        with pytest.raises(psycopg.errors.RaiseException):
            move(worker, run, wrong)
    with pytest.raises(psycopg.errors.RaiseException):
        end(worker, run, "ready_for_review", {}, [])


def test_only_a_validated_stored_result_is_ready_for_review(admin, worker):
    _, batch = seal(admin)
    run = claim(worker)
    for s in STAGES[:5]:
        move(worker, run, s)
    for result in ({"passed": False}, {}):
        with pytest.raises(psycopg.errors.RaiseException, match="only a validated result"):
            move(worker, run, "storing", result or {"x": 1})
    move(worker, run, "storing")
    with pytest.raises(psycopg.errors.RaiseException):
        end(worker, run, "ready_for_review", {"totals": {}})  # no stored files
    assert end(worker, run, "ready_for_review", {"totals": {}}, []) == "ready_for_review"
    # Preparing a batch approves and loads nothing.
    assert admin.execute("select status, revision from app.batches where id = %s", (batch,)).fetchone() == ("ready_for_processing", 1)
    assert admin.execute("select to_regnamespace('analytics')").fetchone()[0] is None


def test_a_changed_plan_needs_the_next_version_and_there_are_at_most_three(admin, worker):
    seal(admin)
    run = claim(worker)
    plan = lambda v: {"plan": {"rules": [v]}, "version": v, "hash": str(v) * 64}
    for s in STAGES[:2]:
        move(worker, run, s)
    with pytest.raises(psycopg.errors.RaiseException):
        move(worker, run, "plan_frozen", plan(2))
    for v in (1, 2, 3):
        assert move(worker, run, "plan_frozen", plan(v)) == "ok"
        for s in ("executing", "validating_outputs", "repairing"):
            move(worker, run, s, {"passed": False})
    with pytest.raises(psycopg.errors.CheckViolation):
        move(worker, run, "plan_frozen", plan(4))


# ---------- One email, and tenant isolation ----------
def test_each_result_queues_one_email_to_the_batchs_own_recipient(admin, worker):
    _, batch = seal(admin)
    end(worker, claim(worker), "blocked", code="sha256_mismatch", message="The stored file changed.")
    rows = admin.execute("select recipient, payload, status, event_type from app.email_outbox where batch_id = %s and event_type = 'preparation_finished'", (batch,)).fetchall()
    assert len(rows) == 1 and rows[0][0] == "owner@example.com" and rows[0][2] == "pending"
    admin.execute("update app.email_outbox set status = 'sent' where batch_id = %s", (batch,))
    msg = notify.build_email({"id": 1, "event_type": rows[0][3], "recipient": rows[0][0], "payload": rows[0][1]}, "v@example.com")
    assert "could not be prepared" in msg["Subject"] and "The stored file changed." in msg.get_body(("plain",)).get_content()


def test_a_user_sees_only_their_own_runs_and_never_storage_paths(admin, worker):
    owner, _ = seal(admin)
    run = claim(worker)
    move(worker, run, "profiling")
    with psycopg.connect(url("verity_api")) as api:
        for user, runs, steps in ((owner, 1, 2), (uuid.uuid4(), 0, 0)):
            api.execute("select set_config('app.user_id', %s, true)", (str(user),))
            assert api.execute("select count(*) from app.runs where id = %s", (run["run_id"],)).fetchone()[0] == runs
            assert api.execute("select count(*) from app.run_steps where run_id = %s", (run["run_id"],)).fetchone()[0] == steps
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            api.execute("select artifacts from app.runs")


# ---------- The engine on the real database ----------
def test_the_whole_workflow_against_the_database(admin, worker, tmp_path):
    source = tmp_path / "customers.csv"
    source.write_bytes(b"customer_id\nC00001\n")
    sha = hashlib.sha256(source.read_bytes()).hexdigest()
    _, batch = seal(admin, sha, path=str(source), size=source.stat().st_size)
    prefixes = []
    models = lambda: ModelService([("fake", "one")], {"fake": Provider(reply())})
    files = lambda prefix: prefixes.append(prefix) or Folder(tmp_path)
    assert cli.drain(worker, files, models(), FakeSandbox(verdict("customers.join_date.bad_format"), verdict())) == 1
    status, version, report, artifacts, finished = admin.execute(
        "select status, plan_version, report, artifacts, finished_at is not null from app.runs where batch_id = %s", (batch,)).fetchone()
    assert (status, version, finished) == ("ready_for_review", 2, True) and report["repairs"] == 1 and artifacts[0]["sha256"]
    steps = [s for s, in admin.execute("select s.status from app.run_steps s join app.runs r on r.id = s.run_id where r.batch_id = %s and s.finished_at is not null order by s.id", (batch,))]
    assert steps == ["verifying_inputs", *STAGES[:5], "repairing", *STAGES[2:]]
    assert prefixes[0].startswith("preparation/") and f"/{batch}/r1/" in prefixes[0]
    assert "worker_api" not in json.dumps(report) and str(source) not in json.dumps(report)

    # A file that changed after it was accepted is refused, and the sandbox never starts.
    other = tmp_path / "changed.csv"
    other.write_bytes(b"customer_id\nC00002\n")
    _, batch = seal(admin, sha, path=str(other), size=other.stat().st_size)
    sandbox = FakeSandbox(verdict())
    cli.drain(worker, files, models(), sandbox)
    assert admin.execute("select status, outcome_code from app.runs where batch_id = %s", (batch,)).fetchone() == ("blocked", "sha256_mismatch") and sandbox.ran == []


def test_a_batch_revised_mid_run_writes_no_result(admin, worker, tmp_path):
    source = tmp_path / "customers.csv"
    source.write_bytes(b"customer_id\nC00001\n")
    _, batch = seal(admin, hashlib.sha256(source.read_bytes()).hexdigest(), path=str(source), size=source.stat().st_size)

    class Revising(FakeSandbox):
        def run(self, script, *rest):
            if script.endswith("clean.py"):
                admin.execute("update app.batches set status = 'collecting', sealed_at = null, revision = 2 where id = %s", (batch,))
            return super().run(script, *rest)
    cli.drain(worker, lambda _: Folder(tmp_path), ModelService([("fake", "one")], {"fake": Provider(reply())}), Revising(verdict()))
    assert admin.execute("select status, report, artifacts from app.runs where batch_id = %s", (batch,)).fetchone() == ("superseded", None, None)


def test_finishing_a_batch_wakes_the_worker(admin):
    with notify.connect(url("verity_worker")) as conn:
        conn.execute("listen verity_prepare")
        seal(admin)
        assert [n.channel for n in conn.notifies(timeout=5, stop_after=1)] == ["verity_prepare"]
