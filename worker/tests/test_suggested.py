"""What AI suggested, in the plan a person approves: beside their own answer, checked again, and without any effect on what is cleaned."""
import copy
import hashlib
import json
from pathlib import Path

import pytest
from psycopg.types.json import Jsonb

from test_held_out import HELD_OUT, Knows, pytestmark as needs_docker
from test_load import POLICIES, claim as claim_load, decide, load_now, rows as loaded  # noqa: F401
from test_prepare_db import DB, admin, claim_batch, decide_output, decide_plan, person, row, seal, worker  # noqa: F401  (fixtures)
from test_prepare_engine import FakeSandbox, Folder, answer, asked, go, profile, verdict  # noqa: F401  (go is a fixture)
from verity_worker.prepare import __main__ as cli, engine, plan as plans, questions

HERE = Path(__file__).parent
PROPOSED = json.loads((HERE / "proposal.json").read_text())  # written by the API's own code: SuggestionTests.cs
ABOUT = {"id": "5" * 8, "provider": "fake", "model": "fake-1", "promptVersion": "cleaning-suggestions-2", "schemaVersion": 2}
needs_db = pytest.mark.skipif(not DB, reason="needs a database: run scripts/test_db.sh")


def item(key="customers.region:=N.", means="North", **changes) -> dict:
    return {"key": key, "answer": 1, "operation": "map_values", "decision": {"map": {key.split("=")[1]: means}}, "says": f"It becomes {means}.", "reason": "It looks like a short form.",
            "confidence": 0.8, "evidence": ["“N.” is in 6 of 100 rows"], **changes}


def made(*answers, notes=(), **about) -> dict:
    return {**ABOUT, **about, "answers": [*answers], "notes": [*notes]}


def given(**decisions) -> list[dict]:
    return answer(asked(), **{"N.": {"map": {"N.": "North"}}, "Mid": {"map": {"Mid": "Central"}}, **decisions})


# ---------- Both sides agree ----------
@pytest.mark.parametrize("name", PROPOSED)
def test_the_worker_accepts_exactly_what_the_api_writes(name):
    for proposed, r in zip(PROPOSED[name], json.loads((HERE / "held_out.json").read_text())[name]["rounds"], strict=True):
        said = [{**q, "decision": q["answer"]} for q in r["questions"]]
        out = questions.suggested([{**ABOUT, **proposed}], said, [])
        assert [(a["key"], a["alike"]) for s in out for a in s["answers"]] == [(a["key"], a["alike"]) for a in proposed["answers"]]
        assert {a["outcome"] for s in out for a in s["answers"]} <= {"used"}  # the test's reply was written from the truth


# ---------- In the plan ----------
def test_the_plan_shows_what_was_suggested_and_what_the_person_did_with_it(go):
    records = lambda *m: setattr(r := type(go(approve=False)[1])(), "made", [*m]) or r
    note = {"kind": "unclear", "dataset": "customers", "column": "gender", "says": "What is zone 7?", "reason": "Two readings fit.", "evidence": []}
    older = made(item(means="South"), id="old")
    start = lambda m, said=None: go(records=records(*m), questions=said or given(Mid={"map": {"Mid": None}}), run={"profile": profile()}, approve=False)[1].results["awaiting_approval"]
    without, step = start([]), start([made(item(), item("customers.region:=Mid", "Central"), notes=[note]), older])
    [shown] = step["plan"]["suggested"]  # the older one had nothing new to say
    assert [(a["outcome"], a["answer"], len(a["rules"])) for a in shown["answers"]] == [("used", 1, 1), ("changed", 1, 0)] and shown["notes"] == [note]
    assert next(r for r in step["plan"]["rules"] if r["id"] == shown["answers"][0]["rules"][0])["values"] == ["N."]
    assert step["modelSkipped"] == engine.SUGGESTED and without["modelSkipped"] == engine.AI_OFF and "suggested" not in without["plan"]
    # The fingerprint covers it. What would run is the same with and without, apart from the line that names the plan.
    assert step["hash"] != without["hash"] and step["plan"]["rules"] == without["plan"]["rules"]
    assert plans.render(step["plan"]).splitlines()[1:] == plans.render(without["plan"]).splitlines()[1:]
    assert plans.repair(step["plan"], [{"check": "customers.gender.missing", "unexpected": 1}])["plan"]["suggested"] == [shown]


def test_a_whole_run_keeps_the_suggestions_to_the_report(go):
    first = go(approve=False)[1]
    first.made = [made(item())]
    status, records, _ = go(records=first, questions=given(), run={"profile": profile()})
    assert status == "ready_for_review" and records.end["report"]["modelSkipped"] == engine.SUGGESTED


