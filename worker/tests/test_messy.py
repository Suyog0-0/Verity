"""Messy values through the real container, and the rules every cleaning step has to follow. The suites run in Docker; the rest needs nothing."""
from __future__ import annotations

import ast
import csv
import hashlib
import json
import re
from pathlib import Path

import pytest

from messy.score import Person, score
from test_prepare_files import Desk, table
from test_prepare_sandbox import IMAGE, image_exists
from verity_worker.prepare import plan as plans, questions
from verity_worker.prepare.sandbox import JOBS, Sandbox

FOLDER = Path(__file__).parent / "messy"
SUITES = {name: json.loads((FOLDER / f"{name}.json").read_text(encoding="utf-8")) for name in ("development", "holdout")}
# Both were written before the steps they test. A changed suite is another suite, with another name and its own first result.
FROZEN = {"development": "2c6e7a862447e7cb65e3410affab9b65fe0e26dafa650a6e8aa02ec0c67c4de4", "holdout": "83a4a35148469c8572d07e405b06212891fd8b1165c6610c58317874161529db"}
# What the first run on the unseen suite missed. It stays missed: a rule made for it would turn the suite into a development suite.
MISSED = ["set aside: date with a month name: '1st May 2018'"]
REPO = Path(__file__).parents[2]
needs_docker = pytest.mark.skipif(not image_exists(), reason=f"needs Docker and {IMAGE}")


def test_the_suites_are_the_ones_that_were_frozen():
    assert {n: hashlib.sha256((FOLDER / f"{n}.json").read_bytes()).hexdigest() for n in SUITES} == FROZEN
    seen, unseen = ({(c["column"], c["raw"], f.get("first") or f["style"]) for f in SUITES[n]["files"] for c in f["cases"]} for n in ("development", "holdout"))
    assert not seen & unseen


@needs_docker
@pytest.mark.parametrize("suite, number", [(name, n) for name, s in SUITES.items() for n in range(len(s["files"]))])
def test_messy_values_end_right_and_none_is_loaded_wrong(suite, number, tmp_path):
    found, missed = score({"files": [SUITES[suite]["files"][number]]}, tmp_path / "s")
    assert missed == (MISSED if (suite, number) == ("holdout", 0) else []), found


@needs_docker
def test_a_form_that_no_step_reads_is_named_and_nothing_else_is(tmp_path):
    """The wish for a new step: which column, which form and how often. A person can read it, and nothing runs because of it."""
    values = ["1st May 2018", "2nd Jun 2019", "8 May 2018", "31/02/2020", "n/a", "2020-01-05"]
    (tmp_path / "s").mkdir()
    desk = Desk(tmp_path / "s", {"customers": "customer_id,age,gender,region,join_date\n" + "".join(f"C{i:05d},{'forty' if i == 1 else 30},female,North,{v}\n" for i, v in enumerate(values, 1))}, {"customers": None}, {})
    desk.plan()
    columns = desk.saved("profile.json")["datasets"]["customers"]["columns"]
    assert {c: p["unread"] for c, p in columns.items() if "unread" in p} == {"age": [{"shape": "aaaaa", "count": 1}], "join_date": [{"shape": "9aa Aaa 9999", "count": 2}]}


# ---------- The separate checker ----------
SLIPS = {  # a step, what the first case of its kind looks like, and what a mistake in the step would write
    "tidy_text": ("region", "North\u00a0", "South"), "parse_dates": ("join_date", "3/4/2020", "2020-03-04"), "read_whole": ("age", "45.0", "450"), "tidy_id": ("customer_id", "c90001", "C90007")}


class Slips(Sandbox):
    """The real container, but the cleaning code's files are changed before the checker looks."""
    def __init__(self, change):
        super().__init__(IMAGE)
        self.change = change

    def run(self, script, read_only, writable, beat):
        outcome = super().run(script, read_only, writable, beat)
        if script.endswith("clean.py"):
            for name in ("kept", "removed"):
                folder = next(iter(writable)) / "customers" / name
                part = next(folder.glob("part-*.csv"))
                rows = table(part)
                self.change(name, rows)
                folder.chmod(0o777)
                part.unlink()
                with part.open("w", newline="", encoding="utf-8") as f:
                    out = csv.DictWriter(f, rows[0].keys(), lineterminator="\n")
                    out.writeheader()
                    out.writerows(rows)
        return outcome


