"""Phase 0 compatibility check: PySpark 4.1.4 and GX Core 1.25.0 work together."""
import great_expectations as gx


def _validate_age(df):
    context = gx.get_context(mode="ephemeral")
    batch = (
        context.data_sources.add_spark(name="spark")
        .add_dataframe_asset(name="customers")
        .add_batch_definition_whole_dataframe("all")
        .get_batch(batch_parameters={"dataframe": df})
    )
    return batch.validate(gx.expectations.ExpectColumnValuesToBeBetween(column="age", min_value=0, max_value=120))


def test_gx_flags_bad_age(spark):
    df = spark.createDataFrame([(1, 34), (2, 250), (3, 61)], ["id", "age"])
    result = _validate_age(df)
    assert result.success is False
    assert result.result["unexpected_count"] == 1


def test_gx_passes_clean_ages(spark):
    df = spark.createDataFrame([(1, 34), (2, 61)], ["id", "age"])
    assert _validate_age(df).success is True


def test_spark_transformation_and_action(spark):
    df = spark.createDataFrame([("kathmandu",), ("Kathmandu ",), ("pokhara",)], ["region"])
    from pyspark.sql import functions as F

    cleaned = df.select(F.initcap(F.trim("region")).alias("region")).distinct()
    assert sorted(r.region for r in cleaned.collect()) == ["Kathmandu", "Pokhara"]