def test_the_plan_still_says_that_a_suggestion_was_a_guess(go):
    first = go(approve=False)[1]
    first.made = [made(item(alike=["Value 2"]), item("customers.region:=Mid", "Central"))]
    plan = go(records=first, questions=given(), run={"profile": profile()}, approve=False)[1].results["awaiting_approval"]["plan"]
    assert [a["alike"] for a in plan["suggested"][0]["answers"]] == [["Value 2"], []]


@pytest.mark.parametrize("wrong", [
    {"operation": "run_python"}, {"operation": "drop_duplicates"}, {"operation": "parse_dates"}, {"operation": "fill_constant"},  # unknown, the system's own, another question's, only for a person
    {"decision": {"map": {"N.": "Atlantis"}}}, {"decision": {"map": {"N.": "North", "Smith": "North"}}}, {"decision": {"map": {}}}, {"decision": {"map": {"N.": None}}}, {"decision": {"choice": "c1"}}, {"decision": {}},
    {"key": "customers.region:=S."}, {"key": "claims.status:=N."}, {"confidence": 2}, {"evidence": []}, {"reason": ""}, {"reason": "x" * 241}, {"sql": "drop table"}, {"decision": None}, {"decision": {"map": {"N.": ["North"]}}},
])
def test_one_suggestion_that_does_not_fit_leaves_all_of_them_out_and_changes_no_rule(go, wrong, caplog):
    first = go(approve=False)[1]
    first.made = [made(item("customers.region:=Mid", "Central"), {**item(), **wrong})]
    status, records, _ = go(records=first, questions=given(), run={"profile": profile()}, approve=False)
    plan = records.results["awaiting_approval"]["plan"]
    assert status == "awaiting_approval" and "suggested" not in plan and sum(r["origin"] == "person" for r in plan["rules"]) == 2
    assert "leaves them out" in caplog.text and "Atlantis" not in caplog.text


@pytest.mark.parametrize("subject, kind, offered, decision, operation", [
    ("column", "single", ["c1", "c2*12", "c3[/2]", "c4+c5", "c4|c5", "=North"], {"choice": "c1"}, "take_column"),
    ("column", "single", ["c2*12"], {"choice": "c2*12"}, "convert_unit"), ("column", "single", ["c3[|2]"], {"choice": "c3[|2]"}, "split_column"),
    ("column", "single", ["c4|c5"], {"choice": "c4|c5"}, "join_columns"), ("column", "single", ["c4+c5"], {"choice": "c4+c5"}, "join_columns"),
    ("column", "single", ["=North"], {"choice": "=North"}, None), ("column", "single", ["c1"], {"choice": "c9"}, None), ("format", "single", ["0"], {"choice": "0"}, None),
    ("id", "single", ["take", "set_aside"], {"choice": "take"}, "take_id"), ("id", "single", ["take", "set_aside"], {"choice": "set_aside"}, None),
    ("date", "single", ["DD/MM/YYYY", "MM/DD/YYYY"], {"formats": ["DD/MM/YYYY", "MM/DD/YYYY"]}, None), ("date", "multiple", ["DD Mon YYYY"], {"formats": ["DD Mon YYYY"]}, "parse_dates"),
    ("date", "single", ["DD/MM/YYYY"], {"formats": []}, None), ("number", "single", ["1,234.50"], {"choice": "1,234.50"}, "read_numbers"),
])
def test_each_answer_has_one_operation_and_some_are_only_for_a_person(subject, kind, offered, decision, operation):
    assert questions.operation({"subject": subject, "kind": kind, "allowed": offered, "choices": [{"value": v} for v in offered], "found": []}, decision) == operation


# ---------- What a plan may hold ----------
def change(plan: dict, op: str, /, **fields) -> dict:
    out = copy.deepcopy(plan)
    next(r for r in out["rules"] if r["op"] == op).update(fields)
    return out


@pytest.fixture
def frozen(go):
    return go(questions=given(), run={"profile": profile()}, approve=False)[1].results["awaiting_approval"]["plan"]


@pytest.mark.parametrize("op, fields", [
    ("map_values", {"op": "exec"}), ("map_values", {"code": "import os"}), ("map_values", {"factor": 12}), ("map_values", {"becomes": None}), ("map_values", {"becomes": "Atlantis"}),
    ("map_values", {"column": "surname"}), ("map_values", {"column": None}), ("map_values", {"dataset": "claims", "column": "status", "becomes": "paid"}), ("drop_duplicates", {"column": "age"}),
    ("drop_duplicates", {"id": "Q01"}), ("set_aside", {"check": None}), ("set_aside", {"sources": ["c1"]}),
])
def test_a_plan_with_anything_else_is_refused(frozen, op, fields):
    plans.check(frozen)
    with pytest.raises(ValueError):
        plans.check(change(frozen, op, **fields))


def test_a_plan_in_another_order_is_refused(frozen):
    with pytest.raises(ValueError, match="order"):
        plans.check({**frozen, "rules": frozen["rules"][::-1]})


