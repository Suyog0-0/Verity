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
import unicodedata
from collections import Counter
from datetime import date
from decimal import Decimal
from pathlib import Path

context = json.loads(Path("/rules/context.json").read_text())
plan, checks = json.loads(Path("/rules/plan.json").read_text()), context["checks"]["datasets"]
AS_WRITTEN = {**dict.fromkeys(("delimited", "aligned"), lambda text: (text.strip(), text.replace('""', '"').strip())), "json": lambda text: (text, json.loads(f'"{text}"').strip()), "labels": lambda text: (text,)}  # what a piece of the original can say, for each format
MONTHS = "january february march april may june july august september october november december".split()
PIECES = {"YYYY": r"(?P<y>\d{4})", "Month": r"(?P<name>[A-Za-z]{4,9})", "Mon": r"(?P<short>[A-Za-z]{3})", "MM": r"(?P<m>\d\d)", "DD": r"(?P<d>\d\d)", "M": r"(?P<m>\d\d?)", "D": r"(?P<d>\d\d?)",
          "hh:mm": r"[0-2]\d:[0-5]\d(?::[0-5]\d(?:\.\d{1,9})?)?Z?"}
GAP = "['\u2019]"
CURRENCY = "(?:[£$€₹¥]|USD|EUR|GBP|CHF|INR|NPR|JPY|AUD|CAD)"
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


def shape_of(name: str) -> re.Pattern:
    """The form a date must have, built from the format's own name. Beside the name of a month, a day may have one digit."""
    text = re.sub("YYYY|Month|Mon|MM|DD|hh:mm|M|D", lambda m: PIECES["D" if m[0] == "DD" and "Mon" in name else m[0]], re.escape(name).replace(r"\ ", " ").replace(r"\-", "-"))
    return re.compile(text.replace(" [0-2]", "[ T][0-2]"))


def day(old: str, name: str) -> str | None:
    """The date in a text of this form, worked out without Spark. None: another form, or a day that doesn't exist."""
    if not (m := shape_of(name).fullmatch(old)):
        return None
    f = m.groupdict()
    word = (f.get("name") or f.get("short") or "").lower()
    known = [i for i, month in enumerate(MONTHS, 1) if word and word == (month if f.get("name") else month[:3])]
    try:
        return date(int(f["y"]), int(f["m"]) if f.get("m") else known[0], int(f["d"])).isoformat()
    except (ValueError, IndexError):
        return None


def cleaned(old: str, exact: list[dict], loose: list[dict], spec: dict) -> str:
    """The value after all rules of its column. Used for a row that was dropped, because the cleaning code only says what it had been."""
    if exact:
        old = exactly(old, exact, spec)[0]
    for rule in loose:
        if rule["op"] == "map_values":
            old = rule["becomes"] if old in rule["values"] else old
        else:
            found = {d for name in rule["formats"] if (d := day(old, name)) and explained(old, d, [rule])}
            old = found.pop() if len(found) == 1 else old
    return old


def explained(old: str, new: str, rules: list[dict]) -> str | None:
    """The id of the plan rule that turns old into new, or None."""
    for rule in rules:
        if rule["op"] == "map_values" and old in rule["values"] and new == rule["becomes"]:
            return rule["id"]
        if rule["op"] == "parse_dates":
            numeric = re.fullmatch(r"(\d\d?)[/.-](\d\d?)[/.-]\d{4}", old)
            if numeric and not rule.get("sure") and int(numeric[1]) <= 12 and int(numeric[2]) <= 12 and int(numeric[1]) != int(numeric[2]):
                continue  # two possible dates and nobody said which, so no reading is allowed
            if new and new in [day(old, name) for name in rule["formats"]]:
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
        if r["op"] == "tidy_text":  # by what Unicode says about each character, not by the list the cleaning code uses
            new = "".join("" if unicodedata.category(c) == "Cf" else " " if c.isspace() else c for c in value).strip(" ")
        elif r["op"] == "read_whole":
            if m := re.fullmatch(r"([0-9]{1,9})(?:\.0+)? ?(?:(?:year|years|yr|yrs)(?: old)?)?", value):
                new = m[1]
        elif r["op"] == "tidy_id":
            letters, digits = re.fullmatch(r"\^([A-Z]+)(.+)\$", spec["pattern"]).groups()
            head, tail = value[:len(letters)], value[len(letters):]
            if head.upper() == letters and re.fullmatch(digits, tail[tail[:1] in tuple(" _.-"):]):
                new = letters + tail[tail[:1] in tuple(" _.-"):]
        elif r["op"] == "take_id":
            found = re.findall(f"(?<![A-Za-z0-9]){spec['pattern'].strip('^$')}(?![A-Za-z0-9])", value)
            new = found[0] if len(found) == 1 else value
        elif r["op"] == "read_numbers":
            thousands, point = ",." if r["style"] == "1,234.50" else ".,"
            t, p = re.escape(thousands), re.escape(point)
            if m := re.fullmatch(rf"(-?){CURRENCY}? ?([0-9]{{1,3}}(?:(?:{t}[0-9]{{3}})+|(?: [0-9]{{3}})+|(?:{GAP}[0-9]{{3}})+)|[0-9]+)(?:{p}([0-9]+))? ?{CURRENCY}?", value):
                new = m[1] + re.sub("[^0-9]", "", m[2]) + (f".{m[3]}" if m[3] else "")
        elif r["op"] == "convert_unit" and re.fullmatch(r"-?[0-9]{1,12}(\.[0-9]+)?", value):
            new = f"{Decimal(value) * r['factor']:f}"
            new = new.rstrip("0").rstrip(".") if "." in new else new
            new = "0" if new == "-0" else new
        if new != value:
            value = new
            used.append(r["id"])
    return value, used


