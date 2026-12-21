"""Trusted GX validation run in its own container: reads the output read-only plus the frozen rules."""
import json
from pathlib import Path

import great_expectations as gx
from pyspark.sql import SparkSession

rules = json.loads(Path("/rules/rules.json").read_text())
spark = (
    SparkSession.builder.master("local[1]")
    .config("spark.ui.enabled", "false")
    .config("spark.local.dir", "/tmp/spark")
    .getOrCreate()
)
df = spark.read.parquet("/out/customers.parquet")
batch = (
    gx.get_context(mode="ephemeral")
    .data_sources.add_spark(name="spark")
    .add_dataframe_asset(name="customers")
    .add_batch_definition_whole_dataframe("all")
    .get_batch(batch_parameters={"dataframe": df})
)
age = rules["age"]
result = batch.validate(
    gx.expectations.ExpectColumnValuesToBeBetween(column="age", min_value=age["min"], max_value=age["max"])
)
print(json.dumps({"gx_success": result.success, "unexpected_count": result.result["unexpected_count"]}))
spark.stop()
