"""The cleaning operations a generated script may use. Runs inside the sandbox, on PySpark.

Every row keeps its line number and its original values from start to finish. A row is never deleted: it is
either kept, or marked with the first reason it was set aside. The output is /out/<dataset>/{kept,removed}.
"""
import json
import re

from pyspark.sql import DataFrame, SparkSession, Window, functions as F

ROW, WHY = "source_row", "_why"
WHY_FIELDS = ("reason", "check", "rule", "proposed")
# Characters nobody can see, and spaces that aren't the ordinary one: what a copy from a website, a PDF or a spreadsheet leaves behind.
SPACES, UNSEEN = r"[\p{Z}\s\x1c-\x1f\x85]", r"\p{Cf}"
# How a date may be written: the shape it must have, and Spark's pattern for reading it. One M or D stands for one or two digits.
DATE_FORMATS = {
    "YYYY/MM/DD": (r"^\d{4}/\d{2}/\d{2}$", "yyyy/MM/dd"),
    "DD Mon YYYY": (r"^\d{1,2} [A-Za-z]{3} \d{4}$", "d MMM yyyy"),
    "Mon DD, YYYY": (r"^[A-Za-z]{3} \d{1,2}, \d{4}$", "MMM d, yyyy"),
    "DD/MM/YYYY": (r"^\d{2}/\d{2}/\d{4}$", "dd/MM/yyyy"),
    "MM/DD/YYYY": (r"^\d{2}/\d{2}/\d{4}$", "MM/dd/yyyy"),
    "DD-MM-YYYY": (r"^\d{2}-\d{2}-\d{4}$", "dd-MM-yyyy"),
    "MM-DD-YYYY": (r"^\d{2}-\d{2}-\d{4}$", "MM-dd-yyyy"),
    "YYYY/M/D": (r"^\d{4}/\d{1,2}/\d{1,2}$", "yyyy/M/d"),
    "YYYY-M-D": (r"^\d{4}-\d{1,2}-\d{1,2}$", "yyyy-M-d"),
    "YYYYMMDD": (r"^\d{8}$", "yyyyMMdd"),
    "DD-Mon-YYYY": (r"^\d{1,2}-[A-Za-z]{3}-\d{4}$", "d-MMM-yyyy"),
    "DD Month YYYY": (r"^\d{1,2} [A-Za-z]{4,9} \d{4}$", "d MMMM yyyy"),
    "Month DD, YYYY": (r"^[A-Za-z]{4,9} \d{1,2}, \d{4}$", "MMMM d, yyyy"),
    "YYYY-MM-DD hh:mm": (r"^\d{4}-\d{2}-\d{2}[ T][0-2]\d:[0-5]\d(:[0-5]\d([.]\d{1,9})?)?Z?$", "yyyy-MM-dd"),
    "D/M/YYYY": (r"^\d{1,2}/\d{1,2}/\d{4}$", "d/M/yyyy"),
    "M/D/YYYY": (r"^\d{1,2}/\d{1,2}/\d{4}$", "M/d/yyyy"),
    "D.M.YYYY": (r"^\d{1,2}[.]\d{1,2}[.]\d{4}$", "d.M.yyyy"),
    "M.D.YYYY": (r"^\d{1,2}[.]\d{1,2}[.]\d{4}$", "M.d.yyyy"),
    "D-M-YYYY": (r"^\d{1,2}-\d{1,2}-\d{4}$", "d-M-yyyy"),
    "M-D-YYYY": (r"^\d{1,2}-\d{1,2}-\d{4}$", "M-d-yyyy"),
}
TWO_WAYS = re.compile(r"[DM]{1,2}[/.-][DM]{1,2}[/.-]YYYY")  # only a person can say whether the day or the month is first


# How a number may be written: with these separators, one currency or none. Everything but the digits, the sign and the decimals is dropped.
SIGN = "([£$€₹¥]|USD|EUR|GBP|CHF|INR|NPR|JPY|AUD|CAD)"
GAPS = "( [0-9]{3})+|(['\u2019][0-9]{3})+"  # 1 234 and 1'234 mean the same in both styles
NUMBERS = {
    "1,234.50": rf"^-?{SIGN}? ?([0-9]{{1,3}}((,[0-9]{{3}})+|{GAPS})|[0-9]+)([.][0-9]+)? ?{SIGN}?$",
    "1.234,50": rf"^-?{SIGN}? ?([0-9]{{1,3}}(([.][0-9]{{3}})+|{GAPS})|[0-9]+)(,[0-9]+)? ?{SIGN}?$",
}
WHOLE = r"^([0-9]{1,9})([.]0+)? ?((years?|yrs?)( old)?)?$"  # 45.0, 45 years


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


