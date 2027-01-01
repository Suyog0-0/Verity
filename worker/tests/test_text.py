"""Messy text files, against right answers that were fixed before the reader was written (text/build.py). TextCheckTests in the API finds the layouts used here.

The one thing that must never happen is a wrong row that looks right. Setting a readable row aside is allowed, and counted.
Run it as a program to see every case: python tests/test_text.py development
"""
import hashlib
import json
import random
import re
import sys
from collections import Counter
from pathlib import Path

import pytest

from verity_worker.prepare.jobs import read_job

HERE = Path(__file__).parent / "text"
FROZEN = {"development": "698f1ad5e32f8fe5fe29bceeb7ce3b60624c09f1eb621a90cdb84e8e3af373df", "holdout": "e642caab6fdc06a66b81f5225e5a817222c2358a493806f46384a9d52702b660",
          "second": "19009891a29ed148285666c28c63de746c40dcb573028a8fb6065c43d0d0c2a5",
          "third": "7c80b82ac824370ecde34a911f38b05870949fb5684029f1b13efd0150333238",
          "mixed": "e3152ac2a1a092a65ac8f08ebde3035d9eec63fee285258e41bdd820310ce533", "fresh": "6779f89899d7195c1f5d1165c0eff25725803bff438de840f23869e950af1b94",
          "odd": "50ef2f0d06c0041fd53db661807487a0903223f2d7d9bfa10acdf221b28003a5", "odd-fresh": "e4d9b1fad14ee5329761fa6b0c2dc21f785cc3163f389510af93fe760080bd03",
          "odd-last": "e6d82177ce86f48b9e846c292fc16028e31e7a69f76e8d2560095501f4fa76e2"}


def judged(case: dict, how: dict) -> Counter:
    """right, aside (readable, but set aside), refused (rightly set aside), wrong (other values than the right ones), taken (accepted, though nobody can say what it means), lost."""
    text = case["text"].removeprefix("\ufeff")
    names, rows, _, _ = read_job.reading(text, how)
    out = Counter(columns=names == case["columns"])
    at = rest = 0  # rest: lines of a record over several lines that is set aside line by line
    bare = lambda *pieces: re.sub(r"[\s,;|^~]", "", "".join(pieces))
    for i, (start, record, note, span) in enumerate(rows):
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
            want = case["rows"][at]
            if isinstance(want, list) and i + 1 < len(rows) and rows[i + 1][2] == "unclear" and bare(text[slice(*span)], text[slice(*rows[i + 1][3])]) == bare(*want):
                left, rest = 1, 1  # one record over two lines, and both are set aside
            while left > 0 and at < len(case["rows"]):
                want = case["rows"][at]
                values = want.get("values") if isinstance(want, dict) else want
                out["refused" if values is None else "aside"] += 1
                left -= 1 + "".join(values or []).count("\n")
                at += 1
            rest = max(rest, -left)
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
        found = layouts[c["name"]] or {"formats": [{"kind": "delimited", "separator": ","}]}  # nothing is kept for a plain CSV file
        ways = [judged(c, f) for f in found.get("formats", [])]
        out[c["name"]] = "refused" if not ways else ways[0] if len(ways) == 1 else "a person chooses, " + ("one is right" if any(w["columns"] and not w["wrong"] and not w["lost"] for w in ways) else "none is right")
    return out


@pytest.mark.parametrize("name", FROZEN)
def test_the_sets_are_the_ones_that_were_frozen(name):
    assert hashlib.sha256((HERE / f"{name}.json").read_bytes()).hexdigest() == FROZEN[name]


# Its key says that nobody can read it: only words, and no line with names. Verity asks a person whether the first line holds names, so there is a choice and no right answer.
KNOWN = {"only text, no names, a short row"}


@pytest.mark.parametrize("name", FROZEN)
def test_no_row_is_wrong_or_lost(name):
    results = score(name)
    assert not {c: dict(r) for c, r in results.items() if isinstance(r, Counter) and (r["wrong"] or r["lost"] or not r["columns"])}
    assert {c for c, r in results.items() if r == "a person chooses, none is right"} <= KNOWN
    total = sum((r for c, r in results.items() if isinstance(r, Counter)), Counter())
    assert total["right"] >= 0.95 * (total["right"] + total["aside"] + total["wrong"]), total
    assert not total["taken"]


def test_the_reader_finds_what_the_api_found():
    layouts = json.loads((HERE / "layouts.json").read_text(encoding="utf-8"))
    for name in FROZEN:
        for case in json.loads((HERE / f"{name}.json").read_text(encoding="utf-8")):
            for how in (layouts[name][case["name"]] or {}).get("formats", []):
                names, _, records, _ = read_job.reading(case["text"].removeprefix("\ufeff"), how)
                assert (records, len(names)) == (how["records"], how["columns"]), case["name"]


