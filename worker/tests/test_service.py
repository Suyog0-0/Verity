"""What hosting relies on: a worker that wakes, shows it is alive, stops cleanly and leaves nothing half done. SMTP, the model and Storage are stand-ins."""
from __future__ import annotations

import hashlib
import os
import re
import signal
import shutil
import subprocess
import sys
import threading
import time
import tomllib
from datetime import datetime, timezone
from pathlib import Path

import psycopg
import pytest
from psycopg.rows import dict_row

from verity_worker import service

from test_load import ALL, Files, decide, loads, prepared, rows
from test_notify import queue, state
from test_prepare_db import DB, admin, decide_output, decide_plan, seal, url, worker  # noqa: F401 (fixtures)
from test_prepare_engine import FakeSandbox, Folder, verdict
from verity_worker import load, notify, service, status
from verity_worker.prepare import __main__ as prepare
from verity_worker.prepare.sandbox import Sandbox

needs_db = pytest.mark.skipif(not DB, reason="needs a database: run scripts/test_db.sh")
CHANNELS = {"prepare": ("verity_prepare", "next_run_at"), "load": ("verity_load", "next_load_at"), "email": ("verity_outbox", "next_outbox_at")}


@pytest.fixture(autouse=True)
def not_stopping():
    service.stopping.clear()
    yield
    service.stopping.set()  # a worker left running would keep one of the login's five connections, and the next test's work
    for thread in threading.enumerate():
        if "(serve)" in thread.name:
            thread.join(10)
            assert not thread.is_alive()
    service.stopping.clear()


@pytest.fixture
def quiet(admin):
    """Nothing waiting for any worker, and no worker seen yet."""
    admin.execute("update app.email_outbox set status = 'sent', claim_token = null, lock_until = null where status <> 'sent'")
    admin.execute("update app.loads set status = 'superseded', finished_at = now() where status in ('queued', 'loading')")
    admin.execute("delete from app.workers")
    return admin


def overview(conn):
    return {r["worker"]: r for r in conn.cursor(row_factory=dict_row).execute("select * from worker_api.overview()").fetchall()}


def until(true, seconds=10):
    end = time.monotonic() + seconds
    while not true():
        assert time.monotonic() < end, "it never happened"
        time.sleep(0.05)


def running(name, work):
    thread = threading.Thread(target=service.serve, args=(name, url("verity_worker"), *CHANNELS[name], work), daemon=True)
    thread.start()
    return thread


def a_file(admin, tmp_path):
    source = tmp_path / "customers.csv"
    source.write_bytes(b"customer_id\nC00001\n")
    return seal(admin, hashlib.sha256(source.read_bytes()).hexdigest(), path=str(source), size=source.stat().st_size)[1]


# ---------- Waking up and showing life ----------
@needs_db
def test_postgres_wakes_a_sleeping_worker_and_stopping_ends_it(quiet, worker):
    woken = []
    thread = running("email", lambda conn: woken.append(notify.drain(conn, "v@example.com", lambda _: None)))
    until(lambda: woken == [0])
    row_id = queue(quiet)
    until(lambda: state(quiet, row_id)[0] == "sent", 5)  # well before the next look a minute later
    seen = overview(worker)["email"]
    assert seen["host"] and seen["seen_at"] >= seen["started_at"]
    service.stopping.set()
    thread.join(5)
    assert not thread.is_alive()


@needs_db
def test_a_lost_wake_up_only_delays_the_work(quiet, monkeypatch):
    monkeypatch.setattr(service, "CHECK_S", 2)
    monkeypatch.setitem(CHANNELS, "email", ("nobody_calls_here", "next_outbox_at"))
    looks = []
    running("email", lambda conn: looks.append(notify.drain(conn, "v@example.com", lambda _: None)))
    until(lambda: looks == [0])
    row_id = queue(quiet)
    until(lambda: state(quiet, row_id)[0] == "sent")


