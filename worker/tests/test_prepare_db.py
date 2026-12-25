"""Run records in a throwaway Postgres (scripts/test_db.sh): who may claim, who may write, and what may follow what."""
from __future__ import annotations

import hashlib
import json
import os
import signal
import threading
import uuid

import psycopg
import pytest
from psycopg.types.json import Jsonb

from test_prepare_engine import FakeSandbox, Folder, verdict
from verity_worker import notify
from verity_worker.prepare import __main__ as cli, engine

DB = os.environ.get("VERITY_TEST_DB")
pytestmark = pytest.mark.skipif(not DB, reason="needs a database: run scripts/test_db.sh")
RETAINED = uuid.UUID("7e57e3a1-0000-4000-8000-000000000003")
STAGES = ["checking_approval", "executing", "checking_output", "validating_outputs", "storing"]  # from an approved plan to its result
QUESTION = {"key": "customers.region:=N.", "required": True, "body": {"dataset": "customers", "column": "region", "count": 2, "subject": "spelling", "kind": "single",
                                                                     "allowed": ["North", "South"], "found": [{"value": "N.", "count": 2}], "title": "What does “N.” mean?"}}
NORTH, SOUTH, ASIDE = ({"map": {"N.": becomes}} for becomes in ("North", "South", None))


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


def seal(admin, sha="a" * 64, datasets=("customers",), batch=None, path="incoming/x.csv", size=10, event_revision=1, upload=None, finished=True, owner=None):
    """What the API leaves behind when a user presses Finish batch."""
    owner, batch = owner or uuid.uuid4(), batch or uuid.uuid4()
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
    if following == "storing" and result is None:
        result = {"passed": True}
    if following == "executing" and result is None:
        result = {"planSha256": run["plan_hash"]}
    if following == "validating_outputs" and result is None:
        result = {"outputSha256": run["approval"]["output"]["hash"]}
    return conn.execute("select worker_api.advance_run(%s, %s, %s, %s) as r", (run["run_id"], token or run["claim_token"], Jsonb(result or {}), following)).fetchone()["r"]


def ask(conn, run, *asked):
    """Measure the files, then ask."""
    for s in ("profiling", "generating_rules"):
        assert move(conn, run, s, {"datasets": {}}) == "ok"
    return conn.execute("select worker_api.ask_questions(%s, %s, %s) as r", (run["run_id"], run["claim_token"], Jsonb(asked or [QUESTION]))).fetchone()["r"]


def propose(conn, run, version=1, **changes):
    plan = {"batch": str(run["batch_id"]), "revision": run["revision"], "inputs": [{k: f[k] for k in ("dataset", "uploadId", "sha256")} for f in run["files"]],
            "version": version, "rules": [], **changes}
    return conn.execute("select worker_api.propose_plan(%s, %s, %s, '{}') as r", (run["run_id"], run["claim_token"], Jsonb({"plan": plan, "version": version, "hash": engine.plans.digest(plan)}))).fetchone()["r"]


def plan(conn, run, version=1):
    """Measure the files and propose a plan without asking anything."""
    for s in ("profiling", "generating_rules"):
        assert move(conn, run, s, {"datasets": {}}) == "ok"
    assert propose(conn, run, version) == "ok"


def person(user, function, *args):
    """What the API does for a signed-in person: their id comes from the token, and the function decides."""
    with psycopg.connect(url("verity_api")) as api:
        api.execute("select set_config('app.user_id', %s, true)", (str(user),))
        return api.execute(f"select app.{function}({', '.join(['%s'] * len(args))})", args).fetchone()[0]


def approver(admin, user):
    admin.execute("insert into app.approvers (user_id) values (%s) on conflict do nothing", (user,))


def decide_plan(admin, run, decision="approved", user=None, comment=None, **changes):
    version, digest, owner = row(admin, run, "plan_version, plan_hash, owner_id")
    approver(admin, owner)
    given = {"batch": run["batch_id"], "version": version, "hash": digest, **changes}
    return person(user or owner, "decide_plan", given["batch"], run["run_id"], given["version"], given["hash"], decision, comment if decision == "approved" else comment or "Because")


def approved(admin, worker, **sealed):
    """A batch whose first plan was approved, claimed again by a worker."""
    owner, batch = seal(admin, **sealed)
    return owner, batch, approve_first_plan(admin, worker, batch)


def approve_first_plan(admin, worker, batch):
    plan(worker, run := claim_batch(worker, batch))
    assert decide_plan(admin, run) == "ok"
    return claim_batch(worker, batch)


def described(run, artifacts=None, /, **changes):
    """What the worker says about the files it stored."""
    prefix = f"preparation/{run['owner_id']}/{run['batch_id']}/r{run['revision']}/{run['run_id']}/{run['attempt']}"
    artifacts = artifacts or [{"name": "customers.clean.csv", "path": f"{prefix}/customers.clean.csv", "sha256": "a" * 64, "bytes": 5}]
    return {"run": str(run["run_id"]), "batch": str(run["batch_id"]), "revision": run["revision"], "inputs": [{k: f[k] for k in ("dataset", "uploadId", "sha256")} for f in run["files"]],
            "planVersion": run["plan_version"], "planSha256": run["plan_hash"], "transformationVersion": "t" * 64, "files": [{k: f[k] for k in f if k != "path"} for f in artifacts],
            "totals": {}, "checks": [], **changes}, artifacts


def submit(conn, run, artifacts=None, /, **changes):
    manifest, artifacts = described(run, artifacts, **changes)
    return conn.execute("select worker_api.submit_output(%s, %s, %s, %s, %s) as r",
                        (run["run_id"], run["claim_token"], Jsonb(manifest), engine.plans.digest(manifest), Jsonb(artifacts))).fetchone()["r"]


def decide_output(admin, run, decision="approved", user=None, comment=None, **changes):
    digest = admin.execute("select hash from app.outputs where run_id = %s order by plan_version desc limit 1", (run["run_id"],)).fetchone()
    given = {"batch": run["batch_id"], "hash": digest and digest[0], **changes}
    return person(user or row(admin, run, "owner_id")[0], "decide_output", given["batch"], run["run_id"], given["hash"], decision, comment if decision == "approved" else comment or "Because")


def handed_over(admin, worker, **sealed):
    """A batch whose cleaned files wait for the second decision."""
    owner, batch, run = approved(admin, worker, **sealed)
    assert move(worker, run, "executing") == "ok" and submit(worker, run) == "ok"
    return owner, batch, run


def approve_output(admin, worker, run, artifacts=None):
    """From an approved plan to a worker that holds the run again with its approved output."""
    assert move(worker, run, "executing") == "ok" and submit(worker, run, artifacts) == "ok" and decide_output(admin, run) == "ok"
    return claim_batch(worker, run["batch_id"])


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
    assert claim(worker) is None and claim_batch(worker, RETAINED) is None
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


# ---------- Asking for one batch ----------
def claim_batch(conn, batch):
    return conn.execute("select * from worker_api.claim_batch_run(%s)", (batch,)).fetchone()


def everything_about(admin, batch):
    """Every stored row of a batch, as text, so "untouched" means no column changed."""
    return [admin.execute(f"select t::text from app.{t} t where t::text like %s order by 1", (f"%{batch}%",)).fetchall()
            for t in ("batches", "uploads", "events", "email_outbox", "runs")]


