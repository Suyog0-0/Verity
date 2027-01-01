"""Whole preparations of files that aren't CSV, in the real container: labels, JSON and other separators, with both approvals."""
import json
from dataclasses import replace
from pathlib import Path

import pytest

from test_prepare_files import IMAGE, Desk, LocalAnswers, Sandbox, engine, pytestmark, rows, table  # noqa: F401  pytestmark skips these too without Docker

TEXTS = Path(__file__).parent / "text"
pick = lambda names, start=1: {f"{key}:column": {"choice": f"c{i}"} for i, key in enumerate(names.split(), start)}
LABELS = rows(6, lambda i: f"Client: C{i:05d}\nYears: {30 + i}\n\nSex: female\nArea:{' North' if i < 6 else ''}\nJoined: 2020-01-{i:02d}\n")
JSON = json.dumps({"policies": [{"ref": {"no": f"P{i:06d}"}, "holder": f"C{i:05d}" if i < 6 else None, "kind": "home", "cost": 1200.5, "from": "2021-01-01", "to": "2022-01-01", **({"note": "x"} if i == 2 else {})}
                                for i in range(1, 7)]}, indent=1)
TEXT = "Nr;Policy;Day;Paid out;State\n" + rows(5, lambda i: f"CL{i:06d};P{i:06d};2021-02-0{i};1.23{i},50;paid")
UNLIKE = {"customers": (LABELS, {"formats": [{"kind": "labels", "starts": "blank", "records": 12, "columns": 5}, {"kind": "labels", "starts": "label", "records": 6, "columns": 5}]}),
          "policies": (JSON, {"formats": [{"kind": "json", "records": 6, "columns": 7}]}),
          "claims": (TEXT, {"formats": [{"kind": "delimited", "separator": ";", "records": 5, "columns": 5}]})}
ANSWERS = {"customers:format": {"choice": "1"}, **pick("customers.customer_id customers.age customers.gender customers.region customers.join_date"),
           **pick("policies.policy_id policies.customer_id policies.type policies.premium policies.start_date policies.end_date"),
           **pick("claims.claim_id claims.policy_id claims.claim_date claims.amount claims.status")}
SAME = {"customers": ("\n".join(json.dumps({"customer_id": f"C{i:05d}", "age": 30 + i, "gender": "male", "region": "West", "join_date": "2020-01-01"}) for i in (1, 2)), {"formats": [{"kind": "json", "records": 2, "columns": 5}]}),
        "policies": ("policy_id\tcustomer_id\ttype\tpremium\tstart_date\tend_date\n" + rows(2, lambda i: f"P{i:06d}\tC{i:05d}\tlife\t10.00\t2021-01-01\t2022-01-01"), {"formats": [{"kind": "delimited", "separator": "\t", "records": 2, "columns": 6}]}),
        "claims": ("claim_id|policy_id|claim_date|amount|status\n" + rows(2, lambda i: f"CL{i:06d}|P{i:06d}|2021-02-0{i}|5|paid"), {"formats": [{"kind": "delimited", "separator": "|", "records": 2, "columns": 5}]})}


def desk(folder, files, answers) -> Desk:
    return Desk(folder, {d: text for d, (text, _) in files.items()}, {d: layout for d, (_, layout) in files.items()}, answers)


def test_labels_json_and_semicolons_go_the_whole_way(tmp_path):
    d = desk(tmp_path, UNLIKE, ANSWERS)
    report = d.result()
    assert report["checks"]["failed"] == 0 and report["model"] is None
    assert [q["key"] for q in d.asked][0] == "customers:format" and d.asked[1]["body"]["subject"] == "column"  # first the layout, alone
    customers, policies, claims = (table(d.out / f"{n}.clean.csv") for n in ("customers", "policies", "claims"))
    assert customers[0] == {"customer_id": "C00001", "age": "31", "gender": "female", "region": "North", "join_date": "2020-01-01", "source_row": "1"} and len(customers) == 5
    assert policies[0]["premium"] == "1200.5" and claims[0]["amount"] == "1231.50"
    for n, column in (("customers", "region"), ("policies", "customer_id")):  # a label without a value, and a null: missing stays missing, and nobody guesses
        [aside] = table(d.out / f"{n}.set_aside.csv")
        assert (aside["source_row"], aside[column], aside["reason"]) == ("6", "", "missing")
    formats = json.loads((d.out / "plan.json").read_text())["plan"]["formats"]
    assert (formats["customers"]["starts"], formats["policies"]["unused"]) == ("label", ["note"])
    for n, (text, _) in UNLIKE.items():  # each value leads back to its line, and stands there word for word
        lines = text.splitlines()
        for row in table(d.out / f"{n}.source.csv"):
            for value, line in zip(row.values(), row["value_lines"].split(" ")):
                assert (value == "") == (line == "0") and value in lines[int(line) - 1]