def test_a_ping_never_stops_the_worker_or_shows_its_address(monkeypatch, caplog):
    class Conn:
        def execute(self, *_): pass
    asked = []

    def fails(address, timeout):
        asked.append(address)
        raise OSError("https://ping.test/secret refused")
    monkeypatch.setattr(service.urllib.request, "urlopen", fails)
    service.report_alive(Conn(), "load", datetime.now(timezone.utc))
    assert asked == []  # off unless it is set
    monkeypatch.setenv("WORKER_PING_URL", "https://ping.test/secret/")
    service.report_alive(Conn(), "load", datetime.now(timezone.utc))
    assert asked == ["https://ping.test/secret/verity-load"] and "OSError" in caplog.text and "secret" not in caplog.text


@needs_db
def test_the_overview_counts_every_kind_of_job(quiet, worker, tmp_path, monkeypatch, capsys):
    before = overview(worker)
    batch = a_file(quiet, tmp_path)
    store = Files()
    owner, approved, run = prepared(quiet, worker, store)
    decide(owner, approved, run)
    queue(quiet), quiet.execute("update app.email_outbox set status = 'sent' where event_type = 'preparation_finished'")
    now = overview(worker)
    assert [now[w]["waiting"] - before[w]["waiting"] for w in ("prepare", "load", "email")] == [1, 1, 1]
    assert now["prepare"]["done"] == before["prepare"]["done"] + 1 and now["load"]["oldest_waiting"]

    worker.execute("select * from worker_api.claim_batch_run(%s)", (batch,)), worker.execute("select * from worker_api.claim_outbox()")
    now = overview(worker)
    assert (now["prepare"]["waiting"], now["prepare"]["working"], now["email"]["working"]) == (0, 1, 1)
    quiet.execute("update app.runs set lease_until = now() where batch_id = %s", (batch,))  # its worker died
    now = overview(worker)["prepare"]
    assert (now["waiting"], now["retrying"], now["working"]) == (1, 1, 0)

    # The command says who is silent, and fails until all three are heard.
    monkeypatch.setattr(status, "settings", lambda names: {"VERITY_WORKER_DB": url("verity_worker")})
    assert status.main() == 1 and capsys.readouterr().out.count("NOT RUNNING") == 2  # an email is being sent, so that one is alive
    for name in CHANNELS:
        service.report_alive(worker, name, datetime.now(timezone.utc))
    assert status.main() == 0 and "NOT RUNNING" not in capsys.readouterr().out
    quiet.execute("update app.workers set seen_at = now() - interval '6 minutes' where name = 'load'")
    assert status.main() == 1


@needs_db
def test_only_the_worker_functions_reach_the_new_table(quiet):
    for role in ("verity_api", "verity_reader", "verity_worker"):
        with psycopg.connect(url(role)) as conn, pytest.raises(psycopg.errors.InsufficientPrivilege):
            conn.execute("select * from app.workers")
    for role in ("verity_api", "verity_reader"):
        with psycopg.connect(url(role)) as conn, pytest.raises(psycopg.errors.InsufficientPrivilege):
            conn.execute("select * from worker_api.overview()")


# ---------- Being told to stop ----------
@needs_db
def test_stopping_during_preparation_puts_the_run_back(quiet, worker, tmp_path):
    batch = a_file(quiet, tmp_path)

    class Interrupted(FakeSandbox):
        def run(self, script, read_only, writable, tick):
            service.stopping.set()
            tick()  # the real sandbox calls this every second, and removes its container if it raises
            raise AssertionError("it went on")
    assert prepare.drain(worker, lambda p: Folder(tmp_path, p), Interrupted(verdict())) == 1
    look = "select status, attempt, outcome_code, claim_token from app.runs where batch_id = %s"
    assert quiet.execute(look, (batch,)).fetchone() == ("queued", 1, "worker_stopping", None)
    assert prepare.drain(worker, lambda p: Folder(tmp_path, p), FakeSandbox(verdict())) == 0  # nothing new while stopping

    service.stopping.clear()
    quiet.execute("update app.runs set lease_until = now() where batch_id = %s", (batch,))
    assert prepare.drain(worker, lambda p: Folder(tmp_path, p), FakeSandbox(verdict())) == 1
    assert quiet.execute(look, (batch,)).fetchone()[:2] == ("awaiting_answers", 2)