def expire(admin, run, attempt=None):
    admin.execute("update app.runs set lease_until = now() - interval '1 second', attempt = coalesce(%s, attempt) where id = %s", (attempt, run["run_id"]))


def test_asking_for_one_batch_leaves_every_other_batch_untouched(admin, worker):
    _, stopped = seal(admin)
    abandoned = claim(worker)
    _, due = seal(admin)
    expire(admin, claim_batch(worker, due))  # an unscoped claim would take this one next
    _, new = seal(admin)                     # and queue a run for this one
    expire(admin, abandoned, attempt=3)      # and close this one, with an email
    _, wanted = seal(admin)
    before = [everything_about(admin, b) for b in (stopped, due, new)]
    run = claim_batch(worker, wanted)
    assert run["batch_id"] == wanted and run["files"][0]["accepted"] and run["attempt"] == 1
    assert claim_batch(worker, wanted) is None  # others are still waiting, and are not offered instead
    assert [everything_about(admin, b) for b in (stopped, due, new)] == before
    assert [claim(worker)["batch_id"] for _ in range(2)] == [due, new]  # normal claiming still finds them, oldest run first


@pytest.mark.parametrize("case", ["missing", "null", "unfinished", "claimed", "waiting to retry", "prepared", "stopped three times", "revised"])
def test_a_batch_that_cannot_be_claimed_is_never_replaced_by_another(admin, worker, case):
    if case in ("missing", "null"):
        wanted = uuid.uuid4() if case == "missing" else None
    else:
        _, wanted = seal(admin, finished=case != "unfinished")
    if case in ("claimed", "waiting to retry", "prepared", "stopped three times", "revised"):
        run = claim_batch(worker, wanted)
        if case == "waiting to retry":
            assert end(worker, run, "queued", code="worker_error", message="x") == "queued"
        elif case == "prepared":
            end(worker, run, "failed", code="x", message="x")
        elif case == "stopped three times":
            expire(admin, run, attempt=3)
        elif case == "revised":
            admin.execute("update app.batches set status = 'collecting', sealed_at = null, revision = 2 where id = %s", (wanted,))
    _, other = seal(admin)
    expire(admin, claim_batch(worker, other))  # due now, so any fallback would take it
    before = everything_about(admin, other)
    assert claim_batch(worker, wanted) is None
    assert everything_about(admin, other) == before
    assert claim(worker)["batch_id"] == other


@pytest.mark.parametrize("wanted", [0, 1])
def test_either_of_two_waiting_batches_can_be_asked_for(admin, worker, wanted):
    batches = [seal(admin)[1], seal(admin)[1]]
    untouched = everything_about(admin, batches[1 - wanted])
    assert claim_batch(worker, batches[wanted])["batch_id"] == batches[wanted]
    assert everything_about(admin, batches[1 - wanted]) == untouched


def test_a_stopped_workers_batch_can_be_asked_for_again(admin, worker):
    _, batch = seal(admin)
    first = claim_batch(worker, batch)
    expire(admin, first)
    second = claim_batch(worker, batch)
    assert (second["run_id"], second["attempt"]) == (first["run_id"], 2) and move(worker, first, "profiling") == "lost_claim"


def test_racing_workers_never_share_a_batch_or_leave_their_own(admin):
    for _ in range(25):
        (_, a), (_, b) = seal(admin), seal(admin)
        asked = [a, a, b, None]  # None = a normal worker; the role may hold only a few connections
        got, start = [None] * len(asked), threading.Barrier(len(asked))

        def race(i):
            with notify.connect(url("verity_worker")) as conn:
                start.wait(10)
                got[i] = claim_batch(conn, asked[i]) if asked[i] else claim(conn)

        threads = [threading.Thread(target=race, args=(i,)) for i in range(len(asked))]
        [t.start() for t in threads], [t.join(30) for t in threads]
        taken = [r["batch_id"] for r in got if r]
        assert sorted(taken) == sorted({a, b})  # each handed out exactly once
        assert all(r is None or want in (None, r["batch_id"]) for want, r in zip(asked, got))


def test_only_the_worker_may_ask_and_only_through_its_own_functions(admin, worker):
    for name in ("claim_run()", "claim_batch_run(uuid)"):
        assert admin.execute(
            "select proowner::regrole::text, prosecdef, proconfig, (select array_agg(distinct a.grantee::regrole::text order by a.grantee::regrole::text) from aclexplode(proacl) a) "
            "from pg_proc where oid = %s::regprocedure", (f"worker_api.{name}",)).fetchone() == ("verity_fn_owner", True, ['search_path=""'], ["verity_fn_owner", "verity_worker"])
    for role in ("anon", "authenticated", "service_role", "verity_api", "verity_worker"):
        assert not admin.execute("select has_function_privilege(%s, 'app.claim_run(uuid)', 'execute')", (role,)).fetchone()[0]
    for role, schema in (("verity_fn_owner", "worker_api"), ("verity_worker", "app"), ("verity_worker", "worker_api")):
        assert not admin.execute("select has_schema_privilege(%s, %s, 'create')", (role, schema)).fetchone()[0]
    with pytest.raises(psycopg.errors.InsufficientPrivilege):
        worker.execute("select * from app.claim_run(null)")
    with psycopg.connect(url("verity_api")) as api, pytest.raises(psycopg.errors.InsufficientPrivilege):
        api.execute("select * from worker_api.claim_batch_run(gen_random_uuid())")


# ---------- Who may write ----------
def test_a_stopped_worker_is_replaced_and_can_no_longer_write(admin, worker):
    _, batch, first = approved(admin, worker)
    assert first["attempt"] == 2 and first["approval"]["planHash"] == first["plan_hash"]
    expire(admin, first)
    assert move(worker, first, "executing") == "lost_claim"
    second = claim(worker)
    assert second["run_id"] == first["run_id"] and second["attempt"] == 3 and second["plan_hash"] == first["plan_hash"]  # the approved plan is kept
    assert move(worker, first, "executing") == "lost_claim" and end(worker, first, "failed") == "lost_claim"
    assert row(admin, second, "status, plan_version") == ("checking_approval", 1) and move(worker, second, "executing") == "ok"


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
    for wrong in ("executing", "storing", "ready_for_review", "plan_frozen", "awaiting_approval", "nonsense"):
        with pytest.raises(psycopg.errors.RaiseException):
            move(worker, run, wrong)
    with pytest.raises(psycopg.errors.RaiseException):
        end(worker, run, "ready_for_review", {}, [])


def test_only_a_validated_stored_result_is_ready_for_review(admin, worker):
    _, batch, run = approved(admin, worker)
    run = approve_output(admin, worker, run)
    move(worker, run, "validating_outputs")
    for result in ({"passed": False}, {}):
        with pytest.raises(psycopg.errors.RaiseException, match="only a validated result"):
            move(worker, run, "storing", result or {"x": 1})
    move(worker, run, "storing")
    with pytest.raises(psycopg.errors.RaiseException):
        end(worker, run, "ready_for_review", {"totals": {}})  # no stored files
    kept = run["approval"]["output"]["artifacts"]
    for other in ([], [{**kept[0], "sha256": "b" * 64}], [{**kept[0], "path": "preparation/other.csv"}]):
        with pytest.raises(psycopg.errors.RaiseException, match="only the approved output"):
            end(worker, run, "ready_for_review", {"totals": {}}, other)
    assert end(worker, run, "ready_for_review", {"totals": {}}, kept) == "ready_for_review"
    # Preparing a batch approves and loads nothing.
    assert admin.execute("select status, revision from app.batches where id = %s", (batch,)).fetchone() == ("ready_for_processing", 1)
    for table in ("app.reviews", "app.loads", "analytics.load_log"):
        assert admin.execute(f"select count(*) from {table} where batch_id = %s", (batch,)).fetchone()[0] == 0


