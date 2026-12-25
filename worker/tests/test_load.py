"""Approving, rejecting and loading, in a throwaway Postgres (scripts/test_db.sh), as the roles the real app uses."""
from __future__ import annotations

import hashlib
import importlib.util
import threading
import uuid
from pathlib import Path

import psycopg
import pytest
from psycopg.types.json import Jsonb

from test_prepare_db import DB, admin, approve_first_plan, approve_output, claim_batch, end, move, seal, url, worker  # noqa: F401 (fixtures)
from verity_worker import load, notify

needs_db = pytest.mark.skipif(not DB, reason="needs a database: run scripts/test_db.sh")
CUSTOMERS = "customer_id,age,gender,region,join_date,source_row\nC00001,34,female,North,2020-01-15,1\nC00002,41,male,North,2020-02-16,3\n"
POLICIES = "policy_id,customer_id,type,premium,start_date,end_date,source_row\nP000001,C00001,motor,500.00,2021-01-01,2022-01-01,1\n"
CLAIMS = "claim_id,policy_id,claim_date,amount,status,source_row\nCL000001,P000001,2021-06-01,12.5,paid,2\n"
ALL = {"customers": CUSTOMERS, "policies": POLICIES, "claims": CLAIMS}


class Files(dict):
    """Storage: path to bytes."""
    def read(self, path):
        yield self[path]


@pytest.fixture
def store():
    return Files()


def prepared(admin, worker, store, files=ALL, owner=None, approver=True):
    """A batch whose checked result is waiting for a decision."""
    owner, batch = seal(admin, datasets=tuple(files), owner=owner)
    run = prepare_again(admin, worker, store, batch, files)
    if not approver:
        admin.execute("delete from app.approvers where user_id = %s", (owner,))  # the plan needed one, and now they are off the list
    return owner, batch, run


def prepare_again(admin, worker, store, batch, files):
    run = approve_first_plan(admin, worker, batch)
    prefix, artifacts = f"preparation/{run['owner_id']}/{batch}/r{run['revision']}/{run['run_id']}/1", []
    for d, text in files.items():
        path = f"{prefix}/{d}.clean.csv"
        store[path] = text.encode()
        artifacts.append({"name": f"{d}.clean.csv", "path": path, "sha256": hashlib.sha256(store[path]).hexdigest()})
        artifacts.append({"name": f"{d}.set_aside.csv", "path": f"{prefix}/never-read", "sha256": "0" * 64})
    run = approve_output(admin, worker, run, artifacts)
    for stage in ("validating_outputs", "storing"):
        move(worker, run, stage)
    report = {"datasets": {d: {"clean": text.count("\n") - 1} for d, text in files.items()}, "provenance": {"inputs": {}}}
    assert end(worker, run, "ready_for_review", report, artifacts) == "ready_for_review"
    return run["run_id"]


def path_of(store, run, dataset):
    return next(p for p in store if f"/{run}/" in p and p.endswith(f"/{dataset}.clean.csv"))


def as_user(user, sql, *args):
    """What the API does: one transaction, with the signed-in user set from the token."""
    with psycopg.connect(url("verity_api")) as conn:
        conn.execute("select set_config('app.user_id', %s, true)", (str(user),))
        return conn.execute(sql, args).fetchone()[0]


def decide(user, batch, run, decision="approved", comment=None, revision=1):
    return as_user(user, "select app.decide_review(%s, %s, %s, %s, %s)", batch, revision, run, decision, comment)


def loads(admin, batch):
    return admin.execute("select status, outcome_code from app.loads where batch_id = %s order by created_at", (batch,)).fetchall()


def rows(admin, owner):
    return tuple(admin.execute(f"select count(*) from analytics.{t} where owner_id = %s", (owner,)).fetchone()[0] for t in ("customers", "policies", "claims", "load_log"))


def status(admin, batch):
    return admin.execute("select status from app.batches where id = %s", (batch,)).fetchone()[0]


def claim(worker, batch):
    return worker.execute("select * from worker_api.claim_batch_load(%s)", (batch,)).fetchone()


def load_now(worker, batch, store):
    return load.load_claimed(worker, claim(worker, batch), store)