TAKES, EXACT = ("take_column", "split_column", "join_columns", "fill_constant"), ("tidy_text", "tidy_id", "take_id", "read_whole", "read_numbers", "convert_unit")
totals, changes, empty = {}, Counter(), {}
for dataset in context["datasets"]:
    spec, rules = checks[dataset], [r for r in plan["rules"] if r["dataset"] == dataset]
    by_column = {c: [r for r in rules if r["op"] in ("map_values", "parse_dates") and r["column"] == c] for c in spec["columns"]}
    steps, exact = [r for r in rules if r["op"] in TAKES], {c: [r for r in rules if r["op"] in EXACT and r["column"] == c] for c in spec["columns"]}
    file = Path(f"/original/{dataset}.csv").read_bytes() if steps else b""
    text = file.decode("utf-16" if file[:2] in (b"\xff\xfe", b"\xfe\xff") else "utf-8-sig")
    line_ends, places, missing, dropped = [m.start() for m in re.finditer("\r\n|\n|\r", text)], 0, 0, 0
    how = plan["formats"][dataset]["kind"] if steps else None
    escape = steps and plan["formats"][dataset].get("escape")
    rule_ids, reasons, seen = {r["id"] for r in rules}, Counter(), set()
    same_later = any(r["op"] == "drop_same_after_cleaning" for r in rules)
    kept_rows, removed_rows = rows_of(f"/out/{dataset}/kept"), rows_of(f"/out/{dataset}/removed")
    kept_header, removed_header = next(kept_rows), next(removed_rows)
    kept, removed = next(kept_rows, None), next(removed_rows, None)
    empty[dataset], results_of = Counter(), {}
    received = clean = unaccounted = altered = unexplained = false_duplicates = 0

    with (open(f"/in/{dataset}.csv", newline="", encoding="utf-8-sig") as source,
          open(f"/result/{dataset}.clean.csv", "w", newline="", encoding="utf-8") as good,
          open(f"/result/{dataset}.set_aside.csv", "w", newline="", encoding="utf-8") as aside,
          open(f"/result/{dataset}.source.csv" if steps else os.devnull, "w", newline="", encoding="utf-8") as trace):
        trace = csv.writer(trace, lineterminator="\n")
        reader, good, aside = csv.reader(source), csv.writer(good, lineterminator="\n"), csv.writer(aside, lineterminator="\n")
        header, columns = next(reader), list(spec["columns"])
        good.writerow([*columns, "source_row"])
        odd = header[-1] == "note" and header[:2] == ["line", "at"]  # some rows didn't fit the table, and say why
        trace.writerow([*columns, "source_row", "source_line", "value_lines", *(["note", "raw"] if odd else [])])
        aside.writerow([*columns, "source_row", "source_file", "reason", "failed_check", "rule_id", "proposed", "run_id", "set_aside_at"])
        for raw in (r for r in reader if r):
            received += 1
            original = dict(zip(header, raw))
            untouched = [v.strip(" ") for v in raw[2:]]
            if steps:  # every value must stand in the uploaded file, word for word, at the place it was read from
                spots = original["at"].split(" ")
                lines_of, whole = {}, ""
                if odd and raw[-1]:
                    start, end = map(int, spots[-1].split(":"))
                    whole, rest = text[start:end], list(text[start:end])
                    for a, b in (map(int, s.split(":")) for s in spots[:-1] if s != "-"):
                        rest[max(a - start, 0):b - start] = " " * (b - max(a, start))
                    # Beside its values such a row holds only what separates them. More is told by its note: a value too many, or a row nobody could read.
                    dropped += raw[-1] not in ("extra", "unclear") and bool("".join(rest).strip(" \t\r\n,;|\"\\")) or raw[-1] == "unclear" and any(raw[2:-1])
                for name, value, spot in zip(header[2:], raw[2:], spots) if not odd else zip(header[2:-1], raw[2:-1], spots):
                    start, end = map(int, spot.split(":")) if spot != "-" else (0, 0)
                    places += 1
                    missing += value not in (re.sub(r"\\(.)", r"\1", text[start:end], flags=re.S).replace('""', '"').strip(), re.sub(r"\\(.)", r"\1", text[start:end], flags=re.S).strip()) if escape else value not in AS_WRITTEN[how](text[start:end])
                    lines_of[name] = bisect.bisect_right(line_ends, start - 1) + 1 if value else 0
                original = taken(original, spec, steps)
                trace.writerow([*original.values(), received, raw[0], " ".join(str(next((n for s in r.get("sources") or [] if (n := lines_of[s])), 0)) for r in steps), *([raw[-1], whole] if odd else [])])
            old = [original[c].strip(" ") for c in columns]
            fingerprint, number = hash(tuple(old)), str(received)
            in_kept, in_removed = bool(kept) and kept[0] == number, bool(removed) and removed[0] == number
            unaccounted += in_kept == in_removed  # in neither file, or in both
            if in_kept:
                altered += bool(steps and odd and raw[-1] == "unclear")  # nobody could read it, so it can't be clean
                row = dict(zip(kept_header, kept))
                for column, before in zip(columns, old):
                    if exact[column]:
                        before, used = exactly(before, exact[column], spec["columns"][column])
                        changes.update(used)
                    if row.get(column) != before:
                        rule = explained(before, row.get(column, ""), by_column[column])
                        unexplained += rule is None
                        if rule:
                            changes[rule] += 1
                if same_later:
                    results_of[number] = hash(tuple(row.get(c, "") for c in columns))
                good.writerow([*[row.get(c, "") for c in columns], number])
                empty[dataset].update(c for c in columns if not row.get(c))
                clean += 1
                kept = next(kept_rows, None)
            if in_removed:
                row = dict(zip(removed_header, removed))
                altered += (row.get("reason") == "unread") != bool(steps and odd and raw[-1] == "unclear")
                altered += [row.get(c) for c in (header[2:] if steps else columns)] != (untouched if steps else old) or row.get("rule") not in rule_ids
                if row.get("reason") == "exact_duplicate":
                    false_duplicates += fingerprint not in seen
                if row.get("reason") == "same_after_cleaning":  # the row it names was kept, and cleaning this one gives exactly the same
                    mine = hash(tuple(cleaned(v, exact[c], by_column[c], spec["columns"][c]) for c, v in zip(columns, old)))
                    false_duplicates += results_of.get((row.get("proposed") or "").removeprefix("same as row ")) != mine
                reasons[row.get("reason") or "unknown"] += 1
                aside.writerow([*[original[c] for c in columns], number, f"{dataset}.csv", row.get("reason"), row.get("check"),
                                row.get("rule"), whole.strip() if row.get("reason") == "unread" else row.get("proposed"), context["run_id"], context["now"]])
                removed = next(removed_rows, None)
            seen.add(fingerprint)
    unaccounted += (kept is not None) + (removed is not None)  # rows that were never in the original file

    duplicates = reasons.pop("exact_duplicate", 0) + reasons.pop("same_after_cleaning", 0)
    totals[dataset] = {"received": received, "clean": clean, "set_aside": sum(reasons.values()), "duplicates": duplicates, "reasons": dict(sorted(reasons.items()))}
    record(f"{dataset}.row_accounting", unaccounted == 0 and received == clean + duplicates + sum(reasons.values()), unaccounted, received)
    record(f"{dataset}.originals_preserved", altered == 0, altered, received)
    record(f"{dataset}.changes_explained", unexplained == 0, unexplained, clean)
    if steps:
        record(f"{dataset}.found_in_original", missing == 0, missing, places)
        if odd:
            record(f"{dataset}.nothing_dropped", dropped == 0, dropped, received)
    record(f"{dataset}.duplicates_are_real", false_duplicates == 0, false_duplicates, duplicates)

files = [{"name": p.name, "sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "bytes": p.stat().st_size} for p in sorted(Path("/result").glob("*.csv"))]
Path("/result/result.json").write_text(json.dumps({"checks": results, "totals": totals, "changes": dict(sorted(changes.items())), "empty": empty, "files": files}))
