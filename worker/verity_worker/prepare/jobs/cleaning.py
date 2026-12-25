"""The cleaning operations a generated script may use. Runs inside the sandbox, on PySpark.

Every row keeps its line number and its original values from start to finish. A row is never deleted: it is
either kept, or marked with the first reason it was set aside. The output is /out/<dataset>/{kept,removed}.
"""
import json

from pyspark.sql import DataFrame, SparkSession, Window, functions as F

ROW, WHY = "source_row", "_why"
WHY_FIELDS = ("reason", "check", "rule", "proposed")
# How a date may be written: the shape it must have, and Spark's pattern for reading it.
DATE_FORMATS = {
    "YYYY/MM/DD": (r"^\d{4}/\d{2}/\d{2}$", "yyyy/MM/dd"),
    "DD Mon YYYY": (r"^\d{1,2} [A-Za-z]{3} \d{4}$", "d MMM yyyy"),
    "Mon DD, YYYY": (r"^[A-Za-z]{3} \d{1,2}, \d{4}$", "MMM d, yyyy"),
    "DD/MM/YYYY": (r"^\d{2}/\d{2}/\d{4}$", "dd/MM/yyyy"),
    "MM/DD/YYYY": (r"^\d{2}/\d{2}/\d{4}$", "MM/dd/yyyy"),
    "DD-MM-YYYY": (r"^\d{2}-\d{2}-\d{4}$", "dd-MM-yyyy"),
    "MM-DD-YYYY": (r"^\d{2}-\d{2}-\d{4}$", "MM-dd-yyyy"),
}


def spark_session() -> SparkSession:
    return (SparkSession.builder.master("local[2]").config("spark.driver.memory", "1200m")
            .config("spark.sql.shuffle.partitions", "4").config("spark.sql.ansi.enabled", "false")
            # Spark keeps up to 1024 idle threads in these pools, and the sandbox allows 512 processes and threads in all.
            .config("spark.sql.shuffleExchange.maxThreadThreshold", "8").config("spark.sql.resultQueryStage.maxThreadThreshold", "8")
            .config("spark.sql.broadcastExchange.maxThreadThreshold", "8")
            .config("spark.log.level", "ERROR").getOrCreate())


def read_csv(spark: SparkSession, path: str) -> DataFrame:
    """Every value as text, trimmed; blank means missing. source_row counts data rows from 1."""
    # multiLine keeps the file in one partition, which is what makes the row numbers match the file.
    df = spark.read.csv(path, header=True, multiLine=True, escape='"')
    df = df.toDF(*[c.lstrip("\ufeff").strip('"') for c in df.columns])
    df = df.withColumn(ROW, F.monotonically_increasing_id() + 1)
    return df.select(ROW, *[F.nullif(F.trim(F.col(c)), F.lit("")).alias(c) for c in df.columns if c != ROW])


def as_date(column) -> F.Column:
    c = F.col(column) if isinstance(column, str) else column
    return F.when(c.rlike(r"^\d{4}-\d{2}-\d{2}$"), F.try_to_date(c, "yyyy-MM-dd"))


def problem(column: str, check: str, spec: dict) -> F.Column:
    """True where a value breaks one fixed check. Missing values only ever break "missing"."""
    c = F.col(column)
    if check == "missing":
        return c.isNull()
    if check == "bad_format":
        bad = {"id": lambda: ~c.rlike(spec.get("pattern", "")), "date": lambda: as_date(c).isNull(),
               "integer": lambda: ~c.rlike(r"^-?\d{1,9}$"), "number": lambda: ~c.rlike(r"^-?\d{1,12}(\.\d+)?$")}[spec["kind"]]()
        return c.isNotNull() & bad
    if check == "out_of_range":
        n = c.try_cast("double")
        return F.coalesce((n < spec["min"]) | (n > spec.get("max", float("inf"))), F.lit(False))
    if check == "unknown_category":
        return c.isNotNull() & ~c.isin(spec["values"])
    raise ValueError(check)