def date_in(column, name: str) -> F.Column:
    """The date a text stands for in this format, or null: also when its shape is right and the day doesn't exist."""
    c, (shape, pattern) = F.col(column), DATE_FORMATS[name]
    return F.when(c.rlike(shape), F.try_to_date(F.substring(c, 1, 10) if name.endswith("hh:mm") else c, pattern))


def parts_of(column) -> tuple[F.Column, F.Column]:
    """The first two numbers of a date such as 3/4/2020."""
    return tuple(F.regexp_extract(F.col(column), r"^(\d+)\D(\d+)", n).try_cast("int") for n in (1, 2))


def tidied(column) -> F.Column:
    return F.nullif(F.trim(F.regexp_replace(F.regexp_replace(F.col(column), UNSEEN, ""), SPACES, " ")), F.lit(""))


def loose_id(pattern: str) -> tuple[str, str]:
    """The letters an id starts with, and how it may be written: c00012, C-00012, C 00012."""
    letters, digits = re.fullmatch(r"\^([A-Z]+)(\[0-9\]\{\d+,\})\$", pattern).groups()
    return letters, f"^(?i:{letters})[ _.-]?({digits})$"


def read_number(column, style: str) -> F.Column:
    """The number a text stands for in this style, or null."""
    c = F.col(column)
    bare = F.regexp_replace(c, f"{SIGN}|[ '\u2019]", "")
    bare = F.regexp_replace(bare, ",", "") if style == "1,234.50" else F.translate(F.regexp_replace(bare, "[.]", ""), ",", ".")
    return F.when(c.rlike(NUMBERS[style]), bare)


