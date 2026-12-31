"""Measures the raw files. Trusted code, but it runs in the sandbox too, because it reads untrusted CSVs.

In: /in/<dataset>.csv, /rules/context.json {checks, datasets, as_of, shape}. Out: /out/profile.json.
The same files always give the same profile: no sampling, no clock, no random numbers.
"""
import json
from functools import reduce
from operator import or_
from pathlib import Path

from cleaning import DATE_FORMATS, NUMBERS, ROW, SIGN, TWO_WAYS, WHOLE, WHY, Job, as_date, ids_in, loose_id, parts_of, problem, read_csv, read_number, spark_session, tidied
from pyspark.sql import functions as F

context = json.loads(Path("/rules/context.json").read_text())
specs = {d: context["checks"]["datasets"][d] for d in context["datasets"]}
spark = spark_session()
shaped = Job()  # an unfamiliar file is measured as its columns will be used, with the same operations that clean it later
for d, steps in context.get("shape", {}).items():
    shaped.load(d)
    for op, args, extra in steps:
        getattr(shaped, op)(*args, **extra)
frames = {d: (shaped.frames[d].where(F.col(WHY).isNull()).select(ROW, *specs[d]["columns"]) if d in shaped.frames else read_csv(spark, f"/in/{d}.csv")).cache() for d in specs}
MOST_VALUES = 50
WIDER = {"YYYY/M/D": "YYYY/MM/DD", "D/M/YYYY": "DD/MM/YYYY", "M/D/YYYY": "MM/DD/YYYY", "D-M-YYYY": "DD-MM-YYYY", "M-D-YYYY": "MM-DD-YYYY"}  # the first reads all that the second reads
NOTHING = r"(?i)^(n/?a|null|none|nil|nan|unknown|tbc|tbd|-+|[?]+|[.]+)$"  # how people write that there is nothing


def counted(df, conditions: dict) -> dict:
    return df.agg(*[F.count(F.when(c, 1)).alias(k) for k, c in conditions.items()]).first().asDict() if conditions else {}


