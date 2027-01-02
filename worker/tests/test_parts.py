import json
import os
import subprocess
import sys
from pathlib import Path
from types import SimpleNamespace

from conftest import pytest_collection_modifyitems, share_out


def test_every_test_is_in_exactly_one_part_and_shared_ones_stay_together(monkeypatch):
    docker = SimpleNamespace(kwargs={"reason": "needs Docker and an image"})
    def item(name, marks=(), fixtures=()):
        return SimpleNamespace(nodeid=name, iter_markers=lambda _: marks, fixturenames=fixtures)
    everything = [item("db.py::a"), item("db.py::b"), *(item(f"spark.py::{i}", [docker]) for i in range(7)), item("spark.py::x", [docker], ["result"]), item("spark.py::y", [docker], ["result"])]
    config = SimpleNamespace(hook=SimpleNamespace(pytest_deselected=lambda items: None))
    parts = []
    for part in range(3):
        monkeypatch.setenv("VERITY_PART", f"{part}/3")
        pytest_collection_modifyitems(config, mine := [*everything])
        parts.append([i.nodeid for i in mine])
    assert sorted(sum(parts, [])) == sorted(i.nodeid for i in everything)
    for one, other in (("db.py::a", "db.py::b"), ("spark.py::x", "spark.py::y")):
        assert all((one in p) == (other in p) for p in parts)
    assert min(map(len, parts)) >= 3


def test_the_measured_tests_are_shared_out_evenly():
    seconds = json.loads((Path(__file__).parent / "seconds.json").read_text(encoding="utf-8"))
    parts = share_out([*seconds, "new.py"], 10)
    work = [sum(seconds.get(key, 1) for key, at in parts.items() if at == part) for part in range(10)]
    assert parts.keys() == {*seconds, "new.py"} and max(work) < 1.2 * min(work)


def test_a_part_with_a_skipped_test_fails():
    def run(**part):
        env = {k: v for k, v in os.environ.items() if k not in ("VERITY_TEST_DB", "VERITY_PART")} | part
        return subprocess.run([sys.executable, "-m", "pytest", "-q", "tests/test_hold.py"], cwd=Path(__file__).parents[1], env=env, capture_output=True, text=True)
    alone, on_github = run(), run(VERITY_PART="0/1")  # both without a database, so everything in this file is skipped
    assert "skipped" in alone.stdout and "skipped" in on_github.stdout
    assert (alone.returncode, on_github.returncode) == (0, 1)