class Job:
    """Datasets are handled in dependency order, and each rule sees the result of the rules before it."""

    def __init__(self, source: str = "/in", out: str = "/out"):
        self.spark, self.source, self.out, self.frames = spark_session(), source, out, {}

    def load(self, dataset: str) -> None:
        df = read_csv(self.spark, f"{self.source}/{dataset}.csv")
        columns = [c for c in df.columns if c != ROW]
        df = df.withColumn("_original", F.struct(*columns))
        self.frames[dataset] = df.withColumn(WHY, F.lit(None).cast(f"struct<{','.join(f'{f}:string' for f in WHY_FIELDS)}>"))

    def _mark(self, dataset: str, where, reason: str, check: str, rule: str, proposed=None, drop=()) -> None:
        why = F.struct(F.lit(reason).alias("reason"), F.lit(check).alias("check"), F.lit(rule).alias("rule"),
                       (F.lit(None).cast("string") if proposed is None else proposed).alias("proposed"))
        df = self.frames[dataset]
        self.frames[dataset] = df.withColumn(WHY, F.when(F.col(WHY).isNull() & where, why).otherwise(F.col(WHY))).drop(*drop)

    def drop_duplicates(self, dataset: str, rule: str) -> None:
        """Every column identical: keep the first, and record which row it repeats."""
        df = self.frames[dataset]
        same = Window.partitionBy(*[F.col(f"_original.{c}") for c in df.schema["_original"].dataType.names]).orderBy(ROW)
        self.frames[dataset] = df.withColumn("_first", F.first(ROW).over(same))
        self._mark(dataset, F.col("_first") != F.col(ROW), "exact_duplicate", f"{dataset}.duplicate_row", rule,
                   F.concat(F.lit("same as row "), F.col("_first")), ["_first"])

    def map_values(self, dataset: str, column: str, values: list, becomes: str, rule: str) -> None:
        self.frames[dataset] = self.frames[dataset].withColumn(
            column, F.when(F.col(column).isin(values), F.lit(becomes)).otherwise(F.col(column)))

    def parse_dates(self, dataset: str, column: str, formats: list, rule: str, sure: bool = False) -> None:
        """Rewrites a date as YYYY-MM-DD. One that could be read two ways (03/04/2020) is left as it is, unless a person said which way is right."""
        c, parsed = F.col(column), []
        for name in formats:
            shape, pattern = DATE_FORMATS[name]
            ok = c.rlike(shape)
            if not sure and name[:2] in ("DD", "MM") and name[2] in "/-":
                first, second = F.substring(c, 1, 2), F.substring(c, 4, 2)
                ok = ok & ((first > "12") | (second > "12") | (first == second))
            parsed.append(F.when(ok, F.date_format(F.try_to_date(c, pattern), "yyyy-MM-dd")))
        self.frames[dataset] = self.frames[dataset].withColumn(column, F.coalesce(*parsed, c))

    def set_aside(self, dataset: str, column: str, check: str, spec: dict, rule: str, suggestions: dict | None = None) -> None:
        proposed = F.create_map(*[F.lit(x) for pair in suggestions.items() for x in pair])[F.col(column)] if suggestions else None
        self._mark(dataset, problem(column, check, spec), check, f"{dataset}.{column}.{check}", rule, proposed)

    def set_aside_conflicting_ids(self, dataset: str, column: str, rule: str) -> None:
        """The same id with different details: nobody can tell which row is right, so all of them go."""
        df = self.frames[dataset]
        self.frames[dataset] = df.withColumn("_n", F.count(F.when(F.col(WHY).isNull(), 1)).over(Window.partitionBy(column)))
        self._mark(dataset, F.col("_n") > 1, "duplicate_id", f"{dataset}.{column}.duplicate_id", rule, drop=["_n"])

    def set_aside_wrong_order(self, dataset: str, first: str, second: str, rule: str) -> None:
        self._mark(dataset, F.coalesce(as_date(second) < as_date(first), F.lit(False)), "wrong_order", f"{dataset}.{second}.wrong_order", rule)

    def set_aside_unmatched(self, dataset: str, column: str, parent: str, parent_id: str, rule: str, dates: list | None = None) -> None:
        """The parent row doesn't exist, was itself set aside, or (for dates) starts after this row happened."""
        up = self.frames[parent]
        up = up.groupBy(F.col(parent_id).alias("_id")).agg(
            F.max(F.col(WHY).isNull()).alias("_kept"),
            F.max(F.when(F.col(WHY).isNull(), F.col(dates[1]) if dates else None)).alias("_from"))
        joined = self.frames[dataset].join(up, F.col(column) == F.col("_id"), "left")
        self.frames[dataset] = joined.withColumn("_found", F.col("_kept").isNotNull())
        self._mark(dataset, ~F.col("_found"), "orphan", f"{dataset}.{column}.orphan", rule)
        self._mark(dataset, F.col("_found") & ~F.col("_kept"), "parent_set_aside", f"{dataset}.{column}.orphan", rule)
        if dates:
            self._mark(dataset, F.coalesce(as_date(dates[0]) < as_date("_from"), F.lit(False)),
                       "before_parent", f"{dataset}.{dates[0]}.before_parent", rule)
        self.frames[dataset] = self.frames[dataset].drop("_id", "_kept", "_from", "_found").cache()

    def finish(self) -> None:
        for dataset, df in self.frames.items():
            columns = df.schema["_original"].dataType.names
            write = lambda part, name: (part.repartition(1).sortWithinPartitions(ROW).write.mode("overwrite")
                                        .csv(f"{self.out}/{dataset}/{name}", header=True, escape='"', emptyValue="", nullValue=""))
            write(df.where(F.col(WHY).isNull()).select(ROW, *columns), "kept")
            write(df.where(F.col(WHY).isNotNull()).select(ROW, *[F.col(f"_original.{c}") for c in columns], f"{WHY}.*"), "removed")
        with open(f"{self.out}/done.json", "w") as f:
            json.dump({"datasets": list(self.frames)}, f)
        self.spark.stop()