def test_damaged_text_files_go_the_whole_way_and_nothing_is_lost(tmp_path):
    """Lined-up columns in UTF-16, a value too many, one missing, a row over two lines, another separator, a stray quotation mark, and a line nobody can read."""
    layouts = json.loads((TEXTS / "layouts.json").read_text(encoding="utf-8"))["whole"]
    files = {c["dataset"]: (c["text"], layouts[c["name"]]) for c in json.loads((TEXTS / "whole.json").read_text(encoding="utf-8"))}
    files["policies"] = (files["policies"][0].encode("utf-16"), files["policies"][1])
    d = desk(tmp_path, files, {"policies.customer_id:column": {"choice": "c2"}})
    report = d.result()
    assert report["checks"]["failed"] == 0
    clean, aside, source = ({n: table(d.out / f"{n}.{kind}.csv") for n in files} for kind in ("clean", "set_aside", "source"))
    assert {n: (len(clean[n]), sorted(r["reason"] for r in aside[n])) for n in files} == {
        "customers": (25, ["missing", "unread", "unread", "unread"]), "policies": (11, ["missing"]), "claims": (11, ["parent_set_aside"])}
    unread = [r for r in aside["customers"] if r["reason"] == "unread"]
    assert [(r["proposed"], r["customer_id"]) for r in unread] == [("nobody knows who this was", ""), ("C00026;45;male;", ""), ("West;2020-01-15", "")]  # the whole text is kept beside it. The last two may be one record, or halves of two
    noted = {n: {r["raw"]: r["note"] for r in source[n] if r.get("note")} for n in files}
    assert noted == {"customers": {"C00021;43;male;West;2020-01-13;moved in May": "extra", "C00023;44;female;2020-01-14": "missing", "nobody knows who this was": "unclear", "C00026;45;male;": "unclear", "West;2020-01-15": "unclear"},
                     "policies": {}, "claims": {"CL000008,P000008,2021-02-08,18.25,paid": "separator", 'CL000012|P000012|2021-02-12|22.25|"paid': "quotation"}}
    assert {"C00021": "43"}.items() <= {r["customer_id"]: r["age"] for r in clean["customers"]}.items()
    facts = json.loads((d.out / "plan.json").read_text())["facts"]
    assert facts["rows"]["customers"] == 29 and facts["reading"]["customers"]["notes"] == {"extra": 1, "missing": 1, "unclear": 3}


def test_a_person_sees_what_each_way_of_reading_gives(tmp_path):
    d = desk(tmp_path, UNLIKE, {})
    assert d.go() == "awaiting_answers"
    [question] = d.records.asked
    first, second = (c["preview"] for c in question["body"]["choices"])
    assert len(first["rows"]) == len(second["rows"]) == 3 and first["rows"][0] != second["rows"][0]


def test_other_formats_with_exact_names_need_no_question(tmp_path):
    d = desk(tmp_path, SAME, {})
    assert d.result()["checks"]["failed"] == 0 and d.asked == []
    assert [len(table(d.out / f"{n}.clean.csv")) for n in SAME] == [2, 2, 2]


@pytest.mark.parametrize("dataset, before, after", [("customers", "C00001,31", "C00001,32"), ("policies", ",life,", ",home,")])
def test_a_value_that_does_not_stand_in_the_file_stops_the_run(tmp_path, dataset, before, after):
    """The reader itself goes wrong here, so the cleaning is consistent and only the uploaded file can show it."""
    d = desk(tmp_path, SAME, {})
    frozen = d.plan()

    class Misread(Sandbox):
        def run(self, script, read_only, writable, beat):
            outcome = super().run(script, read_only, writable, beat)
            if script.endswith("read_job.py"):
                path = next(iter(writable)) / f"{dataset}.csv"
                text = path.read_text()
                assert before in text
                path.unlink()
                path.write_text(text.replace(before, after, 1))
            return outcome

    records = LocalAnswers(tmp_path / "again")
    run = replace(d.run, plan=frozen["plan"], plan_hash=frozen["hash"], profile=d.saved("profile.json"),
                  approval={"planHash": frozen["hash"], "planVersion": 1, "inputs": frozen["plan"]["inputs"], "output": None})
    assert engine.prepare(run, records, records, Misread(IMAGE)) == "failed"
    assert f"{dataset}.found_in_original" in (tmp_path / "again" / "report.json").read_text()


def test_a_file_that_reads_differently_than_at_upload_stops_the_run(tmp_path):
    text, layout = SAME["claims"]
    d = desk(tmp_path, {**SAME, "claims": (text, {"formats": [{**layout["formats"][0], "records": 3}]})}, {})
    assert d.go() == "failed" and "reading_differs" in (d.out / "report.json").read_text()
