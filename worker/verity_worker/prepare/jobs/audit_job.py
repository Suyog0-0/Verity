"""Audits a cleaning result before a person sees it. Trusted, and in its own container: the cleaning code can't reach or influence it.

In: /in (the original files, or the tables read_job.py made of them), /original (the files as they were uploaded), /out (what the cleaning code wrote), /rules (checks, plan, run id); all read-only.
Out: /result/<dataset>.clean.csv, /result/<dataset>.set_aside.csv, /result/result.json.

It uses only Python's csv module, not Spark, so a mistake in the cleaning library can't hide itself. It walks the original
file and both output files side by side. Every row must appear exactly once, and every changed value must be one the approved
plan allows. It writes the final files itself, from the original text: these are what a person approves, and what
validate_job.py then checks.
"""
import bisect
import csv
import glob
import hashlib
import json
import os
import re
from collections import Counter
from datetime import datetime
from decimal import Decimal
from pathlib import Path

context = json.loads(Path("/rules/context.json").read_text())
plan, checks = json.loads(Path("/rules/plan.json").read_text()), context["checks"]["datasets"]
AS_WRITTEN = {"delimited": lambda text: (text.strip(), text.replace('""', '"').strip()), "json": lambda text: (text, json.loads(f'"{text}"').strip()), "labels": lambda text: (text,)}  # what a piece of the original can say, for each format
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


def taken(raw: dict, spec: dict, steps: list[dict]) -> dict:
    """What each column holds before any value is changed, worked out again without the cleaning library."""
    out = {}
    for r in steps:
        texts = [raw[s].strip(" ") for s in r.get("sources") or []]
        if r["op"] == "take_column":
            value = texts[0]
        elif r["op"] == "split_column":
            halves = texts[0].split(r["separator"])
            value = halves[r["part"] - 1] if len(halves) == 2 else texts[0]
        elif r["op"] == "join_columns":
            value = r["separator"].join(t.zfill(2) if r["separator"] == "-" and re.fullmatch("[0-9]", t) else t for t in texts if t)
        else:
            value = r["value"]
        out[r["column"]] = value.strip(" ")
    return {c: out[c] for c in spec["columns"]}


def exactly(old: str, rules: list[dict], spec: dict) -> tuple[str, list[str]]:
    """The one value that numbers and ids must have after these rules, and which rules changed it."""
    value, used = old, []
    for r in rules:
        new = value
        if r["op"] == "take_id":
            found = re.findall(f"(?<![A-Za-z0-9]){spec['pattern'].strip('^$')}(?![A-Za-z0-9])", value)
            new = found[0] if len(found) == 1 else value
        elif r["op"] == "read_numbers":
            thousands, point = ",." if r["style"] == "1,234.50" else ".,"
            t, p = re.escape(thousands), re.escape(point)
            if m := re.fullmatch(rf"(-?)[£$€]? ?([0-9]{{1,3}}(?:{t}[0-9]{{3}})+|[0-9]+)(?:{p}([0-9]+))? ?[£$€]?", value):
                new = m[1] + m[2].replace(thousands, "") + (f".{m[3]}" if m[3] else "")
        elif re.fullmatch(r"-?[0-9]{1,12}(\.[0-9]+)?", value):  # convert_unit
            new = f"{Decimal(value) * r['factor']:f}"
            new = new.rstrip("0").rstrip(".") if "." in new else new
            new = "0" if new == "-0" else new
        if new != value:
            value = new
            used.append(r["id"])
    return value, used


