"""Tests for the data generator. Run: uv run --project worker pytest data_gen

They use the public test seed "1234", never the private production seed, and write only to
pytest's temporary folders, so no test can read, overwrite or copy the real answer key.
Assertion messages name only ids and columns, never key values.
"""
from __future__ import annotations

import csv
import hashlib
import json
import secrets
from collections import Counter
from datetime import date, datetime
from pathlib import Path

import pytest

from generate import PLAN, REGIONS, REPO, TODAY, generate, production_seed

TEST_SEED = "1234"
REAL_KEY = Path("~/verity-eval").expanduser()
FORMATS = ["%d %b %Y", "%b %d, %Y", "%Y/%m/%d", "%d/%m/%Y"]
ID = {"customers": "customer_id", "policies": "policy_id", "claims": "claim_id"}


def read(path: Path) -> list[dict]:
    with path.open(newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def iso(text: str) -> date | None:
    try:
        return date.fromisoformat(text) if len(text) == 10 and text[4] == "-" else None
    except ValueError:
        return None


def parse_any(text: str) -> date | None:
    for fmt in FORMATS:
        try:
            return datetime.strptime(text, fmt).date()
        except ValueError:
            pass
    return None


def _real_key_stat() -> list[tuple[str, int, int]]:
    """Size and modification time only: the real key's contents are never read."""
    if not REAL_KEY.is_dir():
        return []
    return sorted((f.name, f.stat().st_size, f.stat().st_mtime_ns) for f in REAL_KEY.iterdir())


@pytest.fixture(autouse=True, scope="module")
def isolate_from_production(tmp_path_factory):
    """Point every setting at throwaway values, then prove the real key was not touched."""
    before = _real_key_stat()
    patch = pytest.MonkeyPatch()
    patch.setenv("VERITY_EVAL_DIR", str(tmp_path_factory.mktemp("not-the-real-key")))
    patch.setenv("VERITY_DATA_SEED", "0" * 64)
    yield
    patch.undo()
    assert _real_key_stat() == before


@pytest.fixture(scope="module")
def run(tmp_path_factory):
    out, key = tmp_path_factory.mktemp("out"), tmp_path_factory.mktemp("key")
    manifest = generate(TEST_SEED, 5000, out, key)
    files = {n: read(out / f"{n}.csv") for n in ID}
    return out, key, manifest, files, read(key / "planted_errors.csv")


def test_same_seed_same_bytes_and_fingerprints(run, tmp_path):
    out, _, manifest, _, _ = run
    for name, info in manifest["files"].items():  # the manifest fingerprints the files actually written
        assert hashlib.sha256((out / name).read_bytes()).hexdigest() == info["sha256"]
    again = generate(TEST_SEED, 5000, tmp_path / "out", tmp_path / "key")
    assert again["files"] == manifest["files"]
    assert generate("7", 5000, tmp_path / "o7", tmp_path / "k7")["files"] != manifest["files"]
    assert "seed" not in json.loads((run[1] / "manifest.json").read_text())


def test_size_headers_and_shape(run):
    out, _, manifest, files, _ = run
    assert (out / "customers.csv").read_text().splitlines()[0] == "customer_id,age,gender,region,join_date"
    assert (out / "policies.csv").read_text().splitlines()[0] == "policy_id,customer_id,type,premium,start_date,end_date"
    assert (out / "claims.csv").read_text().splitlines()[0] == "claim_id,policy_id,claim_date,amount,status"
    assert len({r["customer_id"] for r in files["customers"]}) == 5000
    assert all(info["bytes"] < 50_000_000 for info in manifest["files"].values())
    assert len(files["policies"]) > 5000 and len(files["claims"]) > 1000


def test_answer_key_counts_match_plan(run):
    *_, key = run
    counts = Counter((k["file"].removesuffix(".csv"), k["error_type"]) for k in key)
    assert counts == Counter({(f, kind): n for f, plan in PLAN.items() for kind, n in plan.items()})
    assert sum(counts.values()) == 745


def test_every_planted_error_is_in_the_files(run):
    _, _, _, files, key = run
    for k in key:
        name = k["file"].removesuffix(".csv")
        matches = [r for r in files[name] if r[ID[name]] == k["row_id"]]
        if k["error_type"] == "duplicate_row":
            assert len(matches) == 2 and matches[0] == matches[1], k["row_id"]
        else:
            assert len(matches) == 1 and matches[0][k["column"]] == k["planted_value"], (k["row_id"], k["column"])


def test_rows_outside_the_key_are_clean(run):
    """No unplanned errors anywhere, so 'errors found' can be scored exactly against the key."""
    _, _, _, files, key = run
    flagged = {(k["file"].removesuffix(".csv"), k["row_id"]) for k in key if k["error_type"] != "duplicate_row"}
    duplicated = {(k["file"].removesuffix(".csv"), k["row_id"]) for k in key if k["error_type"] == "duplicate_row"}
    for name, rows in files.items():  # every id appears once, except the planted duplicates (twice)
        for row_id, n in Counter(r[ID[name]] for r in rows).items():
            assert n == (2 if (name, row_id) in duplicated else 1), row_id

    # The true dates, even where the file holds a messy version, come from parsing (never from the key).
    joined = {r["customer_id"]: parse_any(r["join_date"]) or iso(r["join_date"]) for r in files["customers"]}
    policies = {r["policy_id"]: r for r in files["policies"]}
    for r in files["customers"]:
        if ("customers", r["customer_id"]) in flagged:
            continue
        assert 18 <= int(r["age"]) <= 85 and r["gender"] in {"female", "male", "other"}, r["customer_id"]
        assert r["region"] in REGIONS and iso(r["join_date"]) <= TODAY, r["customer_id"]
    for r in files["policies"]:
        if ("policies", r["policy_id"]) in flagged:
            continue
        start, end = iso(r["start_date"]), iso(r["end_date"])
        assert r["customer_id"] in joined and r["type"] in {"health", "motor", "home", "life"}, r["policy_id"]
        assert float(r["premium"]) > 0 and start and end and start < end, r["policy_id"]
        if joined[r["customer_id"]]:
            assert start >= joined[r["customer_id"]], r["policy_id"]
    for r in files["claims"]:
        if ("claims", r["claim_id"]) in flagged:
            continue
        policy = policies[r["policy_id"]]
        start = iso(policy["start_date"]) or parse_any(policy["start_date"])
        claimed = iso(r["claim_date"])
        assert claimed and start <= claimed <= TODAY, r["claim_id"]
        if iso(policy["end_date"]):
            assert claimed <= iso(policy["end_date"]), r["claim_id"]
        assert float(r["amount"]) > 0 and r["status"] in {"paid", "approved", "pending", "rejected"}, r["claim_id"]


def test_planted_values_really_are_wrong(run):
    _, _, _, files, key = run
    customers = {r["customer_id"] for r in files["customers"]}
    policies = {r["policy_id"]: r for r in files["policies"]}
    for k in key:
        value, kind = k["planted_value"], k["error_type"]
        if kind == "age_out_of_range":
            assert not 0 <= int(value) <= 120
        elif kind == "missing_value":
            assert value == "" and k["true_value"] != ""
        elif kind == "inconsistent_region":
            assert value not in REGIONS and k["true_value"] in REGIONS
        elif kind == "mixed_date_format":
            assert not iso(value) and parse_any(value).isoformat() == k["true_value"], k["row_id"]
        elif kind == "negative_amount":
            assert float(value) < 0
        elif kind == "orphan_id":
            assert value not in customers and value not in policies
        elif kind == "claim_before_policy_start":  # checked against the policy file, not the key
            policy = policies[[r for r in files["claims"] if r["claim_id"] == k["row_id"]][0]["policy_id"]]
            start = iso(policy["start_date"]) or parse_any(policy["start_date"])
            assert iso(value) < start, k["row_id"]


def test_answer_key_is_private(run):
    _, key, *_ = run
    assert key.stat().st_mode & 0o777 == 0o700
    for f in key.iterdir():
        assert f.stat().st_mode & 0o777 == 0o600, f.name


def test_refuses_key_inside_repo_data_folder_or_via_symlink(tmp_path):
    with pytest.raises(SystemExit):
        generate(TEST_SEED, 10, tmp_path / "out", REPO / "eval")
    with pytest.raises(SystemExit):  # inside the data folder the sandbox will read
        generate(TEST_SEED, 10, tmp_path / "out", tmp_path / "out" / "key")
    link = tmp_path / "innocent-looking-link"
    link.symlink_to(REPO, target_is_directory=True)
    with pytest.raises(SystemExit):
        generate(TEST_SEED, 10, tmp_path / "out", link / "eval")
    assert not (REPO / "eval").exists()


def test_production_requires_a_strong_private_seed(tmp_path, monkeypatch):
    monkeypatch.delenv("VERITY_DATA_SEED", raising=False)
    env_file = tmp_path / ".env"
    env_file.write_text("")
    with pytest.raises(SystemExit):  # missing: no silent fallback
        production_seed(env_file)
    for weak in ("42", "1234", "z" * 64, "ab" * 16):  # known, not hex, or under 256 bits
        env_file.write_text(f"VERITY_DATA_SEED={weak}\n")
        with pytest.raises(SystemExit):
            production_seed(env_file)
    strong = secrets.token_hex(32)
    env_file.write_text(f"VERITY_DATA_SEED={strong}\n")
    assert production_seed(env_file) == strong


def test_score_counts_by_kind_and_reveals_no_row(run, tmp_path, capsys, monkeypatch):
    """A made-up result over the test data: everything broken is set aside, except one region that slipped through."""
    import score

    out, key, manifest, *_ = run
    slipped = next(k for k in read(key / "planted_errors.csv") if k["error_type"] == "inconsistent_region")
    broken = {(k["file"], k["row_id"]) for k in read(key / "planted_errors.csv") if k["error_type"] != "duplicate_row"} - {(slipped["file"], slipped["row_id"])}
    for name, id_column in score.ID_COLUMN.items():
        rows, seen = read(out / f"{name}.csv"), set()
        with (tmp_path / f"{name}.clean.csv").open("w", newline="") as c, (tmp_path / f"{name}.set_aside.csv").open("w", newline="") as a:
            clean, aside = csv.DictWriter(c, list(rows[0])), csv.DictWriter(a, [*rows[0], "reason"])
            clean.writeheader(), aside.writeheader()
            for r in rows:
                if tuple(r.values()) in seen:
                    aside.writerow({**r, "reason": "exact_duplicate"})
                elif (f"{name}.csv", r[id_column]) in broken:
                    aside.writerow({**r, "reason": "missing"})
                else:
                    clean.writerow(r)
                seen.add(tuple(r.values()))
    inputs = {n[:-4]: f["sha256"] for n, f in manifest["files"].items()}
    (tmp_path / "report.json").write_text(json.dumps({"report": {"provenance": {"inputs": inputs}}}))

    totals = score.score(tmp_path, key)
    assert totals["inconsistent_region"] == {"missed": 1, "set aside, could be corrected": 149}
    assert totals["age_out_of_range"] == {"set aside": 25}
    assert totals["duplicate_row"] == {"removed": 70, "missed": 0}

    monkeypatch.setattr("sys.argv", ["score.py", str(tmp_path), "--answer-key-dir", str(key)])
    score.main()
    printed = capsys.readouterr().out
    for k in read(key / "planted_errors.csv"):
        assert k["row_id"] not in printed and (len(k["true_value"]) < 4 or k["true_value"] not in printed)

    (tmp_path / "report.json").write_text(json.dumps({"report": {"provenance": {"inputs": {**inputs, "claims": "0" * 64}}}}))
    with pytest.raises(SystemExit, match="wasn't made from"):
        score.score(tmp_path, key)
