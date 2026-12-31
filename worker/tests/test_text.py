"""Messy text files, against right answers that were fixed before the reader was written (text/build.py). TextCheckTests in the API finds the layouts used here.

The one thing that must never happen is a wrong row that looks right. Setting a readable row aside is allowed, and counted.
Run it as a program to see every case: python tests/test_text.py development
"""
import hashlib
import json
import sys
from collections import Counter
from pathlib import Path

import pytest

from verity_worker.prepare.jobs import read_job

HERE = Path(__file__).parent / "text"
FROZEN = {"development": "698f1ad5e32f8fe5fe29bceeb7ce3b60624c09f1eb621a90cdb84e8e3af373df", "holdout": "e642caab6fdc06a66b81f5225e5a817222c2358a493806f46384a9d52702b660",
          "second": "19009891a29ed148285666c28c63de746c40dcb573028a8fb6065c43d0d0c2a5",
          "third": "7c80b82ac824370ecde34a911f38b05870949fb5684029f1b13efd0150333238"}


def judged(case: dict, how: dict) -> Counter:
    """right, aside (readable, but set aside), refused (rightly set aside), wrong (other values than the right ones), taken (accepted, though nobody can say what it means), lost."""
    text = case["text"].removeprefix("\ufeff")
    names, rows, _, _ = read_job.reading(text, how)
    out = Counter(columns=names == case["columns"])
    at = rest = 0  # rest: lines of a record over several lines that is set aside line by line
    for start, record, note, span in rows:
        if rest and note == "unclear":
            rest -= 1
            continue
        rest = 0
        got = [record.get(n, ("",))[0] for n in names]
        if note:
            assert span[0] == start and text[slice(*span)].strip(), "the whole row is kept"
        if at >= len(case["rows"]):
            out["wrong"] += 1
            continue
        if note == "unclear":  # one or more records, or a part of one: the lines are what counts
            left = len(text[slice(*span)].split("\n"))
            while left > 0 and at < len(case["rows"]):
                want = case["rows"][at]
                values = want.get("values") if isinstance(want, dict) else want
                out["refused" if values is None else "aside"] += 1
                left -= 1 + "".join(values or []).count("\n")
                at += 1
            rest = -left
            continue
        want = case["rows"][at]
        values = want.get("values") if isinstance(want, dict) else want
        at += 1
        if values is None:
            out["taken"] += 1
        else:
            out["right" if [v.replace("\r\n", "\n") for v in got] == values and (note == "extra") == isinstance(want, dict) else "wrong"] += 1
    out["lost"] = len(case["rows"]) - at
    return out


def score(name: str) -> dict[str, Counter | str]:
    cases, layouts = json.loads((HERE / f"{name}.json").read_text(encoding="utf-8")), json.loads((HERE / "layouts.json").read_text(encoding="utf-8"))[name]
    out = {}
    for c in cases:
        found = layouts[c["name"]]
        ways = [judged(c, f) for f in found.get("formats", [])]
        out[c["name"]] = "refused" if not ways else ways[0] if len(ways) == 1 else "a person chooses, " + ("one is right" if any(w["columns"] and not w["wrong"] and not w["lost"] for w in ways) else "none is right")
    return out


@pytest.mark.parametrize("name", FROZEN)
def test_the_sets_are_the_ones_from_before_the_reader(name):
    assert hashlib.sha256((HERE / f"{name}.json").read_bytes()).hexdigest() == FROZEN[name]


if __name__ == "__main__":
    total = Counter()
    for case, result in score(sys.argv[1]).items():
        print(f"{case:48}", dict(result) if isinstance(result, Counter) else result)
        total.update(result if isinstance(result, Counter) else {"not one reading": 1})
    print("ALL", dict(total))
