"""Audits a cleaning result before a person sees it. Trusted, and in its own container: the cleaning code can't reach or influence it.

In: /in (the original files), /out (what the cleaning code wrote), /rules (checks, plan, run id); all read-only.
Out: /result/<dataset>.clean.csv, /result/<dataset>.set_aside.csv, /result/result.json.

It uses only Python's csv module, not Spark, so a mistake in the cleaning library can't hide itself. It walks the original
file and both output files side by side. Every row must appear exactly once, and every changed value must be one the approved
plan allows. It writes the final files itself, from the original text: these are what a person approves, and what
validate_job.py then checks.
"""
import csv
import glob
import hashlib
import json
import os
import re
from collections import Counter
from datetime import datetime
from pathlib import Path

context = json.loads(Path("/rules/context.json").read_text())
plan, checks = json.loads(Path("/rules/plan.json").read_text()), context["checks"]["datasets"]
FORMATS = {"YYYY/MM/DD": "%Y/%m/%d", "DD Mon YYYY": "%d %b %Y", "Mon DD, YYYY": "%b %d, %Y", "DD/MM/YYYY": "%d/%m/%Y",
           "MM/DD/YYYY": "%m/%d/%Y", "DD-MM-YYYY": "%d-%m-%Y", "MM-DD-YYYY": "%m-%d-%Y"}
csv.field_size_limit(10_000_000)
results: list[dict] = []


def record(check: str, passed: bool, unexpected: int = 0, evaluated: int = 0) -> None:
    results.append({"check": check, "passed": bool(passed), "unexpected": int(unexpected), "evaluated": int(evaluated), "by": "row audit"})


def rows_of(folder: str):
    """The rows Spark wrote, in order, with their row number."""
    parts = sorted(glob.glob(f"{folder}/part-*.csv"))
    if len(parts) != 1 or os.path.islink(parts[0]):
        raise SystemExit("the cleaning code wrote no usable output")
    with open(parts[0], newline="", encoding="utf-8") as f:
        reader = csv.reader(f)
        yield next(reader)
        yield from reader


def explained(old: str, new: str, rules: list[dict]) -> str | None:
    """The id of the plan rule that turns old into new, or None."""
    for rule in rules:
        if rule["op"] == "map_values" and old in rule["values"] and new == rule["becomes"]:
            return rule["id"]
        if rule["op"] == "parse_dates":
            readings = {}
            for name in rule["formats"]:
                try:
                    readings[name] = datetime.strptime(old, FORMATS[name]).strftime("%Y-%m-%d")
                except ValueError:
                    pass
            numeric = re.fullmatch(r"(\d\d)[/-](\d\d)[/-]\d{4}", old)
            if numeric and not rule.get("sure") and numeric[1] <= "12" and numeric[2] <= "12" and numeric[1] != numeric[2]:
                continue  # two possible dates and nobody said which, so no reading is allowed
            if new in readings.values():
                return rule["id"]
    return None


totals, changes, empty = {}, Counter(), {}
for dataset in context["datasets"]:
    spec, rules = checks[dataset], [r for r in plan["rules"] if r["dataset"] == dataset]
    by_column = {c: [r for r in rules if r["op"] in ("map_values", "parse_dates") and r["column"] == c] for c in spec["columns"]}
    rule_ids, reasons, seen = {r["id"] for r in rules}, Counter(), set()
    kept_rows, removed_rows = rows_of(f"/out/{dataset}/kept"), rows_of(f"/out/{dataset}/removed")
    kept_header, removed_header = next(kept_rows), next(removed_rows)
    kept, removed = next(kept_rows, None), next(removed_rows, None)
    empty[dataset] = Counter()
    received = clean = unaccounted = altered = unexplained = false_duplicates = 0

    with (open(f"/in/{dataset}.csv", newline="", encoding="utf-8-sig") as source,
          open(f"/result/{dataset}.clean.csv", "w", newline="", encoding="utf-8") as good,
          open(f"/result/{dataset}.set_aside.csv", "w", newline="", encoding="utf-8") as aside):
        reader, good, aside = csv.reader(source), csv.writer(good, lineterminator="\n"), csv.writer(aside, lineterminator="\n")
        header, columns = next(reader), list(spec["columns"])
        good.writerow([*columns, "source_row"])
        aside.writerow([*columns, "source_row", "source_file", "reason", "failed_check", "rule_id", "proposed", "run_id", "set_aside_at"])
        for raw in (r for r in reader if r):
            received += 1
            original = dict(zip(header, raw))
            old = [original[c].strip(" ") for c in columns]
            fingerprint, number = hash(tuple(old)), str(received)
            in_kept, in_removed = bool(kept) and kept[0] == number, bool(removed) and removed[0] == number
            unaccounted += in_kept == in_removed  # in neither file, or in both
            if in_kept:
                row = dict(zip(kept_header, kept))
                for column, before in zip(columns, old):
                    if row.get(column) != before:
                        rule = explained(before, row.get(column, ""), by_column[column])
                        unexplained += rule is None
                        if rule:
                            changes[rule] += 1
                good.writerow([*[row.get(c, "") for c in columns], number])
                empty[dataset].update(c for c in columns if not row.get(c))
                clean += 1
                kept = next(kept_rows, None)
            if in_removed:
                row = dict(zip(removed_header, removed))
                altered += [row.get(c) for c in columns] != old or row.get("rule") not in rule_ids
                if row.get("reason") == "exact_duplicate":
                    false_duplicates += fingerprint not in seen
                reasons[row.get("reason") or "unknown"] += 1
                aside.writerow([*[original[c] for c in columns], number, f"{dataset}.csv", row.get("reason"), row.get("check"),
                                row.get("rule"), row.get("proposed"), context["run_id"], context["now"]])
                removed = next(removed_rows, None)
            seen.add(fingerprint)
    unaccounted += (kept is not None) + (removed is not None)  # rows that were never in the original file

    duplicates = reasons.pop("exact_duplicate", 0)
    totals[dataset] = {"received": received, "clean": clean, "set_aside": sum(reasons.values()), "duplicates": duplicates, "reasons": dict(sorted(reasons.items()))}
    record(f"{dataset}.row_accounting", unaccounted == 0 and received == clean + duplicates + sum(reasons.values()), unaccounted, received)
    record(f"{dataset}.originals_preserved", altered == 0, altered, received)
    record(f"{dataset}.changes_explained", unexplained == 0, unexplained, clean)
    record(f"{dataset}.duplicates_are_real", false_duplicates == 0, false_duplicates, duplicates)

files = [{"name": p.name, "sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "bytes": p.stat().st_size} for p in sorted(Path("/result").glob("*.csv"))]
Path("/result/result.json").write_text(json.dumps({"checks": results, "totals": totals, "changes": dict(sorted(changes.items())), "empty": empty, "files": files}))
