"""Puts a suite of messy values through the real engine and counts what became of each. No AI, no judgement: every value has one right outcome.

A careful person answers the questions: they know what a spelling means and how the file writes its dates and numbers, and they agree to what is offered.
They can't answer what Verity doesn't ask. "wrong" is the number that matters most: a value that was loaded and isn't what the text means.
"""
from __future__ import annotations

import json
import sys
from collections import Counter, defaultdict
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parents[1]))
from test_prepare_files import Desk, table  # noqa: E402

COLUMNS = {"customers": ["customer_id", "age", "gender", "region", "join_date"], "policies": ["policy_id", "customer_id", "type", "premium", "start_date", "end_date"]}
ORDINARY = {"customers": ["C{:05d}", "40", "female", "West", "2020-01-01"], "policies": ["P{:06d}", "C00001", "home", "300.00", "2021-01-01", "2022-01-01"]}


def quoted(value: str) -> str:
    return '"' + value.replace('"', '""') + '"'


def row(dataset: str, number: int, changes: dict) -> str:
    values = dict(zip(COLUMNS[dataset], [v.format(number) for v in ORDINARY[dataset]])) | changes
    return ",".join(quoted(v) for v in values.values()) + "\n"


class Person(Desk):
    def __init__(self, folder: Path, file: dict):
        self.file, self.about = file, []
        dataset, rows = file["dataset"], []
        for case in file["cases"]:
            rows.append(row(dataset, 50000 + len(rows), {case["column"]: case["raw"]}))
            self.about.append(("case", case))
        for kind in ("same", "differ"):
            for pair in file[kind]:
                number = 50000 + len(rows)
                rows += [row(dataset, number, one) for one in pair]
                self.about += [(kind, pair), (kind, pair)]
        rows += [row(dataset, i, {}) for i in range(1, 3 * len(rows) + 1)]  # ordinary rows, so the messy ones aren't the majority
        texts = {d: ",".join(COLUMNS[d]) + "\n" for d in COLUMNS}
        texts[dataset] += "".join(rows)
        if dataset != "customers":
            texts["customers"] += row("customers", 1, {})
        used = {d: t for d, t in texts.items() if t.count("\n") > 1}
        folder.mkdir(parents=True)
        super().__init__(folder, used, dict.fromkeys(used), {})

    def answer(self, q: dict) -> dict | None:
        body = q["body"]
        if body["subject"] == "spelling":
            means = {c["raw"].strip(): c["wants"] for _, c in self.about if isinstance(c, dict)}
            means |= {v.strip(): next((a for a in body["allowed"] if a.lower() == v.strip().lower()), None) for kind, pair in self.about if kind in ("same", "differ") for one in pair for v in one.values()}
            return {"map": {f["value"]: means.get(f["value"]) for f in body["found"]}}
        if body["subject"] == "date":
            wanted = "D" if self.file["first"] == "day" else "M"
            return {"formats": body["allowed"] if body["kind"] == "multiple" else [f for f in body["allowed"] if f.startswith(wanted)]}
        if body["subject"] == "number" and self.file.get("style") in [c["value"] for c in body["choices"]]:
            return {"choice": self.file["style"]}
        return {"choice": next(c["value"] for c in body["choices"] if c["value"] != "set_aside")}


def score(suite: dict, folder: Path) -> tuple[dict, list[str]]:
    """How often each kind ended right, needlessly set aside, or wrong. "right" includes a value that had to be set aside and was."""
    counts, seen = defaultdict(Counter), []
    for n, file in enumerate(suite["files"]):
        person = Person(folder / str(n), file)
        person.result()
        clean = {int(r["source_row"]): r for r in table(person.out / f"{file['dataset']}.clean.csv")}
        pairs = iter(enumerate(person.about, 1))
        for number, (kind, about) in pairs:
            if kind == "case":
                got = clean[number][about["column"]] if number in clean else None
                outcome = "right" if got == about["wants"] else "set aside" if got is None else "wrong"
                counts[about["kind"]][outcome] += 1
                if outcome != "right":
                    seen.append(f"{outcome}: {about['kind']}: {ascii(about['raw'])}")
            else:
                next(pairs)
                left = (number in clean) + (number + 1 in clean)
                name = "one record written in two ways" if kind == "same" else "one id with two different records"
                outcome = "right" if left == (1 if kind == "same" else 0) else "wrong" if left == 2 or kind == "differ" else "set aside"
                counts[name][outcome] += 1
                if outcome != "right":
                    seen.append(f"{outcome}: {name}: {ascii(about)}")
    return {k: dict(v) for k, v in counts.items()}, seen


if __name__ == "__main__":
    found, seen = score(json.loads(Path(sys.argv[1]).read_text(encoding="utf-8")), Path(sys.argv[2]))
    print("\n".join(sorted(seen)))
    total = sum((Counter(v) for v in found.values()), Counter())
    print(json.dumps({"kinds": found, "total": dict(total)}, indent=1))
