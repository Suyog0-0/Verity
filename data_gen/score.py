"""Score a preparation result against the private answer key. For the data's owner, on their own machine.

    uv run --project worker python data_gen/score.py OUT [--answer-key-dir DIR]

OUT is a folder written by `python -m verity_worker.prepare --local data OUT`. This is the only program that reads
the key, and it runs after preparation has finished: the engine, the model and the sandbox never see the key or
this score. It prints totals per kind of error and nothing else: no ids, rows, planted values or true values.
"""
from __future__ import annotations

import argparse
import csv
import json
from collections import Counter
from pathlib import Path

from generate import ID_COLUMN, REPO, setting

FIXABLE = {"inconsistent_region", "mixed_date_format"}  # the others have no knowable true value, so setting aside is right


def rows(path: Path) -> list[dict]:
    with path.open(newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def score(out: Path, key_dir: Path) -> dict[str, Counter]:
    manifest = json.loads((key_dir / "manifest.json").read_text())
    used = json.loads((out / "report.json").read_text())["report"]["provenance"]["inputs"]
    if {f"{d}.csv": sha for d, sha in used.items()} != {n: f["sha256"] for n, f in manifest["files"].items()}:
        raise SystemExit("This result wasn't made from the files this answer key belongs to.")

    key = rows(key_dir / "planted_errors.csv")
    totals: dict[str, Counter] = {k["error_type"]: Counter() for k in key}
    other = totals["rows without a planted error"] = Counter()
    for name, id_column in ID_COLUMN.items():
        planted = {k["row_id"]: k for k in key if k["file"] == f"{name}.csv" and k["error_type"] != "duplicate_row"}
        for row in rows(out / f"{name}.clean.csv"):
            if k := planted.get(row[id_column]):
                right = row[k["column"]] == k["true_value"]
                totals[k["error_type"]]["corrected" if right else "missed"] += 1
        for row in rows(out / f"{name}.set_aside.csv"):
            k = planted.get(row[id_column])
            if row["reason"] in ("exact_duplicate", "same_after_cleaning"):
                totals["duplicate_row"]["removed"] += 1
            elif row["reason"] == "parent_set_aside":
                (totals[k["error_type"]] if k else other)["set aside with its parent"] += 1
            elif k:
                totals[k["error_type"]]["set aside" if k["error_type"] not in FIXABLE else "set aside, could be corrected"] += 1
            else:
                other["set aside by mistake"] += 1
    totals["duplicate_row"]["missed"] = sum(k["error_type"] == "duplicate_row" for k in key) - totals["duplicate_row"]["removed"]
    return totals


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("out", type=Path)
    parser.add_argument("--answer-key-dir", type=Path, default=None)
    args = parser.parse_args()
    key_dir = args.answer_key_dir or Path(setting("VERITY_EVAL_DIR", REPO / ".env") or "~/verity-eval")
    for kind, counts in score(args.out, key_dir.expanduser()).items():
        print(f"{kind:30}", ", ".join(f"{n} {what}" for what, n in sorted(counts.items()) if n) or "none")


if __name__ == "__main__":
    main()
