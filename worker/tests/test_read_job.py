"""The readers of read_job.py, against formats.json. FileCheckTests in the API reads the same examples, so the two can't drift apart."""
import json
from pathlib import Path

import pytest

from verity_worker.prepare.jobs import read_job

CASES = json.loads((Path(__file__).parent / "formats.json").read_text())


def records(text: str, how: dict) -> list:
    return list(read_job.READERS[how["kind"]](text.removeprefix("\ufeff"), how))


@pytest.mark.parametrize("case", [c for c in CASES if "formats" in c], ids=lambda c: c["name"])
def test_finds_what_the_api_found_and_every_value_stands_where_it_says(case):
    text = case["text"].removeprefix("\ufeff")
    for how in case["formats"]:
        found = records(text, how)
        assert (len(found), len({n for _, r in found for n in r})) == (how["records"], how["columns"])
        for _, record in found:
            for value, start, end in record.values():
                piece = text[start:end]
                assert not value or value in (piece, piece.replace('""', '"')) or how["kind"] == "json" and value == json.loads(f'"{piece}"')


@pytest.mark.parametrize("case", [c for c in CASES if "how" in c], ids=lambda c: c["name"])
def test_refuses_what_the_api_refuses_with_a_line_and_no_value(case):
    with pytest.raises(SystemExit) as stopped:
        records(case["text"], case["how"])
    assert str(stopped.value).startswith(f"line {case['line']}: " if "line" in case else "line ")
    assert not any(v in str(stopped.value) for v in ("C1", "C2", "London", "34"))


def test_missing_is_missing_and_numbers_keep_their_own_text():
    _, record = records('{"a": null, "b": 1.50, "c": "", "d": {"e": 1e2}, "f": false}', {"kind": "json"})[0]
    assert {k: v for k, (v, _, _) in record.items()} == {"a": "", "b": "1.50", "c": "", "d.e": "1e2", "f": "false"}
    [(_, one), (_, two)] = records("Id: 1\nArea:\n\nId: 2\nTime: 12:30", {"kind": "labels", "starts": "blank"})
    assert (one["Area"][0], "Area" in two, two["Time"][0]) == ("", False, "12:30")
