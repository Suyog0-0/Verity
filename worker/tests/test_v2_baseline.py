"""What V2 does without AI, measured on invented data, so that V3 has something to beat. Explained in docs/v3/evaluation-baseline.md.

A number may only change here together with that page, and never to make V3 look better.
"""
import hashlib
import sys
from pathlib import Path

import pytest

from test_prepare_files import BATCHES, Desk, plain, pytestmark  # noqa: F401  pytestmark skips these too without Docker

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "data_gen"))
from generate import REGION_VARIANTS, generate  # noqa: E402
from score import score  # noqa: E402

SEED = hashlib.sha256(b"verity-v3-baseline").hexdigest()  # public on purpose, and never the seed of the real data
FILES = {"customers": "6352a078a4fa914ce9abf54441e1feb918e3c853318a99e18d6cb26fe7eeb464",
         "policies": "2518e13b84e7e45a0286a4875d661b5bb132bcf9ffc095ba65accdeeff02da0b",
         "claims": "72fbd2d026343a36aae7311438efaacf0de1fa348cb6d27ff77593e728c05736"}
MEANS = {v: region for region, variants in REGION_VARIANTS.items() for v in variants}


def marked(q: dict) -> list[str]:
    return [c["value"] for c in q["body"]["choices"] if c["suggested"]]


class Expert(Desk):
    """Somebody who knows the data and gives every right answer."""

    def answer(self, q):
        b = q["body"]
        if b["subject"] == "spelling":
            return {"map": {f["value"]: MEANS[f["value"]] for f in b["found"]}}
        return {"formats": b["allowed"] if b["kind"] == "multiple" else ["DD/MM/YYYY"]}


class Nobody(Desk):
    def answer(self, q):
        return None


CANNOT = {"age_out_of_range": {"set aside": 25}, "missing_value": {"set aside": 100}, "duplicate_row": {"removed": 70, "missed": 0}, "orphan_id": {"set aside": 55}, "negative_amount": {"set aside": 45}}


@pytest.mark.parametrize("person, clean, other", [
    (Nobody, 16177, {"inconsistent_region": {"set aside, could be corrected": 150}, "mixed_date_format": {"set aside, could be corrected": 260},
                     "claim_before_policy_start": {"set aside": 39, "set aside with its parent": 1}, "rows without a planted error": {"set aside with its parent": 949}}),
    (Expert, 17306, {"inconsistent_region": {"corrected": 150}, "mixed_date_format": {"corrected": 256, "set aside with its parent": 4},
                     "claim_before_policy_start": {"set aside": 40}, "rows without a planted error": {"set aside with its parent": 226}}),
])
def test_what_v2_makes_of_planted_errors(tmp_path, person, clean, other):
    source, key = tmp_path / "in", tmp_path / "key"
    generate(SEED, 5000, source, key)
    texts = {d: (source / f"{d}.csv").read_bytes().decode() for d in FILES}
    assert {d: hashlib.sha256((source / f"{d}.csv").read_bytes()).hexdigest() for d in FILES} == FILES
    desk = person(tmp_path, texts, {d: plain(t) for d, t in texts.items()}, {})
    report = desk.result()
    got = {k: dict(v) for k, v in score(desk.out, key).items()}
    assert (report["totals"]["clean"], report["checks"]["failed"], len(desk.asked)) == (clean, 0, 13)
    assert got == CANNOT | other
    if person is Expert:  # what V2 suggests by itself is right wherever it suggests something
        said = {q["key"]: q["decision"].get("formats") or [*q["decision"]["map"]] for q in desk.asked if len(marked(q))}
        assert {q["key"] for q in desk.asked} - {*said} == {"customers.region:=Mid", "customers.region:=Centre"}
        assert all(sorted(marked(q)) == sorted(said[q["key"]]) for q in desk.asked if q["key"] in said)


@pytest.mark.parametrize("name, columns, right, others", [("every operation", 16, 12, 4), ("other capitals", 11, 11, 0), ("synonyms", 16, 16, 1)])
def test_how_much_v2_asks_about_unfamiliar_files(tmp_path, name, columns, right, others):
    texts, answers = BATCHES[name]
    desk = Desk(tmp_path, texts, {d: plain(t) for d, t in texts.items()}, answers)
    desk.plan()
    asked = [q for q in desk.asked if q["body"]["subject"] == "column"]
    good = [q for q in asked if marked(q) == [desk.answer(q)["choice"]]]
    assert (len(asked), len(good), len(desk.asked) - len(asked)) == (columns, right, others)