def test_a_changed_plan_needs_the_next_version_and_its_own_approval(admin, worker):
    _, batch, run = approved(admin, worker)
    run = approve_output(admin, worker, run)
    move(worker, run, "validating_outputs"), move(worker, run, "repairing", {"passed": False})
    for wrong in (1, 3):
        with pytest.raises(psycopg.errors.RaiseException, match="next version"):
            propose(worker, run, wrong)
    assert propose(worker, run, 2) == "ok" and claim(worker) is None and row(admin, run) == ("awaiting_approval",)
    assert admin.execute("select plan_version, invalidated_by from app.approvals where run_id = %s", (run["run_id"],)).fetchall() == [(1, "new_plan")] * 2  # both approvals
    assert decide_plan(admin, run) == "ok"
    again = claim(worker)
    assert (again["plan_version"], again["approval"]["planVersion"]) == (2, 2) and move(worker, again, "executing") == "ok"
    assert [v for v, in admin.execute("select version from app.plans where run_id = %s order by 1", (run["run_id"],))] == [1, 2]  # both are kept


# ---------- No approval, no cleaning ----------
def test_no_worker_can_start_cleaning_without_the_approval(admin, worker):
    owner, _ = seal(admin)
    run = claim(worker)
    with pytest.raises(psycopg.errors.RaiseException):
        move(worker, run, "checking_approval")
    plan(worker, run)
    assert row(admin, run, "status, claim_token, lease_until") == ("awaiting_approval", None, None) and claim(worker) is None
    assert move(worker, run, "executing") == "lost_claim" and worker.execute("select worker_api.next_run_at() as t").fetchone()["t"] is None
    # Even a worker that got hold of the run, whatever put it there.
    token = uuid.uuid4()
    admin.execute("update app.runs set status = 'checking_approval', claim_token = %s, lease_until = now() + interval '1 hour' where id = %s", (token, run["run_id"]))
    with pytest.raises(psycopg.errors.RaiseException, match="no valid approval"):
        move(worker, run, "executing", {"planSha256": row(admin, run, "plan_hash")[0]}, token)


@pytest.mark.parametrize("spoil", [
    "update app.approvals set invalidated_at = now(), invalidated_by = 'new_plan' where run_id = %s",
    "update app.approvals set decision = 'rejected', comment = 'x' where run_id = %s",
    "update app.approvals set plan_hash = repeat('0', 64) where run_id = %s",
    "update app.approvals set inputs = '[]' where run_id = %s",
    "update app.approvals set revision = 2 where run_id = %s",
    "update app.runs set files = jsonb_set(files, '{0,sha256}', '\"changed\"') where id = %s",
    "update app.runs set plan = plan || '{\"rules\": [1]}' where id = %s",
    "delete from app.approvals where run_id = %s",
])
def test_an_approval_that_does_not_fit_exactly_is_worth_nothing(admin, worker, spoil):
    """A worker that already believes it may start is still stopped at the last moment."""
    _, _, run = approved(admin, worker)
    admin.execute(spoil, (run["run_id"],))
    with pytest.raises(psycopg.errors.RaiseException, match="no valid approval"):
        move(worker, run, "executing")


def test_an_approval_belongs_to_one_batch(admin, worker):
    _, _, mine = approved(admin, worker)
    owner, batch = seal(admin)
    plan(worker, other := claim_batch(worker, batch))
    assert decide_plan(admin, other, batch=mine["batch_id"]) == "not_found"
    assert decide_plan(admin, other, hash=mine["plan_hash"]) == "stale"  # the right run, somebody else's fingerprint
    assert claim_batch(worker, batch) is None


def test_the_worker_cannot_run_another_plan_than_the_approved_one(admin, worker):
    _, _, run = approved(admin, worker)
    with pytest.raises(psycopg.errors.RaiseException, match="no valid approval"):
        move(worker, run, "executing", {"planSha256": "0" * 64})


def test_a_plan_for_other_files_or_another_batch_is_refused(admin, worker):
    seal(admin)
    run = claim(worker)
    for s in ("profiling", "generating_rules"):
        move(worker, run, s, {"datasets": {}})
    for wrong in ({"batch": str(uuid.uuid4())}, {"revision": 2}, {"inputs": []}):
        with pytest.raises(psycopg.errors.RaiseException, match="not for this batch"):
            propose(worker, run, **wrong)


def test_a_plan_starts_once_even_when_approved_twice(admin, worker):
    _, batch = seal(admin)
    plan(worker, run := claim(worker))
    assert [decide_plan(admin, run), decide_plan(admin, run)] == ["ok", "ok"]
    assert admin.execute("select count(*) from app.approvals where run_id = %s", (run["run_id"],)).fetchone()[0] == 1
    first = claim(worker)
    assert claim(worker) is None and move(worker, first, "executing") == "ok"
    with pytest.raises(psycopg.errors.RaiseException):
        move(worker, first, "executing")
    assert decide_plan(admin, run, "rejected") == "already_decided"


# ---------- What a person decides ----------
def test_a_plan_is_decided_by_its_owner_who_is_on_the_list(admin, worker):
    owner, _ = seal(admin)
    plan(worker, run := claim(worker))
    version, digest = row(admin, run, "plan_version, plan_hash")
    assert person(owner, "decide_plan", run["batch_id"], run["run_id"], version, digest, "approved", None) == "not_approver"
    stranger = uuid.uuid4()
    approver(admin, stranger)
    assert decide_plan(admin, run, user=stranger) == "not_found"
    assert decide_plan(admin, run, version=2) == decide_plan(admin, run, hash="0" * 64) == "stale" and row(admin, run) == ("awaiting_approval",)
    assert person(None or uuid.uuid4(), "decide_plan", run["batch_id"], uuid.uuid4(), version, digest, "approved", None) == "not_found"


def test_a_rejected_plan_never_runs_and_sends_no_email(admin, worker):
    _, batch = seal(admin)
    plan(worker, run := claim(worker))
    with pytest.raises(psycopg.errors.CheckViolation):  # a reason is required
        decide_plan(admin, run, "rejected", comment=" ")
    assert decide_plan(admin, run, "rejected") == "ok" and row(admin, run, "status, finished_at is not null") == ("plan_rejected", True)
    assert claim(worker) is None and decide_plan(admin, run) == "already_decided"
    assert admin.execute("select count(*) from app.email_outbox where batch_id = %s and event_type = 'preparation_finished'", (batch,)).fetchone()[0] == 0


def test_revising_a_batch_ends_a_run_that_waits_for_a_person(admin, worker):
    owner, batch = seal(admin)
    plan(worker, run := claim(worker))
    admin.execute("update app.batches set status = 'collecting', sealed_at = null, revision = 2 where id = %s", (batch,))
    assert decide_plan(admin, run) == "stale" and claim(worker) is None and row(admin, run) == ("superseded",)


def the_question(admin, run):
    return admin.execute("select id from app.questions where run_id = %s order by position", (run["run_id"],)).fetchone()[0]


