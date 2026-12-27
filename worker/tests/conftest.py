import os
import subprocess
import sys

import pytest

if not os.environ.get("VERITY_TEST_DB", "127.0.0.1:").startswith("127.0.0.1:"):
    pytest.exit("VERITY_TEST_DB must be on this computer: these tests write as the superuser", returncode=2)


def _ensure_java21() -> None:
    # Spark 4.1 needs Java 17/21; on this Mac the default `java` is 23, so point at 21.
    if os.environ.get("JAVA_HOME") or sys.platform != "darwin":
        return
    home = subprocess.run(["/usr/libexec/java_home", "-v", "21"], capture_output=True, text=True)
    if home.returncode == 0:
        os.environ["JAVA_HOME"] = home.stdout.strip()


@pytest.fixture(scope="session")
def spark():
    _ensure_java21()
    from pyspark.sql import SparkSession

    session = (
        SparkSession.builder.master("local[1]")
        .appName("verity-tests")
        .config("spark.ui.enabled", "false")
        .config("spark.driver.memory", "512m")
        .getOrCreate()
    )
    yield session
    session.stop()
