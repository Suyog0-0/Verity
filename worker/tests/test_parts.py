from types import SimpleNamespace

from conftest import pytest_collection_modifyitems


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