def test_an_approved_plan_that_is_not_allowed_never_runs(go):
    """Even with a fingerprint that fits and an approval for it."""
    _, records, _ = go(questions=given(), run={"profile": profile()}, approve=False)
    bad = change(records.results["awaiting_approval"]["plan"], "map_values", factor=12)
    yes = {"id": "yes", "planVersion": bad["version"], "planHash": plans.digest(bad), "inputs": bad["inputs"]}
    status, records, sandbox = go(run={"profile": profile(), "plan": bad, "plan_hash": plans.digest(bad), "approval": yes}, approve=False)
    assert (status, records.end["code"], sandbox.ran) == ("failed", "plan_not_allowed", [])


# ---------- With the database ----------
def suggest(admin, owner, run, *answers, notes=(), of=None, provider="fake"):
    """What a person and the API do: allow it, begin, ask, and end with a checked reply. The questions are all that are open now."""
    ids = dict(admin.execute("select key, id::text from app.questions where run_id = %s and retired_at is null", (run["run_id"],)).fetchall())
    mine, batch = admin.execute("select gen_random_uuid()").fetchone()[0], row(admin, run, "batch_id")[0]
    assert person(owner, "start_suggestion", mine, run["run_id"], "cleaning-suggestions-2", 2, hashlib.sha256(str(mine).encode()).hexdigest()) == "ok"
    admin.execute("insert into app.ai_notices (id, purpose, provider, model, body) values (%s, 'cleaning_plan', %s, %s, 'A text for tests.') on conflict do nothing", (f"worker-{provider}", provider, f"{provider}-1"))
    assert person(owner, "give_ai_permission", f"worker-{provider}") is True
    call = admin.execute("select gen_random_uuid()").fetchone()[0]
    assert person(owner, "start_ai_call", call, "cleaning_plan", batch, mine, provider, f"{provider}-1", "cleaning-suggestions-2") == "ok"
    proposal = {"questions": [ids[k] for k in of or ids], "notes": [*notes], "answers": [{"question": ids[a["key"]], **{k: v for k, v in a.items() if k not in ("key", "answer")}} for a in answers]}
    assert person(owner, "finish_suggestion", mine, None, Jsonb({"version": 1}), Jsonb(proposal)) is True
    return mine


@needs_db
def test_a_batch_goes_from_a_suggestion_through_all_three_decisions_into_analytics(admin, worker, tmp_path):
    source = tmp_path / "customers.csv"  # 90 clean rows, as FakeSandbox's report says: the loader refuses any other number
    clean = ("customer_id,age,gender,region,join_date,source_row\n" + "".join(f"C{i:05d},34,female,North,2020-01-15,{i}\n" for i in range(1, 91))).encode()
    source.write_bytes(b"customer_id\nC00001\n")
    owner, batch = seal(admin, hashlib.sha256(source.read_bytes()).hexdigest(), path=str(source), size=source.stat().st_size)
    folders, sandbox = [], FakeSandbox(verdict(), clean=clean)
    files = lambda prefix: folders.append(Folder(tmp_path, prefix)) or folders[-1]
    step = lambda: cli.drain(worker, files, sandbox)
    assert step() == 1
    run = {"batch_id": batch, "run_id": admin.execute("select id from app.runs where batch_id = %s", (batch,)).fetchone()[0]}
    mine = suggest(admin, owner, run, item(), item("customers.region:=Mid", "Central"))

    def say(key, decision):
        q = admin.execute("select id from app.questions where run_id = %s and key = %s", (run["run_id"], key)).fetchone()[0]
        assert person(owner, "answer_question", batch, q, Jsonb(decision), None) == "ok"

    for key, body in admin.execute("select key, body from app.questions where run_id = %s", (run["run_id"],)).fetchall():
        say(key, {"map": dict.fromkeys((f["value"] for f in body["found"]), "North")} if body["subject"] == "spelling" else {"formats": body["allowed"][:1]})
    plan = lambda: row(admin, run, "plan")[0]
    outcomes = lambda: {a["key"].split("=")[1]: (a["outcome"], a["answer"], len(a["rules"])) for a in plan()["suggested"][0]["answers"]}
    assert person(owner, "submit_answers", batch, run["run_id"]) == "ok" and step() == 1 and row(admin, run) == ("awaiting_approval",)
    assert outcomes() == {"N.": ("used", 1, 1), "Mid": ("changed", 1, 0)} and (plan()["suggested"][0]["id"], plan()["suggested"][0]["provider"]) == (str(mine), "fake")
    assert decide_plan(admin, run) == "ok"  # decision 1, and then a change of mind: it takes the approval away, and the next plan says so
    first = row(admin, run, "plan_hash")
    say("customers.region:=Mid", {"map": {"Mid": "Central"}})
    assert admin.execute("select invalidated_by from app.approvals where run_id = %s", (run["run_id"],)).fetchone() == ("answer_changed",)
    assert step() == 0 and person(owner, "submit_answers", batch, run["run_id"]) == "ok" and step() == 1
    assert outcomes() == {"N.": ("used", 1, 1), "Mid": ("used", 2, 1)} and row(admin, run, "plan_hash") != first
    assert step() == 0 and "/code/clean.py" not in sandbox.ran  # the old approval is worth nothing for the new plan

    assert decide_plan(admin, run) == "ok" and step() == 1 and row(admin, run) == ("awaiting_output_review",) and "/code/validate_job.py" not in sandbox.ran
    assert decide_output(admin, run) == "ok" and step() == 1 and row(admin, run) == ("ready_for_review",)  # decision 2
    assert claim_load(worker, batch) is None and loaded(admin, owner)[0] == 0
    assert decide(owner, batch, run["run_id"]) == "ok" and load_now(worker, batch, folders[-1]) == "loaded" and loaded(admin, owner) == (90, 0, 0, 1)  # decision 3
    assert sandbox.ran.count("/code/clean.py") == 1