@needs_db
def test_stopping_during_a_load_loads_nothing_and_the_next_one_loads_once(quiet, worker, monkeypatch):
    class Stopped(Files):
        def read(self, path):
            if "policies" in path:
                service.stopping.set()  # the customers are already staged
            return super().read(path)
    store = Stopped()
    owner, batch, run = prepared(quiet, worker, store, ALL)
    decide(owner, batch, run)
    assert load.drain(worker, store) == 1
    assert loads(quiet, batch) == [("queued", "load_interrupted")] and rows(quiet, owner) == (0, 0, 0, 0)
    assert quiet.execute("select count(*) from app.staging").fetchone()[0] == 0

    service.stopping.clear()
    quiet.execute("update app.loads set lease_until = now() where batch_id = %s", (batch,))
    assert load.drain(worker, Files(store)) == 1 and load.drain(worker, Files(store)) == 0
    assert loads(quiet, batch) == [("loaded", None)] and rows(quiet, owner) == (2, 1, 1, 1)


@needs_db
def test_stopping_during_an_email_finishes_it_and_leaves_the_rest(quiet, worker):
    ids = [queue(quiet) for _ in range(6)]  # one more than a worker takes at a time
    sent = []
    assert notify.drain(worker, "v@example.com", lambda m: (sent.append(m["Message-ID"]), service.stopping.set())) == 5
    assert sorted(state(quiet, i)[:2] for i in ids) == [("pending", 0)] + [("sent", 1)] * 5 and len(set(sent)) == 5


@needs_db
@pytest.mark.parametrize("ask, ends", [(signal.SIGTERM, 0), (signal.SIGKILL, -signal.SIGKILL)])
def test_a_real_process_stops_when_asked_and_a_killed_one_loses_nothing(quiet, worker, ask, ends):
    env = {**os.environ, "VERITY_WORKER_DB": url("verity_worker"), "SMTP_HOST": "127.0.0.1", "SMTP_PORT": "1", "SMTP_USER": "v@example.com", "SMTP_APP_PASSWORD": "x"}
    process = subprocess.Popen([sys.executable, "-m", "verity_worker.notify"], env=env, stderr=subprocess.PIPE, text=True)
    try:
        until(lambda: overview(worker)["email"]["seen_at"], 20)
        process.send_signal(ask)
        assert process.wait(10) == ends
    finally:
        process.kill()
    assert ("email: stopped" in process.stderr.read()) == (ends == 0)
    row_id = queue(quiet)
    assert notify.drain(worker, "v@example.com", lambda _: None) == 1 and state(quiet, row_id)[0] == "sent"