def answer(admin, run, decision, user=None, typed=None):
    return person(user or row(admin, run, "owner_id")[0], "answer_question", run["batch_id"], the_question(admin, run), Jsonb(decision), typed)


def test_a_run_waits_for_its_answers_and_goes_on_with_them(admin, worker):
    owner, batch = seal(admin)
    assert ask(worker, run := claim(worker)) == "ok" and row(admin, run) == ("awaiting_answers",) and claim(worker) is None
    submit = lambda user=owner: person(user, "submit_answers", batch, run["run_id"])
    assert submit() == "unanswered" and submit(uuid.uuid4()) == "not_found" and answer(admin, run, NORTH, uuid.uuid4()) == "not_found"
    assert answer(admin, run, NORTH, typed="N. means North") == "ok" and answer(admin, run, NORTH) == "ok"  # the second changes nothing
    assert answer(admin, run, SOUTH) == "ok"
    assert admin.execute("select version, decision, typed from app.answers where question_id = %s order by 1", (the_question(admin, run),)).fetchall() == [(1, NORTH, "N. means North"), (2, SOUTH, None)]
    assert [submit(), submit()] == ["ok", "ok"]
    again = claim(worker)
    assert row(admin, again) == ("generating_rules",) and again["questions"][0]["decision"] == SOUTH and again["profile"] == {"datasets": {}} and again["approval"] is None
    assert answer(admin, run, NORTH) == "too_late"  # a worker is using them
    assert propose(worker, again) == "ok" and decide_plan(admin, run) == "ok"


@pytest.mark.parametrize("decision", [
    {}, {"map": {}}, {"map": {"N.": "Atlantis"}}, {"map": {"N.": "North", "X": "South"}}, {"map": {"S.": "South"}}, {"map": {"N.": 1}}, {"map": [], "x": 1}, [], "North", None,
    {**NORTH, "sql": "drop table app.runs"}, {"formats": ["DD/MM/YYYY"]}, {"map": {"N.": "North'); drop table app.runs; --"}}, {"map": {"N.": ["North"]}}, {"map": "N."}])
def test_an_answer_holds_only_what_the_question_offered(admin, worker, decision):
    seal(admin)
    ask(worker, run := claim(worker))
    assert answer(admin, run, decision) == "invalid_answer"
    assert admin.execute("select count(*) from app.answers where question_id = %s", (the_question(admin, run),)).fetchone()[0] == 0


@pytest.mark.parametrize("kind, decision, good", [
    ("single", {"formats": ["DD/MM/YYYY"]}, True), ("single", {"formats": []}, True), ("single", {"formats": ["DD/MM/YYYY", "MM/DD/YYYY"]}, False),
    ("multiple", {"formats": ["DD/MM/YYYY", "MM/DD/YYYY"]}, True), ("multiple", {"formats": ["eval()"]}, False), ("multiple", {"formats": "DD/MM/YYYY"}, False)])
def test_date_answers_choose_from_the_offered_formats(admin, kind, decision, good):
    body = {"subject": "date", "kind": kind, "allowed": ["DD/MM/YYYY", "MM/DD/YYYY"]}
    assert admin.execute("select app.valid_answer(%s, %s)", (Jsonb(body), Jsonb(decision))).fetchone()[0] is good


def test_changing_an_answer_withdraws_the_approval(admin, worker):
    owner, batch = seal(admin)
    ask(worker, run := claim(worker))
    submit = lambda: person(owner, "submit_answers", batch, run["run_id"])
    answer(admin, run, NORTH), submit(), propose(worker, claim(worker))
    assert decide_plan(admin, run) == "ok" and row(admin, run) == ("queued",)
    assert answer(admin, run, ASIDE) == "ok" and row(admin, run) == ("awaiting_answers",) and claim(worker) is None
    assert admin.execute("select invalidated_by from app.approvals where run_id = %s", (run["run_id"],)).fetchall() == [("answer_changed",)]
    assert decide_plan(admin, run) == "already_decided"  # version 1 can't be approved a second time
    assert submit() == "ok" and propose(worker, claim(worker), 2) == "ok" and decide_plan(admin, run) == "ok"
    assert claim(worker)["approval"]["planVersion"] == 2


def choice(subject, key, *values):
    return {"key": f"customers.{key}", "required": True, "body": {"dataset": "customers", "column": key, "count": 4, "subject": subject, "kind": "single", "found": [], "title": "Which?",
            "why": "w", "effect": "e", "choices": [{"value": v, "label": v, "detail": None, "suggested": False, "says": v} for v in values]}}


def test_questions_about_the_columns_come_first_and_a_new_answer_retires_what_followed(admin, worker):
    """Columns, then values. Another column means other values: the old questions leave, and come back with their answer if they are asked again."""
    owner, batch = seal(admin)
    admin.execute("update app.uploads set layout = '{\"formats\": []}' where batch_id = %s", (batch,))
    ask_now = lambda run, *asked: worker.execute("select worker_api.ask_questions(%s, %s, %s) as r", (run["run_id"], run["claim_token"], Jsonb(asked))).fetchone()["r"]
    question = lambda run, key: admin.execute("select id from app.questions where run_id = %s and key = %s and retired_at is null", (run["run_id"], f"customers.{key}")).fetchone()
    say = lambda run, key, decision, user=owner: person(user, "answer_question", batch, question(run, key)[0], Jsonb(decision), None)
    hand_in = lambda run: person(owner, "submit_answers", batch, run["run_id"])
    column, value = choice("column", "age", "c1", "c2"), choice("number", "premium", "1,234.50", "set_aside")

    run = claim(worker)
    assert run["files"][0]["layout"] == {"formats": []} and move(worker, run, "profiling") == "ok"
    with pytest.raises(psycopg.errors.RaiseException, match="while it is measured"):
        ask_now(run, value)  # a question about values, before anything was measured
    assert ask_now(run, column) == "ok" and row(admin, run) == ("awaiting_answers",) and claim(worker) is None
    assert say(run, "age", {"choice": "c1"}, user=uuid.uuid4()) == "not_found"
    for wrong in ({"choice": "c3"}, {"choice": 1}, {"choice": "c1", "more": 1}, {}, {"choice": None}, {"map": {}}):
        assert say(run, "age", wrong) == "invalid_answer", wrong
    assert hand_in(run) == "unanswered" and say(run, "age", {"choice": "c1"}) == "ok" and hand_in(run) == "ok"

    run = claim(worker)
    assert run["profile"] is None and [q["decision"] for q in run["questions"]] == [{"choice": "c1"}]  # nothing was measured yet
    for s in ("profiling", "generating_rules"):
        assert move(worker, run, s, {"datasets": {}}) == "ok"
    with pytest.raises(psycopg.errors.RaiseException, match="while it is measured"):
        ask_now(run, column)
    assert ask_now(run, value) == "ok" and say(run, "premium", {"choice": "1,234.50"}) == "ok" and hand_in(run) == "ok"

    run = claim(worker)
    assert run["profile"] is not None and propose(worker, run) == "ok" and decide_plan(admin, run) == "ok"
    assert say(run, "age", {"choice": "c2"}) == "ok" and row(admin, run) == ("awaiting_answers",)  # the approval is gone
    assert question(run, "premium") is None and question(run, "age") and hand_in(run) == "ok"
    old = admin.execute("select id from app.questions where run_id = %s and key = 'customers.premium'", (run["run_id"],)).fetchone()[0]
    assert person(owner, "answer_question", batch, old, Jsonb({"choice": "set_aside"}), None) == "stale"

    run = claim(worker)
    assert run["profile"] is None and [q["key"] for q in run["questions"]] == ["customers.age"]
    for s in ("profiling", "generating_rules"):
        assert move(worker, run, s, {"datasets": {}}) == "ok"
    assert ask_now(run, value) == "ok" and question(run, "premium")[0] == old and hand_in(run) == "ok"  # the same question again, still answered
    run = claim(worker)
    assert {q["key"]: q["decision"] for q in run["questions"]} == {"customers.age": {"choice": "c2"}, "customers.premium": {"choice": "1,234.50"}}
    assert propose(worker, run, 2) == "ok"


