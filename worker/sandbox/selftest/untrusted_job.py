"""Stands in for agent-generated cleaning code. Probes the sandbox walls, then does real Spark work."""
import json
import os
import socket
from pathlib import Path


def blocked(action) -> bool:
    try:
        action()
        return False
    except Exception:
        return True


def connect_out():
    socket.create_connection(("1.1.1.1", 443), timeout=3)


def resolve_dns():
    socket.getaddrinfo("example.com", 443)


report = {
    "uid": os.getuid(),
    "network_blocked": blocked(connect_out),
    "dns_blocked": blocked(resolve_dns),
    "input_readonly": blocked(lambda: Path("/in/new.txt").write_text("x")),
    "rootfs_readonly": blocked(lambda: Path("/opt/evil.txt").write_text("x")),
    "rules_absent": not Path("/rules").exists(),
    "docker_socket_absent": not Path("/var/run/docker.sock").exists(),
    "env_keys": sorted(os.environ),
}

from pyspark.sql import SparkSession, functions as F  # noqa: E402

spark = (
    SparkSession.builder.master("local[2]")
    .config("spark.ui.enabled", "false")
    .config("spark.driver.memory", "1g")
    .config("spark.local.dir", "/tmp/spark")
    .getOrCreate()
)
df = spark.read.option("header", True).csv("/in/customers.csv")
clean = df.withColumn("age", F.col("age").cast("int")).withColumn("region", F.initcap(F.trim("region")))
clean.write.mode("overwrite").parquet("/out/customers.parquet")
report["rows_in"] = df.count()
report["rows_out"] = spark.read.parquet("/out/customers.parquet").count()
spark.stop()

peak = Path("/sys/fs/cgroup/memory.peak")
report["cgroup_memory_peak_mb"] = round(int(peak.read_text()) / 2**20) if peak.exists() else None
Path("/out/report.json").write_text(json.dumps(report))
print(json.dumps(report))