def ids_in(column, pattern: str) -> F.Column:
    """Every id of this form that stands on its own in the text."""
    return F.regexp_extract_all(F.col(column), F.lit(f"(?<![A-Za-z0-9])({pattern.strip('^$')})(?![A-Za-z0-9])"), 1)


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
        self.taken: dict[str, list[str]] = {}  # for a table made by read_job.py: the columns that were taken from it

    def load(self, dataset: str) -> None:
        df = read_csv(self.spark, f"{self.source}/{dataset}.csv")
        columns = [c for c in df.columns if c != ROW]
        if columns[:2] == ["line", "at"]:
            columns, self.taken[dataset] = columns[2:], []
            df = df.select(ROW, F.struct(*columns).alias("_original"))
        else:
            df = df.withColumn("_original", F.struct(*columns))
        self.frames[dataset] = df.withColumn(WHY, F.lit(None).cast(f"struct<{','.join(f'{f}:string' for f in WHY_FIELDS)}>"))

    def _mark(self, dataset: str, where, reason: str, check: str, rule: str, proposed=None, drop=()) -> None:
        why = F.struct(F.lit(reason).alias("reason"), F.lit(check).alias("check"), F.lit(rule).alias("rule"),
                       (F.lit(None).cast("string") if proposed is None else proposed).alias("proposed"))
        df = self.frames[dataset]
        self.frames[dataset] = df.withColumn(WHY, F.when(F.col(WHY).isNull() & where, why).otherwise(F.col(WHY))).drop(*drop)

    # ---------- Where a column comes from ----------
    def _take(self, dataset: str, column: str, value) -> None:
        self.frames[dataset] = self.frames[dataset].withColumn(column, F.nullif(F.trim(value), F.lit("")))
        self.taken[dataset].append(column)

    def take_column(self, dataset: str, column: str, source: str, rule: str) -> None:
        self._take(dataset, column, F.col(f"_original.{source}"))

    def split_column(self, dataset: str, column: str, source: str, separator: str, part: int, rule: str) -> None:
        """One side of a text with exactly one separator. Any other text stays whole, so a check catches it."""
        c = F.col(f"_original.{source}")
        halves = F.split(c, re.escape(separator), -1)
        self._take(dataset, column, F.when(F.size(halves) == 2, halves[part - 1]).otherwise(c))

    def join_columns(self, dataset: str, column: str, sources: list, separator: str, rule: str) -> None:
        """The filled ones, one after the other. Joined by "-" they are parts of a date, so 3 is written 03."""
        parts = [F.col(f"_original.{s}") for s in sources]
        self._take(dataset, column, F.concat_ws(separator, *[F.when(c.rlike("^[0-9]$"), F.concat(F.lit("0"), c)).otherwise(c) for c in parts] if separator == "-" else parts))

    def fill_constant(self, dataset: str, column: str, value: str, rule: str) -> None:
        self._take(dataset, column, F.lit(value))

    def set_aside_unread(self, dataset: str, rule: str) -> None:
        """A row that nobody can put into columns without guessing (uneven.py). Its columns are empty, and the audit writes its whole text beside it."""
        self._mark(dataset, F.col("_original.note") == "unclear", "unread", f"{dataset}.unread", rule)

    # ---------- What a value means ----------
    def _rewrite(self, dataset: str, column: str, value) -> None:
        self.frames[dataset] = self.frames[dataset].withColumn(column, F.coalesce(value, F.col(column)))

    def read_numbers(self, dataset: str, column: str, style: str, rule: str) -> None:
        self._rewrite(dataset, column, read_number(column, style))

    def read_whole(self, dataset: str, column: str, rule: str) -> None:
        self._rewrite(dataset, column, F.when(F.col(column).rlike(WHOLE), F.regexp_extract(column, WHOLE, 1)))

    def tidy_id(self, dataset: str, column: str, pattern: str, rule: str) -> None:
        letters, loose = loose_id(pattern)
        self._rewrite(dataset, column, F.when(F.col(column).rlike(loose), F.concat(F.lit(letters), F.regexp_extract(column, loose, 1))))

    def tidy_text(self, dataset: str, column: str, rule: str) -> None:
        self.frames[dataset] = self.frames[dataset].withColumn(column, tidied(column))

    def convert_unit(self, dataset: str, column: str, factor: int, rule: str) -> None:
        """Multiplies exactly, without the rounding of floating point. A text that isn't a number stays, so a check catches it."""
        exact = (F.col(column).cast("decimal(28,10)") * F.lit(factor)).cast("decimal(38,10)").cast("string")
        self._rewrite(dataset, column, F.when(F.col(column).rlike(r"^-?[0-9]{1,12}(\.[0-9]+)?$"), F.regexp_replace(exact, r"\.?0+$", "")))

    def take_id(self, dataset: str, column: str, pattern: str, rule: str) -> None:
        """The id out of the text around it, if the text holds exactly one."""
        found = ids_in(column, pattern)
        self._rewrite(dataset, column, F.when(F.size(found) == 1, found[0]))

    def drop_duplicates(self, dataset: str, rule: str) -> None:
        """Every column identical: keep the first, and record which row it repeats."""
        df = self.frames[dataset]
        columns = self.taken.get(dataset) or [f"_original.{c}" for c in df.schema["_original"].dataType.names]
        same = Window.partitionBy(*columns).orderBy(ROW)
        self.frames[dataset] = df.withColumn("_first", F.first(ROW).over(same))
        self._mark(dataset, F.col("_first") != F.col(ROW), "exact_duplicate", f"{dataset}.duplicate_row", rule,
                   F.concat(F.lit("same as row "), F.col("_first")), ["_first"])

    def drop_same_after_cleaning(self, dataset: str, rule: str) -> None:
        """One record that was written in two ways: every column is identical now. Keep the first of those nothing is wrong with."""
        df = self.frames[dataset]
        columns = self.taken.get(dataset) or df.schema["_original"].dataType.names
        self.frames[dataset] = df.withColumn("_first", F.min(F.when(F.col(WHY).isNull(), F.col(ROW))).over(Window.partitionBy(*columns)))
        self._mark(dataset, F.col("_first") != F.col(ROW), "same_after_cleaning", f"{dataset}.duplicate_row", rule,
                   F.concat(F.lit("same as row "), F.col("_first")), ["_first"])

    def map_values(self, dataset: str, column: str, values: list, becomes: str, rule: str) -> None:
        self.frames[dataset] = self.frames[dataset].withColumn(
            column, F.when(F.col(column).isin(values), F.lit(becomes)).otherwise(F.col(column)))

    def parse_dates(self, dataset: str, column: str, formats: list, rule: str, sure: bool = False) -> None:
        """Rewrites a date as YYYY-MM-DD. One that could be read two ways (03/04/2020) is left as it is, unless a person said which way is right."""
        c, parsed = F.col(column), []
        for name in formats:
            read = date_in(column, name)
            if not sure and TWO_WAYS.fullmatch(name):
                first, second = parts_of(column)
                read = F.when((first > 12) | (second > 12) | (first == second), read)
            parsed.append(F.date_format(read, "yyyy-MM-dd"))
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
            write(df.where(F.col(WHY).isNull()).select(ROW, *(self.taken.get(dataset) or columns)), "kept")
            write(df.where(F.col(WHY).isNotNull()).select(ROW, *[F.col(f"_original.{c}") for c in columns], f"{WHY}.*"), "removed")
        with open(f"{self.out}/done.json", "w") as f:
            json.dump({"datasets": list(self.frames)}, f)
        self.spark.stop()
