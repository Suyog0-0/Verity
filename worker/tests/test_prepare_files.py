"""Unfamiliar files in the real container: other column names, and values written another way. Needs Docker and the image."""
from __future__ import annotations

import csv
import hashlib
import json
from dataclasses import replace
from datetime import date
from pathlib import Path

import pytest

from test_prepare_sandbox import IMAGE, LocalAnswers, image_exists, table
from verity_worker.prepare import engine
from verity_worker.prepare.sandbox import Sandbox

pytestmark = pytest.mark.skipif(not image_exists(), reason=f"needs Docker and {IMAGE}")


def plain(text: str, separator: str = ",") -> dict:
    """What the API stores about a delimited file when it accepts it."""
    rows = [r for r in csv.reader(text.splitlines(), delimiter=separator) if r]
    return {"formats": [{"kind": "delimited", "separator": separator, "records": len(rows) - 1, "columns": len(rows[0])}]}


class Desk:
    """A person at a desk: answers what is asked, approves the plan, then the result."""

    def __init__(self, folder: Path, texts: dict[str, str], layouts: dict[str, dict | None], answers: dict):
        self.out, self.answers, self.asked, self.box = folder / "out", answers, [], Sandbox(IMAGE)
        self.records = LocalAnswers(self.out)
        files = []
        for name, text in texts.items():
            path = folder / f"{name}.csv"
            path.write_bytes(text if isinstance(text, bytes) else text.encode())
            files.append({"dataset": name, "uploadId": path.name, "path": str(path), "accepted": True, "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
                          "sizeBytes": path.stat().st_size, "layout": layouts[name]})
        self.run = engine.Run("r", "local", "local", 1, 1, date.today().isoformat(), [*texts], files)

    def saved(self, name: str) -> dict:
        return json.loads((self.out / name).read_text())

    def go(self, run=None) -> str:
        return engine.prepare(run or self.run, self.records, self.records, self.box)

    def answer(self, q: dict) -> dict | None:
        """The answer written down for the test, or else the one that is marked as a suggestion. Without either, it stays open."""
        if q["key"] in self.answers:
            return self.answers[q["key"]]
        marked = [c["value"] for c in q["body"]["choices"] if c["suggested"]]
        assert q["body"]["subject"] not in ("format", "column") or len(marked) == 1, f"nothing is suggested for {q['key']}"
        if len(marked) != 1 or q["body"]["subject"] in ("spelling", "date"):
            return None
        return {"choice": marked[0]}

    def plan(self) -> dict:
        """Answer every round of questions until there is a plan."""
        while (status := self.go()) == "awaiting_answers":
            new = [{**q, "decision": self.answer(q)} for q in self.records.asked]
            self.asked += new
            measured = self.out / "profile.json"
            self.run = replace(self.run, questions=self.asked, profile=self.saved("profile.json") if measured.exists() else None)
        assert status == "awaiting_approval", (self.out / "report.json").read_text()
        return self.saved("plan.json")

    def result(self) -> dict:
        frozen = self.plan()
        approval = {"planHash": frozen["hash"], "planVersion": frozen["plan"]["version"], "inputs": frozen["plan"]["inputs"], "output": None}
        self.run = replace(self.run, plan=frozen["plan"], plan_hash=frozen["hash"], profile=self.saved("profile.json"), approval=approval)
        while (status := self.go()) == "awaiting_approval":
            frozen = self.saved("plan.json")  # a repair: more rows are set aside, and it is approved again
            approval = {**approval, "planHash": frozen["hash"], "planVersion": frozen["plan"]["version"]}
            self.run = replace(self.run, plan=frozen["plan"], plan_hash=frozen["hash"], approval=approval)
        assert status == "awaiting_output_review", (self.out / "report.json").read_text()
        output = self.saved("output.json")
        self.run = replace(self.run, approval={**approval, "output": output})
        assert self.go() == "ready_for_review", (self.out / "report.json").read_text()
        return self.saved("report.json")["report"]


def rows(count: int, make) -> str:
    return "".join(make(i) + "\n" for i in range(1, count + 1))