TAKES, EXACT = ("take_column", "split_column", "join_columns", "fill_constant"), ("take_id", "read_numbers", "convert_unit")
totals, changes, empty = {}, Counter(), {}
for dataset in context["datasets"]:
    spec, rules = checks[dataset], [r for r in plan["rules"] if r["dataset"] == dataset]
    by_column = {c: [r for r in rules if r["op"] in ("map_values", "parse_dates") and r["column"] == c] for c in spec["columns"]}
    steps, exact = [r for r in rules if r["op"] in TAKES], {c: [r for r in rules if r["op"] in EXACT and r["column"] == c] for c in spec["columns"]}
    text = Path(f"/original/{dataset}.csv").read_bytes().decode("utf-8-sig") if steps else ""
    line_ends, places, missing = [m.start() for m in re.finditer("\n", text)], 0, 0
    how = plan["formats"][dataset]["kind"] if steps else None
    rule_ids, reasons, seen = {r["id"] for r in rules}, Counter(), set()
    kept_rows, removed_rows = rows_of(f"/out/{dataset}/kept"), rows_of(f"/out/{dataset}/removed")
    kept_header, removed_header = next(kept_rows), next(removed_rows)
    kept, removed = next(kept_rows, None), next(removed_rows, None)
    empty[dataset] = Counter()
    received = clean = unaccounted = altered = unexplained = false_duplicates = 0

    with (open(f"/in/{dataset}.csv", newline="", encoding="utf-8-sig") as source,
          open(f"/result/{dataset}.clean.csv", "w", newline="", encoding="utf-8") as good,
          open(f"/result/{dataset}.set_aside.csv", "w", newline="", encoding="utf-8") as aside,
          open(f"/result/{dataset}.source.csv" if steps else os.devnull, "w", newline="", encoding="utf-8") as trace):
        trace = csv.writer(trace, lineterminator="\n")
        reader, good, aside = csv.reader(source), csv.writer(good, lineterminator="\n"), csv.writer(aside, lineterminator="\n")
        header, columns = next(reader), list(spec["columns"])
        good.writerow([*columns, "source_row"])
        trace.writerow([*columns, "source_row", "source_line", "value_lines"])
        aside.writerow([*columns, "source_row", "source_file", "reason", "failed_check", "rule_id", "proposed", "run_id", "set_aside_at"])
        for raw in (r for r in reader if r):
            received += 1
            original = dict(zip(header, raw))
            untouched = [v.strip(" ") for v in raw[2:]]
            if steps:  # every value must stand in the uploaded file, word for word, at the place it was read from
                spots = original["at"].split(" ")
                lines_of = {}
                for name, value, spot in zip(header[2:], raw[2:], spots):
                    start, end = map(int, spot.split(":")) if spot != "-" else (0, 0)
                    places += 1
                    missing += value not in AS_WRITTEN[how](text[start:end])
                    lines_of[name] = bisect.bisect_right(line_ends, start - 1) + 1 if value else 0
                original = taken(original, spec, steps)
                trace.writerow([*original.values(), received, raw[0], " ".join(str(next((n for s in r.get("sources") or [] if (n := lines_of[s])), 0)) for r in steps)])
            old = [original[c].strip(" ") for c in columns]
            fingerprint, number = hash(tuple(old)), str(received)
            in_kept, in_removed = bool(kept) and kept[0] == number, bool(removed) and removed[0] == number
            unaccounted += in_kept == in_removed  # in neither file, or in both
            if in_kept:
                row = dict(zip(kept_header, kept))
                for column, before in zip(columns, old):
                    if exact[column]:
                        wanted, used = exactly(before, exact[column], spec["columns"][column])
                        unexplained += row.get(column) != wanted
                        changes.update(used)
                    elif row.get(column) != before:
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
                altered += [row.get(c) for c in (header[2:] if steps else columns)] != (untouched if steps else old) or row.get("rule") not in rule_ids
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
    if steps:
        record(f"{dataset}.found_in_original", missing == 0, missing, places)
    record(f"{dataset}.duplicates_are_real", false_duplicates == 0, false_duplicates, duplicates)

files = [{"name": p.name, "sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "bytes": p.stat().st_size} for p in sorted(Path("/result").glob("*.csv"))]
Path("/result/result.json").write_text(json.dumps({"checks": results, "totals": totals, "changes": dict(sorted(changes.items())), "empty": empty, "files": files}))