def test_what_a_person_sees_of_a_reading():
    good = [f"C{i:05d};{('Butwal', 'Pokhara', 'Lalitpur')[i % 3]};{20 + i}" for i in range(12)]
    text = "\n".join(["customer_id;city;age", *good[:9], "C00020;Butwal;44;moved", good[9], "C00021;61", good[10], "nothing here", good[11]])
    how = {"kind": "delimited", "separator": ";", "width": 3, "line": 1, "names": True, "uneven": 3}
    names, rows, records, full = read_job.reading(text, how)
    seen = read_job.shown(text, how, names, rows, records, full, lambda start: text.count("\n", 0, start) + 1)
    assert (seen["names"], seen["records"], seen["full"], seen["above"], seen["notes"]) == (["customer_id", "city", "age"], 15, 12, 0, {"extra": 1, "missing": 1, "unclear": 1})
    assert seen["odd"] == [{"line": 11, "note": "extra", "raw": "C00020;Butwal;44;moved", "values": ["C00020", "Butwal", "44"]},
                           {"line": 13, "note": "missing", "raw": "C00021;61", "values": ["C00021", "", "61"]}, {"line": 15, "note": "unclear", "raw": "nothing here", "values": ["", "", ""]}]


def test_two_torn_records_never_become_one():
    """Found in a file of 200,000 rows: a row that was cut off, before a row that had lost its first values. Together they looked like one record."""
    rows = [f"C{i:05d};{20 + i};{('male', 'female')[i % 2]};{('Butwal', 'Pokhara')[i % 2]}" for i in range(40)]
    how = {"kind": "delimited", "separator": ";", "width": 4, "line": 1, "names": True, "uneven": 2}
    notes = lambda *two: [r[2] for r in read_job.reading("\n".join(["Client;Age;Sex;Town", *rows, *two, "C00099;50;male;Butwal"]), how)[1][40:]]
    assert notes("C00050;44", "male;Butwal") == ["unclear", "unclear", None]
    assert notes("C00050;44;", "male;Butwal") == ["unclear", "unclear", None]  # a row cut off at its separator looks the same as one that goes on
    rows = [f"C{i:05d};roof damage after storm number {i};{('Butwal', 'Pokhara')[i % 2]}" for i in range(40)]
    how |= {"width": 3}
    assert notes("C00050;water in the kit", "ken wall;Butwal")[:2] == ["unclear", "unclear"]  # and so does a text in two pieces


@pytest.mark.parametrize("note_at", [None, 2, 3])
def test_no_row_holds_values_of_two_torn_neighbours(note_at):
    """1,000 pairs torn at random places. Before 1 January 2027, 27% of them became one record if a column held free text."""
    r, words = random.Random(5), "roof water damage after storm kitchen wall car window broken by stone while parked near school".split()

    def row(i, age, town):
        out = [f"C{i:05d}", str(age), r.choice(["male", "female"]), town, str(r.randint(1000, 90000))]
        return ";".join(out if note_at is None else [*out[:note_at], " ".join(r.sample(words, 5)), *out[note_at:]])
    full = [row(i, r.randint(18, 80), r.choice(["Butwal", "Pokhara"])) for i in range(30)]
    names = ["id", "age", "sex", "town", "premium"] if note_at is None else ["id", "age", "sex", "town", "premium", "note"]
    how = {"kind": "delimited", "separator": ";", "width": len(names), "line": 1, "names": True, "uneven": 2}
    for _ in range(1000):
        a, b = row(40, 33, "Butwal"), row(41, 44, "Pokhara")
        a, b = a[:r.randint(8, len(a) - 1)], b[r.randint(1, len(b) - 1):]
        rows = read_job.reading("\n".join([";".join(names), *full, a, b, row(50, 50, "Butwal")]), how)[1][30:-1]
        assert len(rows) == 2, (a, b)  # each line stays a row of its own


def test_the_rest_of_a_lined_up_value_is_no_row():
    """Both words look like values of their columns. On 1 January 2027 they were accepted as a row, and the row above them without its rest."""
    line = "{:<8}{:<8}{:<12}{:<10}".format
    rows = [line(f"C{i:05d}", ("woman", "please")[i % 2], ("turn over", "San Jose")[i % 2], f"2024-01-{i:02d}") for i in range(1, 25)]
    how = {"kind": "aligned", "starts": [0, 8, 16, 28], "ends": [6, 14, 25, 38], "width": 4, "line": 1, "names": True, "uneven": 0}
    notes = [r[2] for r in read_job.reading("\n".join([line("Person", "Gender", "Town", "Since"), *rows, line("", "please", "turn over", ""), rows[0]]), how)[1]]
    assert notes == [None] * 23 + ["unclear", "unclear", None]


def test_a_value_that_could_be_two_is_never_chosen():
    text = "customer_id;age;city\n" + "".join(f"C{i:05d};{20 + i};Butwal\n" for i in range(9)) + "C00010;44;Butwal;moved\n"
    _, rows, _, _ = read_job.reading(text, {"kind": "delimited", "separator": ";", "width": 3, "line": 1, "names": True, "uneven": 1})
    assert rows[-1][2] == "unclear" and not any(cell[0] for cell in rows[-1][1].values())


if __name__ == "__main__":
    total = Counter()
    for case, result in score(sys.argv[1]).items():
        print(f"{case:48}", dict(result) if isinstance(result, Counter) else result)
        total.update(result if isinstance(result, Counter) else {"not one reading": 1})
    print("ALL", dict(total))