# Ten invented files. The first three need every operation there is.
CUSTOMERS_A = "Cust No,Age,Region / Sex,Joined,Notes\n" + rows(12, lambda i: f"C{i:05d},{30 + i},North / {'F' if i % 2 else 'male'},2020-01-{i:02d},call {i}") + "C00013,31,North,2020-01-13,\n"
POLICIES_A = "Policy,Client,Monthly premium,Start,End\n" + rows(12, lambda i: f'Policy P{i:06d},C{i:05d},"£1,2{i:02d}.50",2021-01-01,2022-01-01') + "P000013 or P000014,C00001,£10.00,2021-01-01,2022-01-01\n"
CLAIMS_A = "Claim Ref,Policy No,Year,Month,Day,Amount claimed,Status\n" + rows(12, lambda i: f'CL{i:06d},P{i:06d},2021,{i},5,"1.2{i:02d},50",paid')
ANSWERS_A = {
    "customers.region:column": {"choice": "c3[1/]"}, "customers.gender:column": {"choice": "c3[2/]"}, "customers.gender:=F": {"map": {"F": "female"}},
    "policies.type:column": {"choice": "=motor"}, "claims.claim_date:column": {"choice": "c3+c4+c5"}}
CUSTOMERS_B = "customer_id,age,gender,region,join_date,notes\n" + rows(6, lambda i: f"C{i:05d},{30 + i},female,East,2020-01-{i:02d},x")
POLICIES_B = "policyId,customerId,Type,Premium,startDate,endDate\n" + rows(6, lambda i: f"P{i:06d},C{i:05d},home,300.00,2021-01-01,2022-01-01")
CLAIMS_B = "CLAIM_ID,POLICY_ID,CLAIM_DATE,AMOUNT,STATUS\n" + rows(6, lambda i: f"CL{i:06d},P{i:06d},2021-02-0{i},{i}0,paid")
CUSTOMERS_C = "Customer No,Client Ref,Years old,Sex,Area,Member since\n" + rows(6, lambda i: f"{f'C{i:05d},' if i % 2 else f',C{i:05d}'},{30 + i},male,West,2020-01-{i:02d}")
POLICIES_C = "Policy ref,Policy holder,Product,Premium per quarter,Inception,Expiry\n" + rows(6, lambda i: f"P{i:06d},C{i:05d},life,25.125,2021-01-01,2022-01-01")
CLAIMS_C = "Claim number,Policy number,Incident date,Claim value,Outcome\n" + rows(6, lambda i: f"CL{i:06d},P{i:06d},2021-02-0{i},{i}0.5,{'Paid' if i % 2 else 'rejected'}")
BATCHES = {
    "every operation": ({"customers": CUSTOMERS_A, "policies": POLICIES_A, "claims": CLAIMS_A}, ANSWERS_A),
    "other capitals": ({"customers": CUSTOMERS_B, "policies": POLICIES_B, "claims": CLAIMS_B}, {}),
    "synonyms": ({"customers": CUSTOMERS_C, "policies": POLICIES_C, "claims": CLAIMS_C}, {"claims.status:=Paid": {"map": {"Paid": "paid"}}}),
}


@pytest.fixture(scope="module", params=BATCHES)
def finished(request, tmp_path_factory) -> tuple[str, Desk, dict]:
    texts, answers = BATCHES[request.param]
    desk = Desk(tmp_path_factory.mktemp("files"), texts, {d: plain(t) for d, t in texts.items()}, answers)
    return request.param, desk, desk.result()