# ---------- Deciding ----------
@needs_db
def test_nothing_loads_until_a_person_approves(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    assert claim(worker, batch) is None and load.drain(worker, store) == 0 and rows(admin, owner) == (0, 0, 0, 0)
    assert decide(owner, batch, run, comment=" fine ") == "ok"
    assert load_now(worker, batch, store) == "loaded"
    assert rows(admin, owner) == (2, 1, 1, 1) and status(admin, batch) == "loaded" and loads(admin, batch) == [("loaded", None)]
    # Every row says who owns it and exactly where it came from.
    assert admin.execute("select c.source_row, r.batch_id, r.revision, r.run_id, r.reviewer_id, r.comment from analytics.customers c join app.loads l on l.id = c.load_id "
                         "join app.reviews r on r.id = l.review_id where c.owner_id = %s and customer_id = 'C00002'", (owner,)).fetchone() == (3, batch, 1, run, owner, "fine")
    assert admin.execute("select counts from app.loads where batch_id = %s", (batch,)).fetchone()[0] == {
        "customers": {"added": 2, "alreadyThere": 0}, "policies": {"added": 1, "alreadyThere": 0}, "claims": {"added": 1, "alreadyThere": 0}}
    assert admin.execute("select count(*) from app.staging").fetchone()[0] == 0


@needs_db
def test_a_rejected_result_can_never_be_loaded(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    with pytest.raises(psycopg.errors.CheckViolation):
        decide(owner, batch, run, "rejected", "  ")  # a rejection needs a reason
    assert decide(owner, batch, run, "rejected", "Wrong month") == "ok"
    assert decide(owner, batch, run, "approved") == "already_decided"
    assert claim(worker, batch) is None and loads(admin, batch) == [] and as_user(owner, "select app.retry_load(%s, 1)", batch) == "not_failed"
    with pytest.raises(psycopg.errors.CheckViolation):
        admin.execute("insert into app.reviews (owner_id, batch_id, revision, run_id, reviewer_id, decision, snapshot) values (%s, %s, 1, gen_random_uuid(), %s, 'rejected', '{}')", (owner, batch, owner))


@needs_db
def test_only_a_listed_owner_decides_and_nobody_sees_another_users_batch(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store, approver=False)
    stranger = uuid.uuid4()
    admin.execute("insert into app.approvers (user_id) values (%s)", (stranger,))
    assert decide(owner, batch, run) == "not_approver" and decide(owner, batch, run, "rejected", "no") == "not_approver"
    assert decide(stranger, batch, run) == "not_found" and as_user(stranger, "select app.retry_load(%s, 1)", batch) == "not_found"
    assert as_user(stranger, "select app.review_files(%s) is null", run) and not as_user(owner, "select app.review_files(%s) is null", run)
    admin.execute("insert into app.approvers (user_id) values (%s)", (owner,))
    assert decide(owner, batch, run) == "ok"
    for table in ("reviews", "loads", "approvers"):
        assert as_user(stranger, f"select count(*) from app.{table}") == (table == "approvers")  # only that they are listed themselves


@needs_db
def test_pressing_twice_counts_once_and_two_different_decisions_cannot_both_win(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    assert decide(owner, batch, run) == decide(owner, batch, run) == "ok" and len(loads(admin, batch)) == 1

    for _ in range(5):
        owner, batch, run = prepared(admin, worker, store)
        gate, answers = threading.Barrier(4), []

        def press(decision):
            gate.wait()
            answers.append((decision, decide(owner, batch, run, decision, "because")))
        people = [threading.Thread(target=press, args=(d,)) for d in ("approved", "rejected") * 2]
        [t.start() for t in people], [t.join() for t in people]
        winner, = {d for d, answer in answers if answer == "ok"}
        assert admin.execute("select decision from app.reviews where batch_id = %s", (batch,)).fetchall() == [(winner,)]
        assert len(loads(admin, batch)) == (winner == "approved")


@needs_db
def test_a_decision_is_for_exactly_the_result_on_screen(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    assert decide(owner, batch, run, revision=2) == decide(owner, batch, uuid.uuid4()) == "stale"
    revise(admin, batch)
    assert decide(owner, batch, run) == decide(owner, batch, run, revision=2) == "stale"
    _, waiting = seal(admin, owner=owner)
    unfinished = claim_batch(worker, waiting)["run_id"]
    assert decide(owner, waiting, unfinished) == "not_ready"


@needs_db
def test_the_record_of_a_decision_cannot_be_changed(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    decide(owner, batch, run)
    for sql in ("update app.reviews set comment = 'x'", "delete from app.reviews", "insert into app.approvers (user_id) values (gen_random_uuid())", "select snapshot from app.reviews",
                "update app.loads set status = 'loaded'", "select claim_token from app.loads", "select * from app.staging", "select * from analytics.customers"):
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            as_user(owner, sql)
    for table in ("app.reviews", "app.loads", "app.staging", "app.approvers", "analytics.customers", "analytics.load_log"):
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            worker.execute(f"select * from {table}")


# ---------- Loading ----------
def revise(admin, batch):
    admin.execute("update app.batches set status = 'collecting', sealed_at = null, revision = revision + 1 where id = %s", (batch,))


@needs_db
def test_loading_twice_changes_nothing(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    decide(owner, batch, run)
    held = claim(worker, batch)
    assert claim(worker, batch) is None  # one worker at a time
    assert load.load_claimed(worker, held, store) == "loaded"
    again = lambda token: worker.execute("select worker_api.load_batch(%s, %s) as r", (held["load_id"], token)).fetchone()["r"]
    assert again(held["claim_token"]) == "already_loaded"
    with pytest.raises(psycopg.errors.RaiseException):
        again(uuid.uuid4())
    assert claim(worker, batch) is None and as_user(owner, "select app.retry_load(%s, 1)", batch) == "stale"
    assert rows(admin, owner) == (2, 1, 1, 1) and admin.execute("select count(*) from app.email_outbox where batch_id = %s and event_type = 'load_finished'", (batch,)).fetchone()[0] == 1
    with pytest.raises(psycopg.errors.RaiseException, match="can no longer change"):
        revise(admin, batch)


@needs_db
def test_identical_rows_are_kept_and_a_different_one_stops_everything(admin, worker, store):
    owner, first, run = prepared(admin, worker, store)
    decide(owner, first, run)
    load_now(worker, first, store)
    more = {"customers": CUSTOMERS + "C00003,50,other,East,2021-01-01,4\n"}
    _, same, run = prepared(admin, worker, store, more, owner)
    decide(owner, same, run)
    assert load_now(worker, same, store) == "loaded" and rows(admin, owner) == (3, 1, 1, 2)
    assert admin.execute("select counts from app.loads where batch_id = %s", (same,)).fetchone()[0] == {"customers": {"added": 1, "alreadyThere": 2}}

    changed = {"customers": CUSTOMERS.replace("34,female", "35,female") + "C00009,50,other,East,2021-01-01,4\n"}
    _, clash, run = prepared(admin, worker, store, changed, owner)
    decide(owner, clash, run)
    before = admin.execute("select * from analytics.customers where owner_id = %s order by customer_id", (owner,)).fetchall()
    assert load_now(worker, clash, store) == "failed" and loads(admin, clash) == [("failed", "different_rows")] and status(admin, clash) == "ready_for_processing"
    assert "1 in customers" in admin.execute("select outcome_message from app.loads where batch_id = %s", (clash,)).fetchone()[0]
    assert admin.execute("select * from analytics.customers where owner_id = %s order by customer_id", (owner,)).fetchall() == before

    other, theirs, run = prepared(admin, worker, store, changed)  # the same references belong to someone else here, so nothing clashes
    decide(other, theirs, run)
    assert load_now(worker, theirs, store) == "loaded" and rows(admin, other) == (2 + 1, 0, 0, 1) and rows(admin, owner)[0] == 3


@needs_db
@pytest.mark.parametrize("files, code", [
    ({"policies": POLICIES}, "missing_parent"),  # nobody's customer
    ({"customers": CUSTOMERS, "policies": POLICIES, "claims": CLAIMS.replace("2021-06-01", "2020-06-01")}, "before_parent"),
    ({"customers": CUSTOMERS.replace("source_row", "row")}, "file_refused"),
    ({"customers": CUSTOMERS.replace("North", "Nowhere")}, "file_refused"),
])
def test_data_that_breaks_the_contract_leaves_nothing_behind(admin, worker, store, files, code):
    owner, batch, run = prepared(admin, worker, store, files)
    decide(owner, batch, run)
    assert load_now(worker, batch, store) == "failed" and loads(admin, batch) == [("failed", code)]
    assert rows(admin, owner) == (0, 0, 0, 0) and status(admin, batch) == "ready_for_processing"
    assert admin.execute("select count(*) from app.staging").fetchone()[0] == 0


@needs_db
def test_the_database_checks_values_itself(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store, {"customers": CUSTOMERS})
    decide(owner, batch, run)
    held = claim(worker, batch)
    bad = [{"source_row": i, "customer_id": f"C0000{i}", "age": "999", "gender": "male", "region": "North", "join_date": "2020-01-01"} for i in (1, 2)]
    call = lambda f, *a: worker.execute(f"select worker_api.{f}({', '.join(['%s'] * (len(a) + 2))}) as r", (held["load_id"], held["claim_token"], *a)).fetchone()["r"]
    assert call("stage_rows", "customers", Jsonb(bad)) == "ok" and call("load_batch") == "failed"
    assert loads(admin, batch) == [("failed", "invalid_data")] and rows(admin, owner) == (0, 0, 0, 0)


@needs_db
@pytest.mark.parametrize("change, code", [
    ("file", "file_refused"), ("fingerprint", "approval_mismatch"), ("run", "approval_mismatch"), ("rows", "row_count_mismatch")])
def test_anything_changed_after_approval_blocks_the_load(admin, worker, store, change, code):
    owner, batch, run = prepared(admin, worker, store)
    if change == "rows":
        admin.execute("update app.runs set report = jsonb_set(report, '{datasets,claims,clean}', '7') where id = %s", (run,))
    decide(owner, batch, run)
    if change == "file":
        store[path_of(store, run, "claims")] += b"CL000002,P000001,2021-06-01,12.5,paid,3\n"
    if change == "fingerprint":
        admin.execute("update app.runs set artifacts = jsonb_set(artifacts, '{0,sha256}', '\"changed\"') where id = %s", (run,))
    if change == "run":
        admin.execute("update app.runs set plan_hash = %s where id = %s", ("c" * 64, run))
    assert load_now(worker, batch, store) == "failed" and loads(admin, batch) == [("failed", code)] and rows(admin, owner) == (0, 0, 0, 0)
    if code == "approval_mismatch":
        assert as_user(owner, "select app.retry_load(%s, 1)", batch) == "stale"


@needs_db
def test_a_revision_overtakes_an_approved_load(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    decide(owner, batch, run)
    held = claim(worker, batch)
    revise(admin, batch)
    assert load.load_claimed(worker, held, store) == "superseded" and rows(admin, owner) == (0, 0, 0, 0)

    owner, batch, run = prepared(admin, worker, store)
    decide(owner, batch, run)  # still waiting when the batch is revised, finished, prepared and approved again
    revise(admin, batch)
    admin.execute("update app.batches set status = 'ready_for_processing', sealed_at = now() where id = %s", (batch,))
    admin.execute("insert into app.events (owner_id, batch_id, revision, type, dedupe_key, payload) select owner_id, batch_id, 2, type, 'r2:' || batch_id, payload from app.events where batch_id = %s", (batch,))
    second = prepare_again(admin, worker, store, batch, ALL)
    assert decide(owner, batch, second, revision=2) == "ok" and loads(admin, batch) == [("superseded", "batch_revised"), ("queued", None)]
    assert load_now(worker, batch, store) == "loaded" and rows(admin, owner) == (2, 1, 1, 1)


@needs_db
def test_a_failed_load_is_tried_again_without_preparing_again(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    decide(owner, batch, run)
    path = path_of(store, run, "claims")
    good = store.pop(path)
    for attempt in (1, 2, 3):
        assert load_now(worker, batch, store) == ("failed" if attempt == 3 else "queued") and rows(admin, owner) == (0, 0, 0, 0)
        assert claim(worker, batch) is None  # not before the pause is over
        admin.execute("update app.loads set lease_until = now() where batch_id = %s and status = 'queued'", (batch,))
    assert loads(admin, batch) == [("failed", "load_interrupted")] and status(admin, batch) == "ready_for_processing"
    store[path] = good
    assert as_user(owner, "select app.retry_load(%s, 1)", batch) == as_user(owner, "select app.retry_load(%s, 1)", batch) == "ok"
    assert loads(admin, batch) == [("failed", "load_interrupted"), ("queued", None)]
    assert load_now(worker, batch, store) == "loaded" and rows(admin, owner) == (2, 1, 1, 1)
    assert admin.execute("select count(*) from app.runs where batch_id = %s", (batch,)).fetchone()[0] == 1


@needs_db
def test_a_worker_that_stopped_cannot_finish_after_another_took_over(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    decide(owner, batch, run)
    late = claim(worker, batch)
    worker.execute("select worker_api.stage_rows(%s, %s, 'claims', %s)", (late["load_id"], late["claim_token"], Jsonb([{"source_row": 99}])))
    admin.execute("update app.loads set lease_until = now() where batch_id = %s", (batch,))
    now = claim(worker, batch)
    assert now["attempt"] == 2 and load.load_claimed(worker, late, store) == "lost_claim"
    assert load.load_claimed(worker, now, store) == "loaded" and rows(admin, owner) == (2, 1, 1, 1)

    owner, batch, run = prepared(admin, worker, store)
    decide(owner, batch, run)
    for _ in range(3):
        assert claim(worker, batch)
        admin.execute("update app.loads set lease_until = now() where batch_id = %s", (batch,))
    assert claim(worker, batch) is None and loads(admin, batch) == [("failed", "worker_stopped")]


@needs_db
def test_the_batch_command_touches_no_other_batch(admin, worker, store, monkeypatch, capsys):
    _, other, run = prepared(admin, worker, store)
    owner, wanted, mine = prepared(admin, worker, store)
    decide(owner, wanted, mine)
    decide(admin.execute("select owner_id from app.batches where id = %s", (other,)).fetchone()[0], other, run)
    monkeypatch.setattr(load, "settings", lambda names: {"VERITY_WORKER_DB": url("verity_worker")})
    monkeypatch.setattr(load, "S3Files", lambda env: store)

    def command(*args):
        monkeypatch.setattr(load.sys, "argv", ["load", *args])
        return load.main()
    assert command("--batch", str(wanted)) == 0 and f"{wanted}: loaded" in capsys.readouterr().out
    assert command("--batch", str(wanted)) == 1 and "No other batch was touched" in capsys.readouterr().out
    assert loads(admin, other) == [("queued", None)] and worker.execute("select * from worker_api.claim_batch_load(null)").fetchone() is None
    assert command("--once") == 0 and "1 load(s) finished" in capsys.readouterr().out and loads(admin, other) == [("loaded", None)]
    with pytest.raises(SystemExit):
        command("--batch", "7e57")


@needs_db
def test_the_setup_command_lists_only_existing_accounts(admin):
    spec = importlib.util.spec_from_file_location("approvers", Path(__file__).parents[2] / "scripts/approvers.py")
    script = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(script)
    user, email = uuid.uuid4(), f"{uuid.uuid4()}@example.com"
    admin.execute("insert into auth.users (id, email) values (%s, %s)", (user, email))
    listed = lambda: admin.execute("select count(*) from app.approvers where user_id = %s", (user,)).fetchone()[0]
    with psycopg.connect(url("postgres")) as setup:  # the role the real command signs in as
        for action, there in (("add", 1), ("add", 1), ("remove", 0)):
            assert "can approve or reject" in script.change(setup, action, email.upper())
            setup.commit()
            assert listed() == there
        assert "Nothing was changed" in script.change(setup, "add", "nobody@example.com")


@needs_db
def test_approving_wakes_the_worker(admin, worker, store):
    owner, batch, run = prepared(admin, worker, store)
    with notify.connect(url("verity_worker")) as conn:
        conn.execute("listen verity_load")
        decide(owner, batch, run)
        assert [n.channel for n in conn.notifies(timeout=5, stop_after=1)] == ["verity_load"]


# ---------- Without a database ----------
@pytest.mark.parametrize("find, put", [
    ("C00001", "X1"), ("34", "121"), ("34", "3.5"), ("female", "Female"), ("2020-01-15", "2020-02-30"), ("2020-01-15", "today"), (",1\n", ",0\n"), (",1\n", "\n"), ("34", '"34'), ("34", ""), ("34", "٣٤")])
def test_a_row_outside_the_contract_is_refused_without_quoting_it(find, put):
    with pytest.raises(load.Refused) as error:
        list(load.rows_of("customers", CUSTOMERS.replace(find, put, 1).encode()))
    assert not put.strip() or put.strip(' ,\n"') not in str(error.value) or put == ",0\n"
    assert list(load.rows_of("customers", CUSTOMERS.encode()))[1]["source_row"] == "3"


@pytest.mark.parametrize("status, says", [("loaded", "2 (1 were already loaded)"), ("failed", "It clashed.")])
def test_the_load_email_has_counts_and_no_rows(status, says):
    message = notify.build_email({"id": "1", "event_type": "load_finished", "recipient": "owner@example.com", "payload": {
        "batchId": "b" * 36, "status": status, "message": "It clashed.", "finishedAt": "2026-12-22T10:00:00+00:00", "counts": {"customers": {"added": 2, "alreadyThere": 1}}}}, "verity@example.com")
    assert says in message.get_body(("plain",)).get_content()