def test_the_layout_comes_before_the_columns_and_changing_it_withdraws_the_approval(admin, worker):
    owner, batch = seal(admin)
    ask_now = lambda run, *asked: worker.execute("select worker_api.ask_questions(%s, %s, %s) as r", (run["run_id"], run["claim_token"], Jsonb(asked))).fetchone()["r"]
    open_ones = lambda run: dict(admin.execute("select key, id from app.questions where run_id = %s and retired_at is null", (run["run_id"],)).fetchall())
    say = lambda run, key, value: person(owner, "answer_question", batch, open_ones(run)[key], Jsonb({"choice": value}), None)
    layout, column = choice("format", "layout", "0", "1"), choice("column", "age", "c1", "c2")
    for asked, key, value in ((layout, "customers.layout", "1"), (column, "customers.age", "c1")):
        run = claim(worker)
        assert move(worker, run, "profiling") == "ok" and ask_now(run, asked) == "ok"
        assert say(run, key, "7") == "invalid_answer" and say(run, key, value) == "ok" and person(owner, "submit_answers", batch, run["run_id"]) == "ok"
    run = claim(worker)
    for s in ("profiling", "generating_rules"):
        assert move(worker, run, s, {"datasets": {}}) == "ok"
    assert propose(worker, run) == "ok" and decide_plan(admin, run) == "ok"
    assert say(run, "customers.layout", "0") == "ok" and row(admin, run) == ("awaiting_answers",)
    assert [*open_ones(run)] == ["customers.layout"]  # the columns belonged to the other reading
    assert admin.execute("select invalidated_by from app.approvals where run_id = %s", (run["run_id"],)).fetchone() == ("answer_changed",)
    assert person(owner, "submit_answers", batch, run["run_id"]) == "ok" and claim(worker)["profile"] is None


def test_asking_for_changes_goes_back_to_the_questions(admin, worker):
    owner, batch = seal(admin)
    plan(worker, run := claim(worker))
    assert decide_plan(admin, run, "revision_requested") == "nothing_to_change"  # no question was asked, so no answer can change it
    owner, batch = seal(admin)
    ask(worker, run := claim_batch(worker, batch))
    answer(admin, run, NORTH), person(owner, "submit_answers", batch, run["run_id"]), propose(worker, claim_batch(worker, batch))
    assert decide_plan(admin, run, "revision_requested", comment="Mid is wrong") == "ok" and row(admin, run) == ("awaiting_answers",)


def test_a_plan_cannot_be_proposed_over_an_open_question(admin, worker):
    seal(admin)
    ask(worker, run := claim(worker))
    token = uuid.uuid4()
    admin.execute("update app.runs set status = 'generating_rules', claim_token = %s, lease_until = now() + interval '1 hour' where id = %s", (token, run["run_id"]))
    with pytest.raises(psycopg.errors.RaiseException, match="no answer"):
        propose(worker, {**run, "claim_token": token})


def test_waiting_for_a_person_uses_up_no_tries(admin, worker):
    owner, batch = seal(admin)
    ask(worker, run := claim(worker))
    for i in range(1, 6):
        answer(admin, run, NORTH if i % 2 else SOUTH), person(owner, "submit_answers", batch, run["run_id"])
        assert propose(worker, claim(worker), i) == "ok"
    assert decide_plan(admin, run) == "ok"
    for expected in ("queued", "queued", "failed"):  # and a problem still gets three
        again = claim(worker)
        assert end(worker, again, "queued", code="worker_error", message="x") == expected
        admin.execute("update app.runs set lease_until = now() where id = %s and finished_at is null", (run["run_id"],))


def test_an_answer_and_a_starting_worker_cannot_overlap(admin, worker):
    """Either the change wins and the worker finds nothing to do, or the worker wins and the change is refused. Never both."""
    seen = set()
    for _ in range(12):
        owner, batch = seal(admin)
        ask(worker, run := claim_batch(worker, batch))
        answer(admin, run, NORTH), person(owner, "submit_answers", batch, run["run_id"]), propose(worker, claim_batch(worker, batch)), decide_plan(admin, run)
        got, start = {}, threading.Barrier(2)

        def work():
            with notify.connect(url("verity_worker")) as conn:
                start.wait(10)
                got["claim"] = claim_batch(conn, batch)

        def change():
            start.wait(10)
            got["answer"] = answer(admin2, run, SOUTH)

        with psycopg.connect(url("supabase_admin"), autocommit=True) as admin2:
            threads = [threading.Thread(target=f) for f in (work, change)]
            [t.start() for t in threads], [t.join(30) for t in threads]
        assert (got["claim"] is None) == (got["answer"] == "ok") and got["answer"] in ("ok", "too_late")
        if got["claim"]:
            assert got["claim"]["approval"] and move(worker, got["claim"], "executing") == "ok"
        seen.add(got["answer"])
    assert seen


def test_nobody_can_rewrite_history_or_decide_around_the_functions(admin, worker):
    owner, _, run = approved(admin, worker)
    for table in ("questions", "answers", "plans", "approvals", "outputs"):
        for role in ("verity_api", "verity_worker", "anon", "authenticated", "service_role"):
            for right in ("insert", "update", "delete"):
                assert not admin.execute("select has_table_privilege(%s, %s, %s)", (role, f"app.{table}", right)).fetchone()[0], (role, table, right)
        assert not admin.execute("select has_table_privilege('verity_fn_owner', %s, 'delete')", (f"app.{table}",)).fetchone()[0]
        assert admin.execute("select has_any_column_privilege('verity_fn_owner', %s, 'update')", (f"app.{table}",)).fetchone()[0] is (table in ("approvals", "questions"))  # to withdraw one, or to retire one
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            worker.execute(f"select * from app.{table}")
    assert admin.execute("select array_agg(attname::text) from pg_attribute where attrelid = 'app.questions'::regclass and attnum > 0 and has_column_privilege('verity_fn_owner', attrelid, attnum, 'update')").fetchone()[0] == ["retired_at"]
    with psycopg.connect(url("verity_api")) as api, pytest.raises(psycopg.errors.InsufficientPrivilege):
        api.execute("select artifacts from app.outputs")  # storage paths
    for name in ("valid_answer(jsonb,jsonb)", "unanswered(uuid)", "plan_approval(app.runs)", "output_approval(app.runs)", "withdraw_approval(uuid,text)", "wait_for_person(uuid,text,jsonb)", "claim_run(uuid)", "profile_of(uuid)", "question_round(jsonb)"):
        for role in ("verity_api", "verity_worker", "anon", "authenticated", "service_role"):
            assert not admin.execute("select has_function_privilege(%s, %s, 'execute')", (role, f"app.{name}")).fetchone()[0], (role, name)
    for name in ("answer_question(uuid,uuid,jsonb,text)", "submit_answers(uuid,uuid)", "decide_plan(uuid,uuid,int,text,text,text)", "decide_output(uuid,uuid,text,text,text)"):
        for role in ("verity_worker", "anon", "authenticated", "service_role"):  # a worker can't approve its own work
            assert not admin.execute("select has_function_privilege(%s, %s, 'execute')", (role, f"app.{name}")).fetchone()[0], (role, name)
    with psycopg.connect(url("verity_api")) as api:
        for user, plans in ((owner, 1), (uuid.uuid4(), 0)):
            api.execute("select set_config('app.user_id', %s, true)", (str(user),))
            assert api.execute("select (select count(*) from app.plans where run_id = %s), (select count(*) from app.approvals where run_id = %s)", (run["run_id"],) * 2).fetchone() == (plans, plans)