@needs_docker
@pytest.mark.parametrize("slip", [*SLIPS, "drop_same_after_cleaning"])
def test_the_checker_catches_each_new_step_going_wrong(slip, tmp_path):
    person = Person(tmp_path / "s", SUITES["development"]["files"][0])

    def change(name, rows):
        if slip in SLIPS and name == "kept":
            column, raw, wrong = SLIPS[slip]
            number = next(str(i) for i, (_, c) in enumerate(person.about, 1) if isinstance(c, dict) and c["raw"] == raw)
            row = next(r for r in rows if r["source_row"] == number)
            assert row[column] != wrong
            row[column] = wrong
        elif slip not in SLIPS and name == "removed":  # a row that isn't the same as the one it names
            next(r for r in rows if r["reason"] == "same_after_cleaning")["proposed"] = "same as row 90"

    person.box = Slips(change)
    with pytest.raises(AssertionError, match="duplicates_are_real" if slip not in SLIPS else "changes_explained"):
        person.result()


# ---------- What a new step must have before a plan can hold it ----------
def test_every_step_in_the_registry_is_complete():
    """Code in the sandbox with exactly the registered parameters, a second calculation in the audit, and words for the person who approves it."""
    jobs = {n.name: n for c in ast.parse((JOBS / "cleaning.py").read_text(encoding="utf-8")).body if isinstance(c, ast.ClassDef) for n in c.body if isinstance(n, ast.FunctionDef)}
    audit = (JOBS / "audit_job.py").read_text(encoding="utf-8")
    shown = (REPO / "backend/Verity.Api/Application/Explanations.cs").read_text(encoding="utf-8")
    fields = {"version", "stage", "does", "on", "needs", "empty", "rows", "loses", "risk", "audit"}
    for name, o in plans.OPERATIONS.items():
        assert o.keys() == fields and o["version"] >= 1 and o["stage"] in plans.REGISTRY["stages"] and o["risk"] in ("low", "medium", "high"), name
        assert name in jobs and "rule" in [a.arg for a in jobs[name].args.args], name
        assert o["audit"] in ("placed", "exact", "explained", "removed"), name
        if o["audit"] != "removed":
            assert f'"{name}"' in audit, name
        if o["audit"] in ("exact", "explained"):
            assert f'["{name}"]' in shown, name
    assert not {n for n in jobs if not n.startswith("_")} - {"load", "finish"} - {*plans.OPERATIONS}  # and no code without an entry


def test_a_plan_with_an_unknown_step_a_wrong_column_or_a_wrong_order_is_refused():
    profile = {"datasets": {"customers": {"rows": 9, "duplicate_rows": 0, "conflicting_ids": 1, "relationships": {},
                                          "columns": {c: {"problems": {}, **({"untidy": 2} if c == "region" else {})} for c in plans.CHECKS["datasets"]["customers"]["columns"]}}}}
    plan = plans.build(profile, [], [])["plan"]
    assert [r["op"] for r in plan["rules"]] == ["drop_duplicates", "tidy_text", "drop_same_after_cleaning", "set_aside_conflicting_ids"]
    tidy = plan["rules"][1]
    for rules in ([{**tidy, "op": "run_python"}], [{**tidy, "op": "read_whole"}], [{**tidy, "op": "tidy_id"}], [{**tidy, "values": ["x"]}], plan["rules"][::-1]):
        with pytest.raises(ValueError):
            plans.check({**plan, "rules": rules})


def test_a_slip_of_the_finger_is_offered_and_other_words_are_not():
    near = lambda v, column: [a for a in plans.CHECKS["datasets"]["customers"]["columns"][column]["values"] if questions.near(v, a)]
    assert [near(v, "region") for v in ("Nroth", "Estt", "Wales", "Norfolk", "N", "Nest")] == [["North"], [], [], [], [], ["West"]]
    assert near("mlae", "gender") == ["male"] and near("femael", "gender") == ["female"]


def test_two_currencies_are_never_one_number():
    written = {"point_only": 3, "comma_only": 0, "either": 0, "same": 1}
    ask = lambda *signs: questions.numbers("policies", "premium", {**written, "signs": [*signs]})
    assert ask("$", "£") == ask("USD", "EUR") == ask("$", "CAD") == [] and len(ask("$", "USD")) == len(ask("GBP", "£")) == len(ask()) == 1


def test_a_person_is_told_what_a_step_loses():
    rule = plans.set_aside(1, "customers", "join_date", "missing", 1).model_dump(exclude_none=True) | {"check": None}
    dates = lambda *formats: plans.loses(plans.Rule(**{**rule, "op": "parse_dates", "formats": [*formats]}))
    assert dates("YYYY-MM-DD hh:mm", "YYYYMMDD") and dates("YYYYMMDD") is None
    assert re.search("currency", plans.OPERATIONS["read_numbers"]["loses"])