# ---------- All three together ----------
@needs_db
def test_the_three_workers_carry_a_batch_from_finished_to_loaded_within_their_connections(quiet, worker, tmp_path, monkeypatch):
    """Two copies of each, as during a careless release. Every step is read back from the database."""
    monkeypatch.setattr("verity_worker.prepare.questions.ask", lambda *_: [])
    outbox, store = [], Files()
    batch = a_file(quiet, tmp_path)
    owner = quiet.execute("select owner_id from app.batches where id = %s", (batch,)).fetchone()[0]
    body = b"customer_id,age,gender,region,join_date,source_row\nC00001,34,female,North,2020-01-15,1\n"
    worker.close()
    work = {"prepare": lambda c: prepare.drain(c, lambda p: Folder(tmp_path, p), FakeSandbox(verdict(), clean=body)), "load": lambda c: load.drain(c, store),
            "email": lambda c: notify.drain(c, "v@example.com", lambda m: outbox.append((m["Message-ID"], m["Subject"])))}
    threads = [running(name, work[name]) for name in ("prepare", "load", "email", "prepare", "load")]  # five is all the login allows
    step = lambda sql: quiet.execute(sql, (batch,)).fetchone()
    until(lambda: (step("select status from app.runs where batch_id = %s") or [""])[0] == "awaiting_approval")
    assert overview(quiet)["prepare"]["waiting"] == overview(quiet)["prepare"]["working"] == 0 == len(outbox)  # it is a person's turn, and nobody is emailed
    assert decide_plan(quiet, {"batch_id": batch, "run_id": step("select id from app.runs where batch_id = %s")[0]}) == "ok"
    until(lambda: step("select status from app.runs where batch_id = %s")[0] == "awaiting_output_review")
    assert overview(quiet)["prepare"]["waiting"] == overview(quiet)["prepare"]["working"] == 0 == len(outbox)  # a person's turn again
    assert decide_output(quiet, {"batch_id": batch, "run_id": step("select id from app.runs where batch_id = %s")[0]}) == "ok"
    until(lambda: step("select status from app.runs where batch_id = %s")[0] == "ready_for_review")
    until(lambda: len(outbox) == 1)
    time.sleep(1.5)
    assert step("select count(*) from app.loads where batch_id = %s")[0] == 0 and rows(quiet, owner) == (0, 0, 0, 0)  # it waits for a person
    with pytest.raises(psycopg.OperationalError, match="too many connections"):
        psycopg.connect(url("verity_worker"))  # a sixth is refused, and the API's own logins aren't affected
    psycopg.connect(url("verity_api")).close()

    run, artifacts = step("select id, artifacts from app.runs where batch_id = %s")
    store[artifacts[0]["path"]] = body
    quiet.execute("update app.runs set report = jsonb_set(report, '{datasets,customers,clean}', '1') where id = %s", (run,))  # the stand-in sandbox counts no real rows
    assert decide(owner, batch, run) == "ok"
    until(lambda: step("select status from app.batches where id = %s")[0] == "loaded")
    until(lambda: len(outbox) == 2)
    assert rows(quiet, owner) == (1, 0, 0, 1) and loads(quiet, batch) == [("loaded", None)]
    assert [s.split()[-1] for _, s in outbox] == ["review", "loaded"] and len({i for i, _ in outbox}) == 2
    service.stopping.set()
    for t in threads:
        t.join(5)
    assert not any(t.is_alive() for t in threads)


@pytest.mark.parametrize("found", [
    {"VERITY_WORKER_DB": "postgresql://verity_worker:hunter2@aws-1.pooler.supabase.com:5432/postgres"},
    {"VERITY_WORKER_DB": "postgresql://verity_worker:hunter2@localhost,db.example.com/postgres"},
    {"VERITY_WORKER_DB": "host=localhost hostaddr=203.0.113.9 password=hunter2"},
    {"VERITY_WORKER_DB": "service=hunter2"},
    {"VERITY_WORKER_DB": "password=hunter2"},
    {"VERITY_WORKER_DB": "not an address hunter2"},
    {"SUPABASE_S3_ENDPOINT": "https://hunter2.storage.supabase.co/storage/v1/s3"},
    {"SUPABASE_S3_ENDPOINT": "localhost:9000"},
    {"SMTP_HOST": "smtp.gmail.com"},
])
def test_a_worker_refuses_anything_that_is_not_on_this_computer(found, monkeypatch):
    with pytest.raises(SystemExit) as stopped:
        service.refuse_hosted(found)
    assert "no job was claimed" in str(stopped.value) and "hunter2" not in str(stopped.value)
    monkeypatch.setattr(service, "HOSTED_ALLOWED", True)  # what WORKER_ALLOW_HOSTED=yes on the command does
    service.refuse_hosted(found)


def test_a_worker_accepts_local_addresses_unless_libpq_is_told_to_go_elsewhere(monkeypatch):
    local = {"VERITY_WORKER_DB": "postgresql://verity_worker:x@127.0.0.1:5432/postgres", "SUPABASE_S3_ENDPOINT": "http://localhost:9000", "SMTP_HOST": "localhost", "OTHER": "x"}
    service.refuse_hosted(local)
    monkeypatch.setenv("PGHOSTADDR", "203.0.113.9")
    with pytest.raises(SystemExit):
        service.refuse_hosted(local)