def profile_column(df, column: str, spec: dict) -> dict:
    c = F.col(column)
    checks = ["missing"] + {"category": ["unknown_category"], "id": ["bad_format"], "date": ["bad_format"]}.get(spec["kind"], ["bad_format", "out_of_range"])
    looks = {"integer": c.rlike(r"^-?\d+$"), "number": c.rlike(r"^-?\d+\.\d+$"), "date": as_date(c).isNotNull()}
    found = counted(df, {**{f"check:{k}": problem(column, k, spec) for k in checks}, **{f"type:{k}": v for k, v in looks.items()}, "filled": c.isNotNull()})
    types = {k[5:]: v for k, v in found.items() if k.startswith("type:")}
    types["text"] = found["filled"] - sum(types.values())
    rows = df.count()
    out = {"expected": spec["kind"], "detected": max(types, key=types.get) if found["filled"] else "empty",
           "missing": found["check:missing"], "missing_percent": round(100 * found["check:missing"] / rows, 2),
           "distinct": df.agg(F.count_distinct(c)).first()[0],
           "problems": {k[6:]: v for k, v in found.items() if k.startswith("check:") and v}}

    if spec["kind"] != "category" and (nothing := counted(df, {"n": c.rlike(NOTHING)})["n"]):
        out["placeholders"] = nothing  # only told: these rows are set aside either way
    shape = F.regexp_replace(F.regexp_replace(F.regexp_replace(c, "[0-9]", "9"), "[A-Z]", "A"), "[a-z]", "a")
    if "bad_format" in out["problems"]:  # what no step can read: a wish for a new one, told by its form and never turned into code
        reads = {"date": lambda: [c.rlike(p) for p, _ in DATE_FORMATS.values()], "number": lambda: [c.rlike(p) for p in NUMBERS.values()], "integer": lambda: [c.rlike(WHOLE)],
                 "id": lambda: [F.size(ids_in(column, spec["pattern"])) == 1, c.rlike(loose_id(spec["pattern"])[1])]}[spec["kind"]]()
        unread = df.where(problem(column, "bad_format", spec) & ~c.rlike(NOTHING)).where(~reduce(or_, reads)).groupBy(shape.alias("shape")).count().orderBy(F.desc("count"), "shape").limit(5).collect()
        if unread:
            out["unread"] = [{"shape": r["shape"][:40], "count": r["count"]} for r in unread]
    if spec["kind"] == "integer" and "bad_format" in out["problems"] and (whole := counted(df, {"n": problem(column, "bad_format", spec) & c.rlike(WHOLE)})["n"]):
        out["whole"] = whole
    if spec["kind"] in ("integer", "number"):
        n = c.try_cast("double")
        s = df.agg(F.min(n), F.max(n), F.avg(n), *[F.percentile(n, F.lit(q)) for q in (0.25, 0.5, 0.75)]).first()
        if s[0] is not None:
            low, high, mean, q1, median, q3 = [round(x, 2) for x in s]
            out["numbers"] = {"min": low, "p25": q1, "median": median, "p75": q3, "max": high, "mean": mean}
        if spec["kind"] == "number" and "bad_format" in out["problems"]:
            bad = problem(column, "bad_format", spec)
            point, comma = [bad & c.rlike(NUMBERS[style]) for style in NUMBERS]
            one, other = [read_number(column, style) for style in NUMBERS]
            written = counted(df, {"point_only": point & ~comma, "comma_only": comma & ~point, "either": point & comma & (one != other), "same": point & comma & (one == other)})
            signs = df.where(point | comma).select(F.regexp_extract(c, SIGN, 0).alias("s")).where("s != ''").distinct().orderBy("s").limit(4).collect()
            if any(written.values()):
                out["written"] = {**written, "signs": [r["s"] for r in signs]}
    elif spec["kind"] == "id" and "bad_format" in out["problems"]:
        if inside := counted(df, {"n": problem(column, "bad_format", spec) & (F.size(ids_in(column, spec["pattern"])) == 1)})["n"]:
            out["inside"] = inside
        if loose := counted(df, {"n": problem(column, "bad_format", spec) & c.rlike(loose_id(spec["pattern"])[1])})["n"]:
            out["loose"] = loose
    elif spec["kind"] == "category":
        counts = df.where(c.isNotNull()).groupBy(c.alias("v")).count().orderBy(F.desc("count"), "v").limit(MOST_VALUES).collect()
        out["values"] = [{"value": r["v"][:80], "count": r["count"]} for r in counts]
    elif spec["kind"] == "date":
        real = as_date(c)
        first, last = df.agg(F.min(real), F.max(real)).first()
        out["earliest"], out["latest"] = str(first) if first else None, str(last) if last else None
        a, b = F.substring(c, 1, 2), F.substring(c, 4, 2)
        shapes = (df.where(problem(column, "bad_format", spec)).groupBy(shape.alias("shape"))
                  .agg(F.count("*").alias("count"), F.count(F.when(a > "12", 1)).alias("first_over_12"), F.count(F.when(b > "12", 1)).alias("second_over_12"))
                  .orderBy(F.desc("count"), "shape").limit(20).collect())
        out["other_shapes"] = [{"shape": r["shape"][:40], "count": r["count"],
                                **({"first_over_12": r["first_over_12"], "second_over_12": r["second_over_12"]}
                                   if r["shape"] in ("99/99/9999", "99-99-9999") else {})} for r in shapes]
        readable = counted(df, {f: c.rlike(p) & ~c.rlike(r"^\d{4}-\d{2}-\d{2}$") for f, (p, _) in DATE_FORMATS.items()})
        for wide, narrow in WIDER.items():  # one way of writing is offered once: the wide one only if some dates need it
            readable[narrow if readable[wide] > readable[narrow] else wide] = 0
        out["readable"] = {k: v for k, v in readable.items() if v}
        one, two = parts_of(column)
        if ways := {f: c.rlike(DATE_FORMATS[f][0]) for f in out["readable"] if TWO_WAYS.fullmatch(f) and f.startswith("D") and f not in WIDER.values()}:
            sides = counted(df, {f"{n}{f}": ok & (part > 12) for f, ok in ways.items() for n, part in enumerate((one, two))})
            out["ways"] = {f: [sides[f"0{f}"], sides[f"1{f}"]] for f in ways}  # how many can only have the day first, and how many only the month
    return out