# ---------- No second approval, no Great Expectations ----------
def test_phase_4_great_expectations_cannot_start_without_an_approved_output(admin, worker):
    _, _, run = approved(admin, worker)
    move(worker, run, "executing")
    with pytest.raises(psycopg.errors.RaiseException):
        move(worker, run, "validating_outputs", {"outputSha256": "c" * 64})


def test_a_run_waits_for_the_second_approval_and_goes_on_without_cleaning(admin, worker):
    owner, batch, run = handed_over(admin, worker)
    assert row(admin, run, "status, claim_token, lease_until") == ("awaiting_output_review", None, None) and claim(worker) is None and claim_batch(worker, batch) is None
    assert worker.execute("select worker_api.next_run_at() as t").fetchone()["t"] is None and submit(worker, run) == "lost_claim"  # sent twice
    # Even a worker that got hold of the run, whatever put it there.
    token = uuid.uuid4()
    admin.execute("update app.runs set status = 'checking_output', claim_token = %s, lease_until = now() + interval '1 hour' where id = %s", (token, run["run_id"]))
    digest = admin.execute("select hash from app.outputs where run_id = %s", (run["run_id"],)).fetchone()[0]
    with pytest.raises(psycopg.errors.RaiseException, match="output has no valid approval"):
        move(worker, run, "validating_outputs", {"outputSha256": digest}, token)
    admin.execute("update app.runs set status = 'awaiting_output_review', claim_token = null, lease_until = null where id = %s", (run["run_id"],))

    assert decide_output(admin, run) == "ok"
    again = claim(worker)
    assert row(admin, again) == ("checking_output",) and again["approval"]["output"]["hash"] == digest and again["approval"]["output"]["manifest"]["run"] == str(run["run_id"])
    with pytest.raises(psycopg.errors.RaiseException):
        move(worker, again, "executing")  # never cleaned a second time
    with pytest.raises(psycopg.errors.RaiseException, match="output has no valid approval"):
        move(worker, again, "validating_outputs", {"outputSha256": "0" * 64})
    assert move(worker, again, "validating_outputs") == "ok"
    with pytest.raises(psycopg.errors.RaiseException):
        move(worker, again, "validating_outputs")
    # The worker dies during the checks: the next one starts at the approved files again, and the old one can't write.
    expire(admin, again)
    third = claim(worker)
    assert row(admin, third) == ("checking_output",) and move(worker, again, "storing") == "lost_claim" and move(worker, third, "validating_outputs") == "ok"
    assert admin.execute("select count(*) from app.run_steps where run_id = %s and status = 'executing'", (run["run_id"],)).fetchone()[0] == 1


@pytest.mark.parametrize("spoil", [
    "update app.approvals set invalidated_at = now(), invalidated_by = 'new_plan' where stage = 'output' and run_id = %s",
    "update app.approvals set invalidated_at = now(), invalidated_by = 'new_plan' where stage = 'plan' and run_id = %s",
    "update app.approvals set decision = 'rejected', comment = 'x' where stage = 'output' and run_id = %s",
    "update app.approvals set plan_hash = repeat('0', 64) where stage = 'output' and run_id = %s",
    "update app.approvals set inputs = '[]' where stage = 'output' and run_id = %s",
    "update app.approvals set transformation_version = 'x' where stage = 'output' and run_id = %s",
    "update app.approvals set approver_id = gen_random_uuid() where stage = 'output' and run_id = %s",
    "update app.approvals set revision = 2 where stage = 'output' and run_id = %s",
    "update app.runs set files = jsonb_set(files, '{0,sha256}', '\"changed\"') where id = %s",
    "update app.runs set plan = plan || '{\"rules\": [1]}' where id = %s",
    "delete from app.approvals where stage = 'output' and run_id = %s",
])
def test_a_second_approval_that_does_not_fit_exactly_is_worth_nothing(admin, worker, spoil):
    _, _, run = approved(admin, worker)
    run = approve_output(admin, worker, run)
    admin.execute(spoil, (run["run_id"],))
    with pytest.raises(psycopg.errors.RaiseException, match="output has no valid approval"):
        move(worker, run, "validating_outputs")


@pytest.mark.parametrize("stage", ["storing", "ready_for_review"])
def test_the_second_approval_is_asked_for_until_the_end(admin, worker, stage):
    _, _, run = approved(admin, worker)
    run = approve_output(admin, worker, run)
    move(worker, run, "validating_outputs")
    if stage == "ready_for_review":
        move(worker, run, "storing")
    admin.execute("update app.approvals set invalidated_at = now(), invalidated_by = 'new_plan' where stage = 'output' and run_id = %s", (run["run_id"],))
    with pytest.raises(psycopg.errors.RaiseException, match="approv"):
        move(worker, run, "storing") if stage == "storing" else end(worker, run, "ready_for_review", {}, run["approval"]["output"]["artifacts"])


def test_a_result_is_decided_once_by_its_listed_owner_as_it_was_shown(admin, worker):
    owner, batch, run = handed_over(admin, worker)
    stranger, (_, other_batch, other) = uuid.uuid4(), handed_over(admin, worker)
    approver(admin, stranger)
    theirs = admin.execute("select hash from app.outputs where run_id = %s", (other["run_id"],)).fetchone()[0]
    assert decide_output(admin, run, user=stranger) == decide_output(admin, run, batch=other_batch) == "not_found"
    assert decide_output(admin, run, hash="0" * 64) == decide_output(admin, run, hash=theirs) == decide_output(admin, run, hash=None) == "stale"
    admin.execute("delete from app.approvers where user_id = %s", (owner,))
    assert decide_output(admin, run) == "not_approver"
    approver(admin, owner)
    assert row(admin, run) == ("awaiting_output_review",) and [decide_output(admin, run), decide_output(admin, run), decide_output(admin, run, "rejected")] == ["ok", "ok", "already_decided"]
    v = admin.execute("select batch_id, revision, plan_version, plan_hash, inputs = (select files from app.runs where id = run_id), transformation_version, approver_id, decision from app.approvals "
                      "where stage = 'output' and run_id = %s", (run["run_id"],)).fetchall()
    assert v == [(batch, 1, 1, run["plan_hash"], True, "t" * 64, owner, "approved")]
    first = claim_batch(worker, batch)
    assert first and claim_batch(worker, batch) is None  # approved twice, resumed once