@needs_db
def test_the_worker_gets_only_suggestions_for_its_own_run_that_still_apply(admin, worker, tmp_path):
    body, runs = b"customer_id\nC00001\n", []
    sha, size = hashlib.sha256(body).hexdigest(), len(body)
    for name in ("one.csv", "two.csv"):
        (source := tmp_path / name).write_bytes(body)
        owner, batch = seal(admin, sha, path=str(source), size=size)
        cli.prepare_batch(worker, batch, lambda prefix: Folder(tmp_path, prefix), FakeSandbox())
        runs.append((owner, {"batch_id": batch, "run_id": admin.execute("select id from app.runs where batch_id = %s", (batch,)).fetchone()[0]}))
    (owner, run), (other, foreign) = runs
    suggest(admin, other, foreign, item())
    read = lambda token: worker.execute("select worker_api.run_suggestions(%s, %s) as r", (run["run_id"], token)).fetchone()["r"]
    assert read(None) == "lost_claim"
    for key, body in admin.execute("select id, body from app.questions where run_id = %s", (run["run_id"],)).fetchall():
        person(owner, "answer_question", run["batch_id"], key, Jsonb({"map": {f["value"]: None for f in body["found"]}} if body["subject"] == "spelling" else {"formats": []}), None)
    first, second = suggest(admin, owner, run, item()), suggest(admin, owner, run, item(means="South"), provider="fake-b")
    person(owner, "submit_answers", run["batch_id"], run["run_id"])
    token = claim_batch(worker, run["batch_id"])["claim_token"]
    assert [(s["id"], s["provider"], s["answers"][0]["key"], s["answers"][0]["answer"]) for s in read(token)] == [
        (str(second), "fake-b", "customers.region:=N.", 1), (str(first), "fake", "customers.region:=N.", 1)]
    # Another question in its place, or newer measurements: then none of it is about this file any more.
    admin.execute("update app.questions set retired_at = now() where run_id = %s and key = 'customers.region:=Mid'", (run["run_id"],))
    assert read(token) == []
    admin.execute("update app.questions set retired_at = null where run_id = %s", (run["run_id"],))
    assert len(read(token)) == 2
    admin.execute("insert into app.run_steps (owner_id, run_id, attempt, status, finished_at, detail) values (%s, %s, 9, 'profiling', now(), '{\"datasets\": {}}')", (owner, run["run_id"]))
    assert read(token) == []


# ---------- With Spark ----------
class Helped(Knows):
    """Somebody who asks for suggestions in every round. They are the ones the API wrote for this file."""

    def __init__(self, name, *args):
        super().__init__(*args)
        self.records.suggestions = lambda: [{**ABOUT, "id": str(i), **p} for i, p in enumerate(PROPOSED[name])]


@needs_docker
def test_an_unfamiliar_batch_is_cleaned_the_same_with_suggestions_as_without(tmp_path):
    texts, layouts, truth, _ = HELD_OUT["codes"]
    (tmp_path / "a").mkdir(), (tmp_path / "b").mkdir()
    helped, alone = Helped("codes", tmp_path / "a", texts, layouts, truth), Knows(tmp_path / "b", texts, layouts, truth)
    report, plain = helped.result(), alone.result()
    shown = [a for s in helped.run.plan["suggested"] for a in s["answers"]]
    assert len(shown) == 32 and {a["outcome"] for a in shown} == {"used"} and all(a["rules"] for a in shown)
    assert report["totals"] == plain["totals"] and report["totals"]["clean"] > 100 and report["checks"]["failed"] == 0
    files = lambda desk: {f["name"]: f["sha256"] for f in desk.run.approval["output"]["manifest"]["files"]}
    assert files(helped) == files(alone)
