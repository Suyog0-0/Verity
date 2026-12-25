"""Runs Great Expectations on exactly the cleaned files a person approved. Trusted, and in its own container.

In: /approved (those files, their fingerprints already compared), /rules (checks, and the row counts that were approved); all read-only.
Out: /result/result.json. It writes no other file, so the approved files are also the ones that are kept.
"""
import json
from pathlib import Path

import great_expectations as gx
from cleaning import spark_session
from pyspark.sql import functions as F

context, totals = json.loads(Path("/rules/context.json").read_text()), json.loads(Path("/rules/totals.json").read_text())
checks = context["checks"]["datasets"]
MOST_SET_ASIDE = 0.5  # with more than half the rows gone, the file itself is the problem
results: list[dict] = []

E = gx.expectations
spark = spark_session()
source = gx.get_context(mode="ephemeral").data_sources.add_spark(name="clean")
frames = {d: spark.read.csv(f"/approved/{d}.clean.csv", header=True, multiLine=True, escape='"').cache() for d in context["datasets"]}


def expect(dataset: str, df, suite: dict, label: str = "") -> None:
    batch = (source.add_dataframe_asset(name=dataset + label).add_batch_definition_whole_dataframe("all")
             .get_batch(batch_parameters={"dataframe": df}))
    for check, expectation in suite.items():
        r = batch.validate(expectation, result_format="BASIC")
        error = (r.exception_info or {}).get("raised_exception")
        results.append({"check": f"{dataset}.{check}", "passed": bool(r.success and not error), "unexpected": int(r.result.get("unexpected_count") or 0),
                        "evaluated": int(r.result.get("element_count") or 0), "by": "great_expectations"})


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

Path("/result/result.json").write_text(json.dumps({"checks": results}))