def test_approving_and_rejecting_at_the_same_moment_leaves_one_decision(admin, worker):
    for _ in range(8):
        owner, batch, run = handed_over(admin, worker)
        digest = admin.execute("select hash from app.outputs where run_id = %s", (run["run_id"],)).fetchone()[0]
        got, start = {}, threading.Barrier(2)

        def press(decision):
            start.wait(10)
            got[decision] = person(owner, "decide_output", batch, run["run_id"], digest, decision, "Because")
        threads = [threading.Thread(target=press, args=(d,)) for d in ("approved", "rejected")]
        [t.start() for t in threads], [t.join(30) for t in threads]
        won = next(d for d in got if got[d] == "ok")
        assert sorted(got.values()) == ["already_decided", "ok"] and row(admin, run) == ("queued" if won == "approved" else "output_rejected",)
        assert (claim_batch(worker, batch) is not None) == (won == "approved")


def test_a_rejected_result_is_never_checked_and_sends_no_email(admin, worker):
    _, batch, run = handed_over(admin, worker)
    with pytest.raises(psycopg.errors.CheckViolation):  # a reason is required
        decide_output(admin, run, "rejected", comment=" ")
    assert decide_output(admin, run, "rejected") == "ok" and row(admin, run, "status, finished_at is not null, artifacts") == ("output_rejected", True, None)
    assert claim(worker) is None and decide_output(admin, run) == "already_decided"
    assert admin.execute("select count(*) from app.email_outbox where batch_id = %s and event_type = 'preparation_finished'", (batch,)).fetchone()[0] == 0


def test_a_returned_result_needs_a_new_plan_a_new_result_and_two_new_approvals(admin, worker):
    assert decide_output(admin, handed_over(admin, worker)[2], "revision_requested") == "nothing_to_change"  # no question was asked, so no answer can change it
    owner, batch = seal(admin)
    ask(worker, run := claim_batch(worker, batch))
    submit_answers = lambda: person(owner, "submit_answers", batch, run["run_id"])
    answer(admin, run, NORTH), submit_answers(), propose(worker, claim_batch(worker, batch)), decide_plan(admin, run)
    first = claim_batch(worker, batch)
    move(worker, first, "executing"), submit(worker, first)
    assert answer(admin, run, SOUTH) == "too_late"  # first say that the result is wrong
    assert decide_output(admin, run, "revision_requested", comment="Too many rows left out") == "ok" and row(admin, run) == ("awaiting_answers",)
    assert answer(admin, run, SOUTH) == submit_answers() == "ok"
    again = claim_batch(worker, batch)
    assert again["approval"] is None and propose(worker, again, 2) == "ok" and decide_output(admin, run) == "stale" and decide_plan(admin, run) == "ok"
    second = claim_batch(worker, batch)
    assert second["approval"]["output"] is None and row(admin, second) == ("checking_approval",)  # the old result is of no use
    third = approve_output(admin, worker, second)
    assert third["approval"]["output"]["manifest"]["planVersion"] == 2 and move(worker, third, "validating_outputs") == "ok"
    assert admin.execute("select stage, plan_version, decision, invalidated_by from app.approvals where run_id = %s order by decided_at", (run["run_id"],)).fetchall() == [
        ("plan", 1, "approved", "output_returned"), ("output", 1, "revision_requested", None), ("plan", 2, "approved", None), ("output", 2, "approved", None)]


def test_changing_an_answer_or_the_batch_withdraws_both_approvals(admin, worker):
    owner, batch = seal(admin)
    ask(worker, run := claim_batch(worker, batch))
    answer(admin, run, NORTH), person(owner, "submit_answers", batch, run["run_id"]), propose(worker, claim_batch(worker, batch)), decide_plan(admin, run)
    held = claim_batch(worker, batch)
    move(worker, held, "executing"), submit(worker, held), decide_output(admin, run)
    assert answer(admin, run, SOUTH) == "ok" and row(admin, run) == ("awaiting_answers",) and claim_batch(worker, batch) is None  # approved, but no worker had begun
    assert admin.execute("select invalidated_by from app.approvals where run_id = %s", (run["run_id"],)).fetchall() == [("answer_changed",)] * 2

    _, batch, run = handed_over(admin, worker)
    admin.execute("update app.batches set status = 'collecting', sealed_at = null, revision = 2 where id = %s", (batch,))
    assert decide_output(admin, run) == "stale" and claim(worker) is None and row(admin, run) == ("superseded",)


def test_a_worker_that_stops_before_handing_over_starts_the_cleaning_again(admin, worker):
    _, batch, run = approved(admin, worker)
    move(worker, run, "executing"), expire(admin, run)
    again = claim(worker)
    assert row(admin, again) == ("checking_approval",) and submit(worker, run) == "lost_claim" and again["approval"]["output"] is None
    assert move(worker, again, "executing") == submit(worker, again) == "ok"


@pytest.mark.parametrize("wrong", [
    {"run": str(uuid.uuid4())}, {"batch": str(uuid.uuid4())}, {"revision": 2}, {"planVersion": 2}, {"planSha256": "0" * 64}, {"inputs": []}, {"transformationVersion": None}, {"files": []}])
def test_a_result_for_anything_else_is_refused(admin, worker, wrong):
    _, _, run = approved(admin, worker)
    move(worker, run, "executing")
    with pytest.raises(psycopg.errors.RaiseException):
        submit(worker, run, **wrong)
    assert row(admin, run) == ("executing",)


def test_a_result_points_only_at_its_own_files(admin, worker):
    (_, _, run), (_, _, other) = approved(admin, worker), approved(admin, worker)
    with pytest.raises(psycopg.errors.RaiseException, match="only the result"):
        submit(worker, run)  # nothing was cleaned yet
    move(worker, run, "executing")
    mine, theirs = described(run)[1], described(other)[1]
    for artifacts in (theirs, [{**mine[0], "path": mine[0]["path"].replace("/r1/", "/r1/../")}], [{**mine[0], "path": None}], [{k: v for k, v in mine[0].items() if k != "path"}]):
        with pytest.raises(psycopg.errors.RaiseException, match="own"):
            submit(worker, run, artifacts)