def far_out(df, amount: str, kind: str, spec: dict) -> int:
    """Amounts more than 3 quartile ranges away from others of the same policy type: a life claim isn't a motor claim."""
    n = F.col(amount).try_cast("double")
    valid = df.where(n.isNotNull() & ~problem(amount, "out_of_range", spec)).select(F.col(kind).alias("kind"), n.alias("n"))
    q = valid.groupBy("kind").agg(F.percentile("n", F.lit(0.25)).alias("q1"), F.percentile("n", F.lit(0.75)).alias("q3"))
    return valid.join(q, "kind").where((F.col("n") < F.expr("q1 - 3 * (q3 - q1)")) | (F.col("n") > F.expr("q3 + 3 * (q3 - q1)"))).count()


profile, suspicious = {}, []
raw, untidy = frames, {d: counted(df, {c: ~F.col(c).eqNullSafe(tidied(c)) for c in df.columns if c != ROW}) for d, df in frames.items()}
frames = {d: df.select(ROW, *[(tidied(c) if untidy[d][c] else F.col(c)).alias(c) for c in df.columns if c != ROW]).cache() for d, df in raw.items()}  # as every later step will see it
for d, spec in specs.items():
    df = frames[d]
    columns = [c for c in df.columns if c != ROW]
    rows, unique = df.count(), raw[d].select(*columns).distinct().count()
    ids = df.select(*columns).distinct().where(F.col(spec["id"]).isNotNull()).groupBy(spec["id"]).count().where("count > 1").count()
    out = profile[d] = {"rows": rows, "columns": {c: profile_column(df, c, s) for c, s in spec["columns"].items()},
                        "duplicate_rows": rows - unique, "conflicting_ids": ids, "relationships": {}}
    for c, n in untidy[d].items():
        if n:
            out["columns"][c]["untidy"] = n
    if "order" in spec:
        a, b = spec["order"]
        out["relationships"][f"{d}.{b}.wrong_order"] = df.where(as_date(b) < as_date(a)).count()

    parent = spec.get("parent")
    if parent and parent["dataset"] in frames:
        up = frames[parent["dataset"]].dropDuplicates([parent["column"]])
        pairs = df.alias("a").join(up.alias("b"), F.col(f"a.{parent['column']}") == F.col(f"b.{parent['column']}"), "left")
        out["relationships"][f"{d}.{parent['column']}.orphan"] = pairs.where(F.col(f"a.{parent['column']}").isNotNull() & F.col(f"b.{ROW}").isNull()).count()
        if "not_before_parent" in spec:
            mine, theirs = spec["not_before_parent"]
            out["relationships"][f"{d}.{mine}.before_parent"] = pairs.where(as_date(F.col(f"a.{mine}")) < as_date(F.col(f"b.{theirs}"))).count()
        # Odd, but possibly right: reported to the reviewer and never changed.
        odd = {"policies": ("policy starts before the customer joined", "start_date", "join_date", False),
               "claims": ("claim is dated after the policy ended", "claim_date", "end_date", True)}[d]
        a, b = as_date(F.col(f"a.{odd[1]}")), as_date(F.col(f"b.{odd[2]}"))
        suspicious.append({"dataset": d, "column": odd[1], "what": odd[0], "count": pairs.where(a > b if odd[3] else a < b).count()})
        if d == "claims":
            typed = df.join(up.select(parent["column"], "type"), parent["column"])
            suspicious.append({"dataset": d, "column": "amount", "what": "unusually far from other claims of the same policy type",
                               "count": far_out(typed, "amount", "type", spec["columns"]["amount"])})
    if d == "policies":
        suspicious.append({"dataset": d, "column": "premium", "what": "unusually far from other premiums of the same policy type",
                           "count": far_out(df, "premium", "type", spec["columns"]["premium"])})
    for c in spec["columns"]:
        if c in ("join_date", "claim_date"):
            suspicious.append({"dataset": d, "column": c, "what": "later than the day the batch was finished",
                               "count": df.where(as_date(c) > F.lit(context["as_of"]).cast("date")).count()})

Path("/out/profile.json").write_text(json.dumps({"version": 1, "datasets": profile, "suspicious": [s for s in suspicious if s["count"]]}, indent=1))
spark.stop()
