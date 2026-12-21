"""Generate Verity's invented insurance data, with errors planted on purpose.

Writes customers.csv, policies.csv and claims.csv to --out (default data/, which Git ignores)
and the answer key (the list of planted errors) to VERITY_EVAL_DIR, which must be outside the repo.

The seed is private: VERITY_DATA_SEED in .env (64+ hex characters). The same seed always gives
byte-identical files; without the seed, the public code can't recreate them or the answer key.

Run from the repo root:  uv run --project worker python data_gen/generate.py
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import hmac
import json
import os
import random
import re
from datetime import date, timedelta
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
TODAY = date(2026, 6, 30)  # a fixed "today", so the output never depends on the clock

REGIONS = ["North", "South", "East", "West", "Central"]
REGION_VARIANTS = {  # messy spellings a real system collects over the years
    "North": ["north", "NORTH", "Northern", "N."],
    "South": ["south", "SOUTH", "Southern", "S."],
    "East": ["east", "EAST", "Eastern", "E."],
    "West": ["west", "WEST", "Western", "W."],
    "Central": ["central", "CENTRAL", "Centre", "Mid"],
}
GENDERS = (["female", "male", "other"], [49, 49, 2])
# type: (premium min, premium max, claim min, claim max, policy length in years)
POLICY_TYPES = {
    "health": (300, 2500, 100, 15000, 1),
    "motor": (250, 1800, 200, 25000, 1),
    "home": (150, 1200, 300, 40000, 1),
    "life": (100, 1500, 5000, 250000, 10),
}
STATUSES = (["paid", "approved", "pending", "rejected"], [50, 15, 20, 15])
OTHER_DATE_FORMATS = ["%d %b %Y", "%b %d, %Y", "%Y/%m/%d", "%d/%m/%Y"]

# How many errors of each kind to plant in each file. Each row gets at most one error.
PLAN = {
    "customers": {"age_out_of_range": 25, "missing_value": 40, "inconsistent_region": 150,
                  "mixed_date_format": 120, "duplicate_row": 30},
    "policies": {"orphan_id": 30, "missing_value": 30, "negative_amount": 15,
                 "mixed_date_format": 80, "duplicate_row": 20},
    "claims": {"negative_amount": 30, "claim_before_policy_start": 40, "orphan_id": 25,
               "missing_value": 30, "mixed_date_format": 60, "duplicate_row": 20},
}
COLUMNS = {
    "customers": ["customer_id", "age", "gender", "region", "join_date"],
    "policies": ["policy_id", "customer_id", "type", "premium", "start_date", "end_date"],
    "claims": ["claim_id", "policy_id", "claim_date", "amount", "status"],
}
ID_COLUMN = {"customers": "customer_id", "policies": "policy_id", "claims": "claim_id"}
MISSABLE = {  # columns that can be blanked
    "customers": ["age", "gender", "region", "join_date"],
    "policies": ["type", "premium", "end_date"],
    "claims": ["amount", "status", "claim_date"],
}
DATE_COLUMN = {"customers": "join_date", "policies": "start_date", "claims": "claim_date"}
AMOUNT_COLUMN = {"policies": "premium", "claims": "amount"}
PARENT = {"policies": ("customer_id", "C"), "claims": ("policy_id", "P")}


class SecretRandom(random.Random):
    """Deterministic, cryptographically strong random numbers: HMAC-SHA256 in counter mode, keyed by the seed.

    Python's normal random.Random (Mersenne Twister) is not cryptographically secure: with enough
    output, its internal state can be rebuilt and every later choice predicted. Since the agent sees
    the CSVs, that could reveal which rows were broken. Here, each block of random bits is
    HMAC(key, counter), which can't be reversed to the key or predicted without it.
    Python's docs: a subclass overrides random(), seed(), getstate(), setstate(), and may add
    getrandbits(), which randint(), choice() and shuffle() then use.
    """

    def __init__(self, seed: str) -> None:
        self._key = hashlib.sha256(b"verity-data-v1:" + seed.encode()).digest()
        self._counter = 0
        self._buffer = b""
        super().__init__()

    def seed(self, a=None, version=2) -> None:  # the key is fixed in __init__; re-seeding is not supported
        if hasattr(self, "_key") and a is not None:
            raise TypeError("SecretRandom is seeded once, in its constructor")

    def _bytes(self, n: int) -> bytes:
        while len(self._buffer) < n:
            self._buffer += hmac.new(self._key, self._counter.to_bytes(8, "big"), hashlib.sha256).digest()
            self._counter += 1
        out, self._buffer = self._buffer[:n], self._buffer[n:]
        return out

    def getrandbits(self, k: int) -> int:
        if k < 0:
            raise ValueError("number of bits must be non-negative")
        n = (k + 7) // 8
        return int.from_bytes(self._bytes(n), "big") >> (n * 8 - k) if k else 0

    def random(self) -> float:
        return self.getrandbits(53) / (1 << 53)  # 53 bits = a float's full precision, in [0, 1)

    def getstate(self):
        raise NotImplementedError("state is secret")

    def setstate(self, state):
        raise NotImplementedError("state is secret")


def random_date(rng: random.Random, low: date, high: date) -> date:
    return low + timedelta(days=rng.randint(0, (high - low).days))


def make_clean(rng: random.Random, n_customers: int) -> dict[str, list[dict]]:
    """Correct data first. Errors are added afterwards, so we always know the true value."""
    customers, policies, claims = [], [], []
    for c in range(1, n_customers + 1):
        joined = random_date(rng, date(2015, 1, 1), date(2025, 6, 30))
        customers.append({
            "customer_id": f"C{c:05d}", "age": rng.randint(18, 85),
            "gender": rng.choices(*GENDERS)[0], "region": rng.choice(REGIONS), "join_date": joined,
        })
        for _ in range(rng.choices([1, 2, 3], [55, 30, 15])[0]):
            kind = rng.choice(list(POLICY_TYPES))
            p_min, p_max, c_min, c_max, years = POLICY_TYPES[kind]
            start = random_date(rng, joined, date(2025, 12, 31))
            end = start + timedelta(days=365 * years)
            policy_id = f"P{len(policies) + 1:06d}"
            policies.append({
                "policy_id": policy_id, "customer_id": f"C{c:05d}", "type": kind,
                "premium": round(rng.uniform(p_min, p_max), 2), "start_date": start, "end_date": end,
            })
            for _ in range(rng.choices([0, 1, 2, 3], [60, 25, 10, 5])[0]):
                claims.append({
                    "claim_id": f"CL{len(claims) + 1:06d}", "policy_id": policy_id,
                    "claim_date": random_date(rng, start, min(end, TODAY)),
                    "amount": round(rng.uniform(c_min, c_max), 2), "status": rng.choices(*STATUSES)[0],
                })
    return {"customers": customers, "policies": policies, "claims": claims}


def as_text(value) -> str:
    if value is None:
        return ""
    if isinstance(value, date):
        return value.isoformat()
    if isinstance(value, float):
        return f"{value:.2f}"
    return str(value)


def other_format(rng: random.Random, day: date) -> str:
    fmt = rng.choice(OTHER_DATE_FORMATS)
    if fmt == "%d/%m/%Y" and day.day <= 12:  # 03/04/2020 could be March or April: keep it unambiguous
        fmt = "%d %b %Y"
    return day.strftime(fmt)


def plant(rng: random.Random, name: str, rows: list[dict], policy_start: dict[str, date],
          parent_count: int) -> tuple[list[dict], list[dict]]:
    """Corrupt some rows in place, add duplicates, and return (rows, answer-key entries)."""
    key: list[dict] = []
    free = list(range(len(rows)))  # rows without an error yet
    rng.shuffle(free)
    for kind, count in PLAN[name].items():
        if kind == "duplicate_row":
            continue
        for i in [free.pop() for _ in range(count)]:
            row = rows[i]
            if kind == "age_out_of_range":
                column, planted = "age", rng.choice([250, 150, 999, -3])
            elif kind == "missing_value":
                column, planted = rng.choice(MISSABLE[name]), None
            elif kind == "inconsistent_region":
                column = "region"
                planted = rng.choice(REGION_VARIANTS[row["region"]])
            elif kind == "mixed_date_format":
                column = DATE_COLUMN[name]
                planted = other_format(rng, row[column])
            elif kind == "negative_amount":
                column = AMOUNT_COLUMN[name]
                planted = -row[column]
            elif kind == "orphan_id":
                column, prefix = PARENT[name]
                width = 5 if prefix == "C" else 6
                planted = f"{prefix}{rng.randint(parent_count + 1, 10 ** width - 1):0{width}d}"
            elif kind == "claim_before_policy_start":
                column = "claim_date"
                planted = policy_start[row["policy_id"]] - timedelta(days=rng.randint(1, 365))
            else:
                raise ValueError(f"unknown error kind {kind}")
            key.append({"file": f"{name}.csv", "row_id": row[ID_COLUMN[name]], "column": column,
                        "error_type": kind, "planted_value": as_text(planted),
                        "true_value": as_text(row[column])})
            row[column] = planted
    out = list(rows)
    for i in [free.pop() for _ in range(PLAN[name]["duplicate_row"])]:  # exact copies of clean rows
        out.insert(rng.randint(0, len(out)), dict(rows[i]))
        key.append({"file": f"{name}.csv", "row_id": rows[i][ID_COLUMN[name]], "column": "*",
                    "error_type": "duplicate_row", "planted_value": "", "true_value": ""})
    return out, key


def inside(path: Path, folder: Path) -> bool:
    return path == folder or folder in path.parents


def safe_key_dir(key_dir: Path, out_dir: Path) -> Path:
    """resolve() follows symlinks, so a link that points into the repo is caught too."""
    key_dir = key_dir.expanduser().resolve()
    if inside(key_dir, REPO.resolve()):
        raise SystemExit(f"Refusing to write the answer key inside the repository: {key_dir}")
    if inside(key_dir, out_dir.expanduser().resolve()):  # the data folder is what the sandbox will read
        raise SystemExit(f"Refusing to write the answer key inside the data folder: {key_dir}")
    return key_dir


def private_file(path: Path):
    """Open for writing with permissions 600 from the first byte (also fixes an older, looser file)."""
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    os.fchmod(fd, 0o600)
    return open(fd, "w", newline="", encoding="utf-8")


def generate(seed: str | int, n_customers: int, out_dir: Path, key_dir: Path) -> dict:
    key_dir = safe_key_dir(key_dir, out_dir)
    rng = SecretRandom(str(seed))
    data = make_clean(rng, n_customers)
    policy_start = {p["policy_id"]: p["start_date"] for p in data["policies"]}
    # orphan ids are numbered above the highest real parent id, so they match nothing
    parent_count = {"policies": len(data["customers"]), "claims": len(data["policies"])}

    out_dir.mkdir(parents=True, exist_ok=True)
    key_dir.mkdir(parents=True, exist_ok=True, mode=0o700)
    key_dir.chmod(0o700)  # mkdir's mode only applies when the folder is new
    answer_key, manifest = [], {"customers": n_customers, "files": {}}  # never the seed
    for name in ("customers", "policies", "claims"):
        rows, key = plant(rng, name, data[name], policy_start, parent_count.get(name, 0))
        answer_key += key
        path = out_dir / f"{name}.csv"
        with path.open("w", newline="", encoding="utf-8") as f:
            writer = csv.writer(f)
            writer.writerow(COLUMNS[name])
            writer.writerows([as_text(r[c]) for c in COLUMNS[name]] for r in rows)
        manifest["files"][path.name] = {"rows": len(rows), "bytes": path.stat().st_size,
                                        "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}

    with private_file(key_dir / "planted_errors.csv") as f:
        writer = csv.DictWriter(f, fieldnames=list(answer_key[0]))
        writer.writeheader()
        writer.writerows(answer_key)
    manifest["planted"] = {name: dict(plan) for name, plan in PLAN.items()}
    with private_file(key_dir / "manifest.json") as f:
        f.write(json.dumps(manifest, indent=2) + "\n")
    return manifest


SEED_PATTERN = re.compile(r"[0-9a-f]{64,}")  # at least 256 bits, as lowercase hex


def setting(name: str, env_file: Path) -> str | None:
    from dotenv import dotenv_values

    return os.environ.get(name) or dotenv_values(env_file).get(name)


def production_seed(env_file: Path = REPO / ".env") -> str:
    """The private seed, or stop. There is deliberately no fallback seed."""
    seed = (setting("VERITY_DATA_SEED", env_file) or "").strip()
    if not SEED_PATTERN.fullmatch(seed):
        raise SystemExit(
            "VERITY_DATA_SEED is missing or too weak: it must be at least 64 lowercase hex characters "
            "(256 bits). Create one with: python3 -c 'import secrets; print(secrets.token_hex(32))' "
            "and put it only in your local .env."
        )
    return seed


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--customers", type=int, default=5000)
    parser.add_argument("--out", type=Path, default=REPO / "data")
    parser.add_argument("--answer-key-dir", type=Path, default=None)
    args = parser.parse_args()
    key_dir = args.answer_key_dir or Path(setting("VERITY_EVAL_DIR", REPO / ".env") or "~/verity-eval")
    manifest = generate(production_seed(), args.customers, args.out, key_dir)
    for name, info in manifest["files"].items():
        print(f"{name}: {info['rows']} rows, {info['bytes'] / 1e6:.2f} MB")
    print(f"answer key: {sum(sum(p.values()) for p in manifest['planted'].values())} planted errors (kept outside the repo)")


if __name__ == "__main__":
    main()
