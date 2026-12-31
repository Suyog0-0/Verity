import os
import subprocess
import sys
from pathlib import Path

import pytest

WANTED = (Path(__file__).parents[1] / ".python-version").read_text().strip()
if "{}.{}".format(*sys.version_info) != WANTED:
    pytest.exit(f"these tests need Python {WANTED}, as the workers' images have, and this is {sys.version.split()[0]}. Run: uv run --project worker pytest", returncode=2)
os.environ["PYSPARK_PYTHON"] = sys.executable  # or Spark starts its helpers with the first python3 it finds, which can be another version

if not os.environ.get("VERITY_TEST_DB", "127.0.0.1:").startswith("127.0.0.1:"):
    pytest.exit("VERITY_TEST_DB must be on this computer: these tests write as the superuser", returncode=2)


def stays_together(item) -> str:
    """The tests that start Docker take almost all the time and need nothing from each other, so each can go to another part. The rest stays with its file."""
    alone = any("Docker" in m.kwargs.get("reason", "") for m in item.iter_markers("skipif")) and "result" not in item.fixturenames
    return item.nodeid if alone else item.nodeid.split("::")[0]


def pytest_collection_modifyitems(config, items):
    """VERITY_PART=0/5 runs the first of five parts. Every test is in exactly one of them. GitHub runs all parts at the same time."""
    if not (part := os.environ.get("VERITY_PART")):
        return
    mine, of = map(int, part.split("/"))
    assert 0 <= mine < of, part
    groups = {key: at for at, key in enumerate(dict.fromkeys(map(stays_together, items)))}
    others = [i for i in items if groups[stays_together(i)] % of != mine]
    items[:] = [i for i in items if groups[stays_together(i)] % of == mine]
    config.hook.pytest_deselected(items=others)


def pytest_sessionfinish(session):
    """GitHub has everything a test needs. If one is skipped there, something is missing, and the part must not look fine."""
    if os.environ.get("VERITY_PART") and session.exitstatus == 0 and session.config.pluginmanager.get_plugin("terminalreporter").stats.get("skipped"):
        session.exitstatus = 1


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