def test_a_person_can_look_at_a_waiting_result_and_nobody_else_can(admin, worker):
    owner, _, run = handed_over(admin, worker)
    look = lambda user: person(user, "review_files", run["run_id"])
    assert look(owner)["outputs"][0]["path"].startswith(f"preparation/{owner}/") and look(uuid.uuid4()) is None
    decide_output(admin, run, "rejected")
    assert look(owner) is None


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
    files = lambda prefix: prefixes.append(prefix) or Folder(tmp_path, prefix)
    sandbox = FakeSandbox(verdict("customers.gender.missing"), verdict())
    now = lambda: admin.execute("select id as run_id, batch_id, status, plan_version from app.runs where batch_id = %s", (batch,)).fetchone()
    assert cli.drain(worker, files, sandbox) == 1 and now()[2] == "awaiting_answers" and cli.drain(worker, files, sandbox) == 0
    run = {"run_id": now()[0], "batch_id": batch}
    owner = row(admin, run, "owner_id")[0]
    for q, body in admin.execute("select id, body from app.questions where run_id = %s", (run["run_id"],)).fetchall():
        decision = {"map": dict.fromkeys((f["value"] for f in body["found"]), "North")} if body["subject"] == "spelling" else {"formats": body["allowed"][:1]}
        assert person(owner, "answer_question", batch, q, Jsonb(decision), None) == "ok"
    assert person(owner, "submit_answers", batch, run["run_id"]) == "ok"
    assert cli.drain(worker, files, sandbox) == 1 and now()[2:] == ("awaiting_approval", 1) and "/code/clean.py" not in sandbox.ran
    assert decide_plan(admin, run) == "ok" and cli.drain(worker, files, sandbox) == 1 and now()[2:] == ("awaiting_output_review", 1) and cli.drain(worker, files, sandbox) == 0
    assert decide_output(admin, run) == "ok" and cli.drain(worker, files, sandbox) == 1 and now()[2:] == ("awaiting_approval", 2)  # repaired, so it asks again
    assert decide_plan(admin, run) == "ok" and cli.drain(worker, files, sandbox) == 1 and now()[2:] == ("awaiting_output_review", 2)
    assert decide_output(admin, run) == "ok" and cli.drain(worker, files, sandbox) == 1
    assert sandbox.ran.count("/code/clean.py") == sandbox.ran.count("/code/validate_job.py") == 2  # once for each approved plan
    status, version, report, artifacts, finished = admin.execute(
        "select status, plan_version, report, artifacts, finished_at is not null from app.runs where batch_id = %s", (batch,)).fetchone()
    assert (status, version, finished) == ("ready_for_review", 2, True) and report["repairs"] == 1 and artifacts[0]["sha256"]
    steps = [s for s, in admin.execute("select s.status from app.run_steps s join app.runs r on r.id = s.run_id where r.batch_id = %s and s.finished_at is not null order by s.id", (batch,))]
    assert steps == ["verifying_inputs", "profiling", "generating_rules", "generating_rules", *STAGES[:4], "repairing", *STAGES]
    assert sandbox.ran.count("/code/profile_job.py") == 1  # measured once
    assert prefixes[0].startswith("preparation/") and f"/{batch}/r1/" in prefixes[0]
    assert "worker_api" not in json.dumps(report) and str(source) not in json.dumps(report)
    assert [o for o, in admin.execute("select origin from app.plans where run_id = %s order by version", (run["run_id"],))] == ["answers", "repair"]

    # A file that changed after it was accepted is refused, and the sandbox never starts.
    other = tmp_path / "changed.csv"
    other.write_bytes(b"customer_id\nC00002\n")
    _, batch = seal(admin, sha, path=str(other), size=other.stat().st_size)
    sandbox = FakeSandbox(verdict())
    cli.drain(worker, files, sandbox)
    assert admin.execute("select status, outcome_code from app.runs where batch_id = %s", (batch,)).fetchone() == ("blocked", "sha256_mismatch") and sandbox.ran == []


def test_a_batch_revised_mid_run_writes_no_result(admin, worker, tmp_path, monkeypatch):
    source = tmp_path / "customers.csv"
    source.write_bytes(b"customer_id\nC00001\n")
    _, batch = seal(admin, hashlib.sha256(source.read_bytes()).hexdigest(), path=str(source), size=source.stat().st_size)

    class Revising(FakeSandbox):
        def run(self, script, *rest):
            if script.endswith("clean.py"):
                admin.execute("update app.batches set status = 'collecting', sealed_at = null, revision = 2 where id = %s", (batch,))
            return super().run(script, *rest)
    monkeypatch.setattr(engine.questions, "ask", lambda *_: [])
    cli.drain(worker, lambda p: Folder(tmp_path, p), FakeSandbox())
    assert decide_plan(admin, dict(zip(("run_id", "batch_id"), admin.execute("select id, batch_id from app.runs where batch_id = %s", (batch,)).fetchone()))) == "ok"
    cli.drain(worker, lambda p: Folder(tmp_path, p), Revising(verdict()))
    assert admin.execute("select status, report, artifacts from app.runs where batch_id = %s", (batch,)).fetchone() == ("superseded", None, None)


def test_finishing_a_batch_wakes_the_worker(admin):
    with notify.connect(url("verity_worker")) as conn:
        conn.execute("listen verity_prepare")
        seal(admin)
        assert [n.channel for n in conn.notifies(timeout=5, stop_after=1)] == ["verity_prepare"]


# ---------- The commands ----------
@pytest.fixture
def command(admin, tmp_path, monkeypatch):
    """Runs the real command against the test database. Only the sandbox and Storage are stand-ins."""
    sandbox = FakeSandbox(verdict(), verdict())
    monkeypatch.setattr(cli, "settings", lambda names: {"VERITY_WORKER_DB": url("verity_worker")})
    monkeypatch.setattr(cli, "Sandbox", lambda: sandbox)
    monkeypatch.setattr(cli, "S3Files", lambda env, prefix: Folder(tmp_path, prefix))

    def seal_file():
        source = tmp_path / f"{uuid.uuid4()}.csv"  # every upload has its own path, as in Storage
        source.write_bytes(b"customer_id\nC00001\n")
        return seal(admin, hashlib.sha256(source.read_bytes()).hexdigest(), path=str(source), size=source.stat().st_size)[1]

    def run(*args):
        monkeypatch.setattr(cli.sys, "argv", ["prepare", *args])
        return cli.main()

    run.sandbox, run.seal = sandbox, seal_file
    run.result = lambda batch: admin.execute("select status, attempt from app.runs where batch_id = %s", (batch,)).fetchall()
    return run


@pytest.mark.parametrize("breaks", [False, True])
def test_the_batch_command_prepares_that_batch_and_exits(admin, worker, command, monkeypatch, capsys, breaks):
    _, other = seal(admin)
    expire(admin, claim(worker))
    wanted = command.seal()
    before = everything_about(admin, other)
    if breaks:
        monkeypatch.setattr(command.sandbox, "run", lambda *a, **k: 1 / 0)
    result = "queued" if breaks else "awaiting_answers"
    assert command("--batch", str(wanted)) == (1 if breaks else 0) and f"{wanted}: {result}" in capsys.readouterr().out
    assert command("--batch", str(wanted)) == 1 and "No other batch was touched" in capsys.readouterr().out  # asking again changes nothing
    assert command.result(wanted) == [(result, 1)]
    assert everything_about(admin, other) == before


def test_once_still_prepares_everything_waiting_then_stops(command, capsys):
    first, second = command.seal(), command.seal()
    assert command("--once") == 0 and "2 run(s) finished" in capsys.readouterr().out
    assert command.result(first) == command.result(second) == [("awaiting_answers", 1)]


def test_listening_prepares_what_waits_then_wakes_for_the_next_batch(command, monkeypatch):
    batches, drain = [command.seal()], cli.drain

    def drain_and_note(*args):
        done = drain(*args)
        if done and len(batches) == 2:
            raise KeyboardInterrupt  # how a person stops it
        if done:
            threading.Timer(0.5, lambda: batches.append(command.seal())).start()  # by now it sleeps with no time limit: only the wake-up helps
        return done

    monkeypatch.setattr(cli, "drain", drain_and_note)
    give_up = threading.Timer(20, lambda: signal.pthread_kill(threading.main_thread().ident, signal.SIGINT))  # a missed wake-up fails the test instead of hanging it
    before = signal.signal(signal.SIGINT, signal.default_int_handler)  # background jobs start with Ctrl+C ignored
    give_up.start()
    try:
        assert command() == 0
    finally:
        give_up.cancel()
        signal.signal(signal.SIGINT, before)
    assert [command.result(b) for b in batches] == [[("awaiting_answers", 1)]] * 2
