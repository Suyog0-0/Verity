"""Batches on hold, in a throwaway Postgres (scripts/test_db.sh): nothing finishes, prepares, loads or changes them."""
from __future__ import annotations

import importlib.util
import uuid
from pathlib import Path

import psycopg
import pytest

from test_load import as_user, claim, decide, loads, prepared, revise, rows, store  # noqa: F401 (fixture)
from test_prepare_db import DB, admin, claim_batch, seal, url, worker  # noqa: F401 (fixtures)
from verity_worker import load, notify

pytestmark = pytest.mark.skipif(not DB, reason="needs a database: run scripts/test_db.sh")
spec = importlib.util.spec_from_file_location("hold_batch", Path(__file__).parents[2] / "scripts/hold_batch.py")
script = importlib.util.module_from_spec(spec)
spec.loader.exec_module(script)
FINISH = "update app.batches set status = 'ready_for_processing', sealed_at = now() where id = %s"


@pytest.fixture
def setup():
    """The login the script uses on the hosted project. It isn't a superuser."""
    with psycopg.connect(url("postgres"), autocommit=True) as conn:
        yield conn


def history(admin, batch):
    return admin.execute("select type, revision, payload - 'heldReason' from app.events where batch_id = %s and type in ('batch_held', 'batch_released') order by id", (batch,)).fetchall()


def test_a_held_batch_cannot_be_finished_or_prepared_until_it_is_released(admin, worker, setup):
    owner, batch = seal(admin, finished=False)
    other_owner, other = seal(admin)
    assert "on hold: Keep as evidence" in script.change(setup, "hold", batch, " Keep as evidence ")

    for conn in (admin, setup):  # not even a superuser gets past the rule
        with pytest.raises(psycopg.errors.CheckViolation):
            conn.execute(FINISH, (batch,))
    for sql in (FINISH.replace("%s", f"'{batch}'"), f"update app.batches set expected_datasets = array['claims'] where id = '{batch}'",
                f"update app.batches set revision = 2 where id = '{batch}'", f"update app.uploads set status = 'superseded' where batch_id = '{batch}'",
                f"insert into app.uploads (id, owner_id, batch_id, revision, dataset, file_name, object_path, sha256, size_bytes) values (gen_random_uuid(), '{owner}', '{batch}', 1, 'claims', 'x', gen_random_uuid()::text, repeat('a', 64), 1)"):
        with pytest.raises(psycopg.errors.CheckViolation, match="on hold"):
            as_user(owner, sql + " returning 1")

    assert claim_batch(worker, batch) is None
    with notify.connect(url("verity_worker")) as restarted:  # a new worker knows nothing about the old one
        assert claim_batch(restarted, batch) is None
        assert claim_batch(restarted, other)["batch_id"] == other  # someone else's hold is nobody else's problem
    assert script.show(setup).count(str(batch)) == 1 and str(other) not in script.show(setup)

    script.change(setup, "release", batch, "Needed after all")
    assert history(admin, batch) == [("batch_held", 1, {"reason": "Keep as evidence", "by": "postgres"}), ("batch_released", 1, {"reason": "Needed after all", "by": "postgres"})]
    admin.execute(FINISH, (batch,))
    assert claim_batch(worker, batch)["batch_id"] == batch


def test_an_approved_load_never_runs_once_its_batch_is_held(admin, worker, setup, store):
    owner, batch, run = prepared(admin, worker, store)
    assert decide(owner, batch, run) == "ok"
    before = lambda: [admin.execute(f"select count(*) from app.{t} where batch_id = %s", (batch,)).fetchone()[0] for t in ("uploads", "runs", "reviews", "approvals", "email_outbox")]
    kept = before()
    with pytest.raises(psycopg.errors.RaiseException, match="only an open batch"):
        script.change(setup, "hold", batch, "Too late")  # stop it with Revise batch first
    revise(admin, batch)
    script.change(setup, "hold", batch, "Loaded in another batch")

    assert claim(worker, batch) is None and load.drain(worker, store) == 0
    assert decide(owner, batch, run) == "ok" and decide(owner, batch, run, "rejected", "x") == "already_decided"  # the old decision stays as it was
    assert as_user(owner, "select app.retry_load(%s, 2)", batch) in ("stale", "not_failed", "not_found")
    assert rows(admin, owner) == (0, 0, 0, 0) and loads(admin, batch) == [("superseded", "batch_revised")]
    assert before() == kept  # no file, run, approval or email came or went


def test_only_setup_holds_and_releases_and_always_with_a_reason(admin, worker, setup):
    owner, batch = seal(admin, finished=False)
    for role in ("verity_api", "verity_worker", "verity_reader"):
        for action in ("hold_batch", "release_batch"):
            with psycopg.connect(url(role)) as conn, pytest.raises(psycopg.errors.InsufficientPrivilege):
                conn.execute(f"select app.{action}(%s, 'x')", (batch,))
    script.change(setup, "hold", batch, "Real reason")
    for sql in (f"update app.batches set held_at = null, held_reason = null where id = '{batch}' returning 1",
                f"insert into app.batches (id, owner_id, expected_datasets, held_at, held_reason) values (gen_random_uuid(), '{owner}', array['claims'], now(), 'x') returning 1",
                f"insert into app.events (owner_id, batch_id, revision, type, dedupe_key) values ('{owner}', '{batch}', 1, 'batch_released', 'forged') returning 1"):
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            as_user(owner, sql)

    for action, target, reason, says in (("release", batch, "  ", "reason is required"), ("release", batch, None, "reason is required"), ("hold", batch, "Again", "already on hold"),
                                         ("release", uuid.uuid4(), "x", "there is no batch"), ("hold", seal(admin, finished=False)[1], "", "reason is required"), ("release", seal(admin, finished=False)[1], "x", "is not on hold")):
        with pytest.raises(psycopg.errors.RaiseException, match=says):
            script.change(setup, action, target, reason)
    assert len(history(admin, batch)) == 1 and "on hold: Real reason" in script.show(setup, batch)
