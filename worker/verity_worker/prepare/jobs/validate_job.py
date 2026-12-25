"""Judges a cleaning result. Trusted, and in its own container: the cleaning code can't reach or influence it.

In: /in (the original files), /out (what the cleaning code wrote), /rules (checks, plan, run id); all read-only.
Out: /result/<dataset>.clean.csv, /result/<dataset>.set_aside.csv, /result/result.json.

Part 1 uses only Python's csv module, not Spark, so a mistake in the cleaning library can't hide itself. It walks
the original file and both output files side by side. Every row must appear exactly once, and every changed value
must be one the frozen plan allows. It writes the final files itself, from the original text.
Part 2 runs Great Expectations on exactly those final files.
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
MOST_SET_ASIDE = 0.5  # with more than half the rows gone, the file itself is the problem
csv.field_size_limit(10_000_000)
results: list[dict] = []


def record(check: str, passed: bool, unexpected: int = 0, evaluated: int = 0, by: str = "row audit") -> None:
    results.append({"check": check, "passed": bool(passed), "unexpected": int(unexpected), "evaluated": int(evaluated), "by": by})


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


totals, changes = {}, Counter()
for dataset in context["datasets"]:
    spec, rules = checks[dataset], [r for r in plan["rules"] if r["dataset"] == dataset]
    by_column = {c: [r for r in rules if r["op"] in ("map_values", "parse_dates") and r["column"] == c] for c in spec["columns"]}
    rule_ids, reasons, seen = {r["id"] for r in rules}, Counter(), set()
    kept_rows, removed_rows = rows_of(f"/out/{dataset}/kept"), rows_of(f"/out/{dataset}/removed")
    kept_header, removed_header = next(kept_rows), next(removed_rows)
    kept, removed = next(kept_rows, None), next(removed_rows, None)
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

# ---------- Part 2 ----------
import great_expectations as gx  # noqa: E402
from cleaning import spark_session  # noqa: E402
from pyspark.sql import functions as F  # noqa: E402

E = gx.expectations
spark = spark_session()
source = gx.get_context(mode="ephemeral").data_sources.add_spark(name="clean")
frames = {d: spark.read.csv(f"/result/{d}.clean.csv", header=True, multiLine=True, escape='"').cache() for d in totals}


def expect(dataset: str, df, suite: dict, label: str = "") -> None:
    batch = (source.add_dataframe_asset(name=dataset + label).add_batch_definition_whole_dataframe("all")
             .get_batch(batch_parameters={"dataframe": df}))
    for check, expectation in suite.items():
        r = batch.validate(expectation, result_format="BASIC")
        error = (r.exception_info or {}).get("raised_exception")
        record(f"{dataset}.{check}", r.success and not error, r.result.get("unexpected_count") or 0, r.result.get("element_count") or 0, "great_expectations")


for dataset, df in frames.items():
    spec, t = checks[dataset], totals[dataset]
    suite = {"schema": E.ExpectTableColumnsToMatchOrderedList(column_list=[*spec["columns"], "source_row"]),
             "enough_rows": E.ExpectTableRowCountToBeBetween(min_value=max(1, int((t["received"] - t["duplicates"]) * (1 - MOST_SET_ASIDE))),
                                                             max_value=t["received"]),
             f"{spec['id']}.duplicate_id": E.ExpectColumnValuesToBeUnique(column=spec["id"])}
    typed = df
    for column, s in spec["columns"].items():
        suite[f"{column}.missing"] = E.ExpectColumnValuesToNotBeNull(column=column)
        if s["kind"] == "id":
            suite[f"{column}.bad_format"] = E.ExpectColumnValuesToMatchRegex(column=column, regex=s["pattern"])
        elif s["kind"] == "category":
            suite[f"{column}.unknown_category"] = E.ExpectColumnValuesToBeInSet(column=column, value_set=s["values"])
        elif s["kind"] == "date":
            suite[f"{column}.bad_format"] = E.ExpectColumnValuesToMatchStrftimeFormat(column=column, strftime_format="%Y-%m-%d")
            typed = typed.withColumn(column, F.try_to_date(column, "yyyy-MM-dd"))
        else:
            suite[f"{column}.bad_format"] = E.ExpectColumnValuesToMatchRegex(column=column, regex=r"^-?\d+$" if s["kind"] == "integer" else r"^-?\d+(\.\d+)?$")
            typed = typed.withColumn(column, F.col(column).try_cast("double"))
    expect(dataset, df, suite)

    ranges = {f"{c}.out_of_range": E.ExpectColumnValuesToBeBetween(column=c, min_value=s["min"], max_value=s.get("max"))
              for c, s in spec["columns"].items() if "min" in s}
    if "order" in spec:
        a, b = spec["order"]
        ranges[f"{b}.wrong_order"] = E.ExpectColumnPairValuesAToBeGreaterThanB(column_A=b, column_B=a, or_equal=True, ignore_row_if="either_value_is_missing")
    if spec.get("parent") and spec["parent"]["dataset"] in frames:
        key = spec["parent"]["column"]
        extra = spec.get("not_before_parent")
        up = frames[spec["parent"]["dataset"]].groupBy(F.col(key).alias("_id")).agg(
            F.max(F.try_to_date(extra[1], "yyyy-MM-dd") if extra else F.lit(None).cast("date")).alias("_parent_date"))
        typed = typed.join(up, F.col(key) == F.col("_id"), "left").withColumn("_parent", F.when(F.col("_id").isNull(), "missing").otherwise("found"))
        ranges[f"{key}.orphan"] = E.ExpectColumnValuesToBeInSet(column="_parent", value_set=["found"])
        if extra:
            ranges[f"{extra[0]}.before_parent"] = E.ExpectColumnPairValuesAToBeGreaterThanB(
                column_A=extra[0], column_B="_parent_date", or_equal=True, ignore_row_if="either_value_is_missing")
    expect(dataset, typed, ranges, "_typed")
spark.stop()

files = {p.name: {"sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "bytes": p.stat().st_size} for p in sorted(Path("/result").glob("*.csv"))}
Path("/result/result.json").write_text(json.dumps({
    "passed": all(r["passed"] for r in results), "checks": results, "totals": totals, "changes": dict(sorted(changes.items())), "files": files}))