def test_files_with_other_columns_finish_with_questions_and_without_errors(finished):
    """Nine of the ten files finish. The tenth has no column that could hold the join date, so the API refuses it: see CsvCheckTests."""
    name, desk, report = finished
    clean = {d: table(desk.out / f"{d}.clean.csv") for d in ("customers", "policies", "claims")}
    assert report["checks"]["failed"] == 0 and report["model"] is None
    columns = [q for q in desk.asked if q["body"]["subject"] == "column"]
    assert all(q["required"] and q["decision"] for q in columns)  # every match was confirmed by the person, none was assumed
    if name == "every operation":
        assert clean["customers"][0] == {"customer_id": "C00001", "age": "31", "gender": "female", "region": "North", "join_date": "2020-01-01", "source_row": "1"}
        assert clean["policies"][0] == {"policy_id": "P000001", "customer_id": "C00001", "type": "motor", "premium": "14418", "start_date": "2021-01-01", "end_date": "2022-01-01", "source_row": "1"}
        assert clean["claims"][2] == {"claim_id": "CL000003", "policy_id": "P000003", "claim_date": "2021-03-05", "amount": "1203.50", "status": "paid", "source_row": "3"}
        aside = {(r["source_row"], r["reason"]) for r in table(desk.out / "policies.set_aside.csv")}
        assert aside == {("13", "bad_format")}  # two ids in one text: nobody picked one
        assert [r["source_row"] for r in table(desk.out / "customers.set_aside.csv")] == ["13"]  # nothing to split
    else:
        assert [len(rows) for rows in clean.values()] == [6, 6, 6]
        assert len(columns) == {"other capitals": 11, "synonyms": 16}[name]
    if name == "synonyms":
        assert [r["customer_id"] for r in clean["customers"]] == [f"C{i:05d}" for i in range(1, 7)] and clean["policies"][0]["premium"] == "100.5"


def test_every_value_leads_back_to_its_line(finished):
    name, desk, _ = finished
    for d in ("customers", "policies", "claims"):
        lines = (desk.out.parent / f"{d}.csv").read_text(encoding="utf-8").splitlines()
        for row in table(desk.out / f"{d}.source.csv"):
            assert row["source_line"] == str(int(row["source_row"]) + 1)
            for value, line in zip(row.values(), row["value_lines"].split(" ")):
                assert line == "0" or value in lines[int(line) - 1] or "-" in value
    used = json.loads((desk.out / "plan.json").read_text())["plan"]["formats"]
    assert used["customers"]["unused"] == {"every operation": ["Notes"], "other capitals": ["notes"], "synonyms": []}[name]


# ---------- The separate checker ----------
WRONG = {  # what the cleaning code would write if each operation were wrong
    "take_column": ("customers", "age", "99"), "split_column": ("customers", "region", "South"), "join_columns": ("claims", "claim_date", "2021-05-03"),
    "fill_constant": ("policies", "type", "home"), "convert_unit": ("policies", "premium", "1201.50"), "read_numbers": ("claims", "amount", "120350"), "take_id": ("policies", "policy_id", "P000099")}


@pytest.fixture(scope="module")
def cleaned(tmp_path_factory) -> tuple[Desk, dict]:
    texts, answers = BATCHES["every operation"]
    desk = Desk(tmp_path_factory.mktemp("wrong"), texts, {d: plain(t) for d, t in texts.items()}, answers)
    return desk, desk.plan()


@pytest.mark.parametrize("operation", WRONG)
def test_the_checker_catches_each_operation_going_wrong(cleaned, tmp_path, operation):
    desk, frozen = cleaned
    dataset, column, wrong = WRONG[operation]
    assert operation in {r["op"] for r in frozen["plan"]["rules"] if r["dataset"] == dataset and r.get("column") == column}

    class Slips(Sandbox):
        """The real container, but the first cleaned row gets one wrong value before the checker looks."""
        def run(self, script, read_only, writable, beat):
            outcome = super().run(script, read_only, writable, beat)
            if script.endswith("clean.py"):
                folder = next(iter(writable)) / dataset / "kept"
                part = next(folder.glob("part-*.csv"))
                kept = table(part)
                assert kept[2][column] != wrong
                kept[2][column] = wrong
                text = [",".join(kept[0]), *(",".join(r.values()) for r in kept)]
                folder.chmod(0o777)
                part.unlink()
                part.write_text("\n".join(text) + "\n")
            return outcome

    records = LocalAnswers(tmp_path / "out")
    run = replace(desk.run, plan=frozen["plan"], plan_hash=frozen["hash"], profile=desk.saved("profile.json"),
                  approval={"planHash": frozen["hash"], "planVersion": 1, "inputs": frozen["plan"]["inputs"], "output": None})
    status = engine.prepare(run, records, records, Slips(IMAGE))
    found = json.loads((tmp_path / "out" / "report.json").read_text())
    assert status in ("failed", "blocked") and not (tmp_path / "out" / "output.json").exists(), found
    assert "changes_explained" in json.dumps(found) or found["code"], found
