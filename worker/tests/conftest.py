import json
import os
import subprocess
import sys
from pathlib import Path
from types import SimpleNamespace

import pytest

WANTED = (Path(__file__).parents[1] / ".python-version").read_text().strip()
if "{}.{}".format(*sys.version_info) != WANTED:
    pytest.exit(f"these tests need Python {WANTED}, as the workers' images have, and this is {sys.version.split()[0]}. Run: uv run --project worker pytest", returncode=2)
os.environ["PYSPARK_PYTHON"] = sys.executable  # or Spark starts its helpers with the first python3 it finds, which can be another version

if not os.environ.get("VERITY_TEST_DB", "127.0.0.1:").startswith("127.0.0.1:"):
    pytest.exit("VERITY_TEST_DB must be on this computer: these tests write as the superuser", returncode=2)


def stays_together(item) -> str:
    """The tests that start Docker take almost all the time, so each can go to another part, except those that look at the same Spark run. The rest stays with its file."""
    file = item.nodeid.split("::")[0]
    if not any("Docker" in m.kwargs.get("reason", "") for m in item.iter_markers("skipif")):
        return file
    for run in ("result", "finished", "cleaned"):  # fixtures. One that is missing here only costs time: each part makes its own
        if run in item.fixturenames:
            return f"{file}::{run} {getattr(item, 'callspec', SimpleNamespace(params={})).params.get(run, '')}".strip()
    return item.nodeid


def share_out(groups, of: int) -> dict[str, int]:
    """The longest first, each to the part with the least work so far. seconds.json only makes the parts even: a test that isn't in it still runs."""
    seconds = json.loads((Path(__file__).parent / "seconds.json").read_text(encoding="utf-8"))
    work, parts = [0] * of, {}
    for key, needs in sorted(((g, seconds.get(g, 1)) for g in set(groups)), key=lambda g: (-g[1], g[0])):
        parts[key] = work.index(min(work))
        work[parts[key]] += needs
    return parts


def pytest_collection_modifyitems(config, items):
    """VERITY_PART=0/10 runs the first of ten parts. Every test is in exactly one of them. GitHub runs all parts at the same time."""
    if not (part := os.environ.get("VERITY_PART")):
        return
    mine, of = map(int, part.split("/"))
    assert 0 <= mine < of, part
    parts = share_out(map(stays_together, items), of)
    others = [i for i in items if parts[stays_together(i)] != mine]
    items[:] = [i for i in items if parts[stays_together(i)] == mine]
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