@pytest.mark.parametrize("module", ["prepare", "load", "notify", "status"])
def test_every_worker_command_stops_before_connecting_to_a_hosted_address(module, tmp_path):
    env = {k: os.environ[k] for k in ("PATH", "HOME") if k in os.environ}
    # As in a real .env that points at production and even tries to switch the guard off.
    (tmp_path / ".env").write_text("WORKER_ALLOW_HOSTED=yes\nVERITY_WORKER_DB=postgresql://w:hunter2@db.invalid/postgres\nMODEL_CHAIN=gemini-3.5-flash-lite\n"
                                   "SUPABASE_S3_ENDPOINT=https://s3.invalid\nSUPABASE_S3_REGION=x\nSUPABASE_S3_ACCESS_KEY_ID=x\nSUPABASE_S3_SECRET_ACCESS_KEY=x\n"
                                   "SMTP_HOST=smtp.invalid\nSMTP_PORT=1\nSMTP_USER=x\nSMTP_APP_PASSWORD=x\n")
    r = subprocess.run([sys.executable, "-m", f"verity_worker.{module}"], cwd=tmp_path, env=env | {"PYTHONPATH": str(Path(service.__file__).parents[1])},
                       capture_output=True, text=True, timeout=60)
    assert r.returncode == 1 and "VERITY_WORKER_DB doesn't point at this computer" in r.stderr and "hunter2" not in r.stderr + r.stdout


@pytest.mark.parametrize("script", ["approvers", "check_setup", "hold_batch", "provision_db_roles"])
def test_a_script_for_the_live_project_starts_only_when_asked_on_the_command(script, tmp_path):
    root = Path(service.__file__).parents[2]
    shutil.copytree(root / "scripts", tmp_path / "scripts")  # these read the .env above their own folder: never the real one
    (tmp_path / ".env").write_text("VERITY_ALLOW_HOSTED=yes\nDATABASE_URL=postgresql://w:hunter2@db.invalid/postgres\n")
    env = {k: os.environ[k] for k in ("PATH", "HOME") if k in os.environ} | {"PYTHONPATH": str(root / "worker")}
    r = subprocess.run([sys.executable, tmp_path / "scripts" / f"{script}.py"], env=env, capture_output=True, text=True, timeout=60)
    assert r.returncode == 1 and "nothing was started" in r.stderr and "hunter2" not in r.stderr + r.stdout and "invalid" not in r.stderr


def test_the_version_command_names_only_packages_the_worker_image_has(capsys):
    from verity_worker import __main__ as versions
    project = tomllib.loads((Path(service.__file__).parents[1] / "pyproject.toml").read_text())["project"]
    assert versions.main() == 0 and "langgraph" in capsys.readouterr().out
    assert all(any(d.startswith(name) for d in project["dependencies"]) for name in versions.PACKAGES)


def test_a_sandbox_names_its_owner_and_the_worker_clears_only_its_own(monkeypatch):
    """Starting the local worker once removed the sandbox of a job run by hand on the same computer."""
    asked = []
    monkeypatch.setattr(service.socket, "gethostname", lambda: "this-host")
    monkeypatch.setattr(Sandbox, "_docker", staticmethod(lambda *args: asked.append(args) or "exited 0 false"))
    Sandbox().run("/code/x.py", {}, {})
    assert "verity.sandbox=this-host" in next(a for a in asked if a[0] == "run")
    assert "label=verity.sandbox=$$HOSTNAME " in (Path(service.__file__).parents[1] / "compose.yaml").read_text()


def test_no_worker_can_call_a_model():
    """V3 keeps every model call in the API. The old package llm is only used by scripts/check_setup.py."""
    package = Path(service.__file__).parent
    files = [p for p in package.rglob("*.py") if "llm" not in p.relative_to(package).parts]
    assert len(files) > 10
    assert [p.name for p in files if re.search(r"^\s*(from|import)\s.*\b(llm|genai|openai|anthropic|ollama|mistralai|groq)\b", p.read_text(), re.M)] == []
