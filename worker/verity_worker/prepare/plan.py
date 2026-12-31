"""Cleaning rules: how a plan is made, checked, frozen and turned into code.

Spellings and date formats a person approved for exact files run first, then a person's answers (questions.py). Everything else is
a fixed system rule. A value that nothing can safely correct is set aside for a person, never guessed. No plan runs before a person
approved that exact version: the engine checks it, and the database checks it again.

No model is asked: what is found in a file never leaves for one. `evidence` and `review` describe and judge
suggestions, and nothing calls them while AI is turned off for preparation.
"""
from __future__ import annotations

import ast
import hashlib
import json
import re
from collections import Counter
from pathlib import Path
from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field

RULES = Path(__file__).parents[2] / "rules"
CHECKS = json.loads((RULES / "checks.json").read_text())
REGISTRY = json.loads((RULES / "operations.json").read_text())
OPERATIONS = REGISTRY["operations"]  # every cleaning step there is; one that isn't in that file can't be in a plan
# Each list is for the exact uploads in its scope, never a general rule. A scope with empty ids matches nothing.
APPROVED, APPROVED_V2, APPROVED_V3 = (json.loads((RULES / f"approved_mappings{v}.json").read_text()) for v in ("", "_v2", "_v3"))
MIN_CONFIDENCE = 0.8
MAX_REPAIRS = 2  # of one plan; each is a new version that needs its own approval
Dataset = Literal["customers", "policies", "claims"]
DateFormat = Literal["YYYY/MM/DD", "DD Mon YYYY", "Mon DD, YYYY", "DD/MM/YYYY", "MM/DD/YYYY", "DD-MM-YYYY", "MM-DD-YYYY",
                     "YYYY/M/D", "YYYY-M-D", "YYYYMMDD", "DD-Mon-YYYY", "DD Month YYYY", "Month DD, YYYY", "YYYY-MM-DD hh:mm", "D/M/YYYY", "M/D/YYYY", "D.M.YYYY", "M.D.YYYY", "D-M-YYYY", "M-D-YYYY"]


def digest(value) -> str:
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


# ---------- What the model replies ----------
class ValueGroup(BaseModel):
    dataset: Dataset
    column: str
    becomes: str
    values: list[str] = Field(max_length=50)
    confidence: float = Field(ge=0, le=1)
    reason: str = Field(max_length=200)


class DateColumn(BaseModel):
    dataset: Dataset
    column: str
    formats: list[DateFormat] = Field(max_length=7)
    confidence: float = Field(ge=0, le=1)
    reason: str = Field(max_length=200)


class Proposal(BaseModel):
    """Both lists are required, though they may be empty: a small model leaves out whatever is optional."""
    values: list[ValueGroup] = Field(max_length=40)
    dates: list[DateColumn] = Field(max_length=10)


# ---------- What goes into a frozen plan ----------
class Rule(BaseModel):
    model_config = ConfigDict(extra="forbid", frozen=True)
    id: str
    origin: Literal["system", "model", "approved", "person"]
    dataset: Dataset
    column: str | None = None
    op: Literal[*OPERATIONS]
    category: str  # the kind of error it answers
    detects: str
    does: str
    reason: str
    confidence: float
    severity: Literal["low", "medium", "high"]  # medium: a person should look at this one first
    expected: int  # how many values or rows the profile says it will touch
    reversible: bool = True  # originals are always kept, so every rule can be undone
    loses: str | None = None  # what the cleaned value no longer says, for the person who approves it
    quarantines: bool
    validated_by: str  # the check that must pass afterwards
    values: list[str] | None = None
    becomes: str | None = None
    formats: list[DateFormat] | None = None
    sure: bool | None = None  # a person said which way round these dates are, so 03/04/2020 may be read too
    check: str | None = None
    sources: list[Annotated[str, Field(pattern="^c[1-9][0-9]?$")]] | None = None  # columns of the table read_job.py made, never a name from the file
    separator: Literal["", "/", "|", ";", ",", "-", " "] | None = None
    part: Literal[1, 2] | None = None
    value: str | None = None
    factor: Literal[2, 4, 12] | None = None
    style: Literal["1,234.50", "1.234,50"] | None = None
    suggestions: dict[str, str] | None = None


class Refused(BaseModel):
    dataset: str
    column: str
    proposal: str
    why: str
    suggests: dict[str, str] = {}  # shown to the reviewer next to the rows that were set aside


# ---------- What a person approved ----------
def approved(batch: str, revision: int, files: list[dict], profile: dict) -> tuple[list[Rule], dict | None]:
    """The approved rules for these exact uploads, and which list they came from. Any difference means none."""
    given = {(f["dataset"], f["uploadId"], f["sha256"]) for f in files}
    for source in (APPROVED, APPROVED_V2, APPROVED_V3):
        scope = source["scope"]
        if source is APPROVED:  # version 1 covers one column of one file
            uploads, spellings, dates = {scope["dataset"]: scope}, {scope["dataset"]: {source["column"]: source["becomes"]}}, {}
        else:
            uploads, spellings, dates = scope["uploads"], source["spellings"], source["dates"]
        if (batch, revision) == (scope["batch"], scope["revision"]) and {(d, u["upload"], u["sha256"]) for d, u in uploads.items()} <= given:
            return listed(source, spellings, dates, profile), {"id": source["id"], "version": source["version"], "sha256": digest(source)}
    return [], None


def listed(source: dict, spellings: dict, dates: dict, profile: dict) -> list[Rule]:
    rules, name = [], f"approved list {source['id']} v{source['version']}"
    for d, column, becomes, values in ((d, c, b, v) for d, columns in spellings.items() for c, groups in columns.items() for b, v in groups.items()):
        found = {v["value"]: v["count"] for v in profile["datasets"][d]["columns"][column]["values"]}
        rules.append(Rule(id=f"A{len(rules) + 1:02d}", origin="approved", dataset=d, column=column, op="map_values", category="inconsistent_category",
                          detects=f"{column} is one of: {', '.join(values)}", does=f"change it to {becomes}", reason=f"spelling from {name}", confidence=1,
                          severity="low", expected=sum(found.get(v, 0) for v in values), quarantines=False,
                          validated_by=f"{d}.{column}.unknown_category", values=values, becomes=becomes))
    for n, (d, column, formats) in enumerate(((d, c, f) for d, columns in dates.items() for c, f in columns.items()), 1):
        readable = profile["datasets"][d]["columns"][column]["readable"]
        rules.append(Rule(id=f"D{n:02d}", origin="approved", dataset=d, column=column, op="parse_dates", category="mixed_date_format",
                          detects=f"{column} is written as {' or '.join(formats)}", does="rewrite it as YYYY-MM-DD; leave it if it isn't a real date",
                          reason=f"date format from {name}", confidence=1, severity="low", expected=covered({f: 0 for f in formats} | readable, formats),
                          quarantines=False, validated_by=f"{d}.{column}.bad_format", formats=formats))
    return rules


# ---------- Open questions, for suggestions (unused while AI is off) ----------
SAFE_VALUE = re.compile(r"[A-Za-z][A-Za-z .&/-]{0,29}")


def evidence(profile: dict, settled: list[Rule] = []) -> dict:
    """What the rules leave open: unknown spellings and date shapes, with counts.

    The spellings are real values from the file, so this must never be sent to an outside model. A spelling is
    listed only if it occurs at least twice and looks like a short word. What an approved rule settles is left out.
    """
    out: dict = {"unknown_spellings": [], "unusual_dates": []}
    for d, data in profile["datasets"].items():
        for column, p in data["columns"].items():
            allowed = CHECKS["datasets"][d]["columns"][column].get("values", [])
            fixed = [r for r in settled if (r.dataset, r.column) == (d, column)]
            known = {*allowed, *(v for r in fixed for v in r.values or [])}
            read = {re.sub("[YMD]", "9", f.replace("Mon", "Aaa")) for r in fixed for f in r.formats or []}  # as profile_job.py writes shapes
            unknown = {v["value"]: v["count"] for v in p.get("values", [])
                       if v["value"] not in known and v["count"] >= 2 and SAFE_VALUE.fullmatch(v["value"])}
            if unknown:
                out["unknown_spellings"].append({"dataset": d, "column": column, "allowed": allowed, "found": unknown})
            if p.get("readable"):
                shapes = [s for s in p["other_shapes"] if re.fullmatch(r"[9Aa ,/-]+", s["shape"]) and s["shape"] not in read]
                if shapes or not read:
                    out["unusual_dates"].append({"dataset": d, "column": column, "shapes": shapes})
    return {k: v for k, v in out.items() if v}


def similar(value: str, target: str) -> bool:
    a, b = re.sub("[^a-z]", "", value.lower()), target.lower()
    return bool(a) and (a.startswith(b) or b.startswith(a))


def review(proposal: Proposal, profile: dict, facts: dict, settled: list[Rule] = []) -> tuple[list[Rule], list[Refused]]:
    """Keep only what is allowed, was really found, is confident and doesn't contradict itself."""
    rules, refused = [], []
    asked = {(s["dataset"], s["column"]): s for s in facts.get("unknown_spellings", [])}
    targets: dict[tuple, set] = {}
    for g in proposal.values:
        for v in g.values:
            targets.setdefault((g.dataset, g.column, v), set()).add(g.becomes)

    def refuse(item, text: str, why: str, suggests: dict | None = None) -> None:
        refused.append(Refused(dataset=item.dataset, column=item.column[:40], proposal=text[:120], why=why, suggests=suggests or {}))

    used = Counter()
    for g in proposal.values:
        question = asked.get((g.dataset, g.column))
        text = f"{', '.join(g.values)} → {g.becomes}"
        if question is None:
            refuse(g, text, "that column has no unknown spellings")
        elif g.becomes not in question["allowed"]:
            refuse(g, text, "not an allowed value")
        elif g.confidence < MIN_CONFIDENCE:
            refuse(g, text, f"confidence {g.confidence:.2f} is below {MIN_CONFIDENCE}", {v: g.becomes for v in g.values if v in question["found"]})
        else:
            good = []
            for v in dict.fromkeys(g.values):
                if v not in question["found"]:
                    refuse(g, f"{v} → {g.becomes}", "that spelling isn't in the file")
                elif len(targets[g.dataset, g.column, v]) > 1:
                    refuse(g, f"{v} → {g.becomes}", "the model gave this spelling two meanings")
                elif not used[g.dataset, g.column, v]:
                    good.append(v)
                    used[g.dataset, g.column, v] += 1
            # Look-alikes ("N." for North) and leaps of meaning ("Mid" for Central) become separate rules.
            for group, plain in ((sorted(v for v in good if similar(v, g.becomes)), True), (sorted(v for v in good if not similar(v, g.becomes)), False)):
                if group:
                    rules.append(Rule(
                        id=f"M{len(rules) + 1:02d}", origin="model", dataset=g.dataset, column=g.column, op="map_values", category="inconsistent_category",
                        detects=f"{g.column} is one of: {', '.join(group)}", does=f"change it to {g.becomes}", reason=g.reason, confidence=g.confidence,
                        severity="low" if plain else "medium", expected=sum(question["found"][v] for v in group), quarantines=False,
                        validated_by=f"{g.dataset}.{g.column}.unknown_category", values=group, becomes=g.becomes))

    unusual = {(s["dataset"], s["column"]) for s in facts.get("unusual_dates", [])}
    for d in proposal.dates:
        text = ", ".join(d.formats)
        if (d.dataset, d.column) not in unusual:
            refuse(d, text, "that column has no unusual dates")
        elif d.confidence < MIN_CONFIDENCE:
            refuse(d, text, f"confidence {d.confidence:.2f} is below {MIN_CONFIDENCE}")
        elif any(r.dataset == d.dataset and r.column == d.column for r in rules):
            refuse(d, text, "that column already has a date rule")
        else:
            readable = profile["datasets"][d.dataset]["columns"][d.column]["readable"]
            fixed = {f for r in settled if (r.dataset, r.column) == (d.dataset, d.column) for f in r.formats or []}
            if already := sorted(set(d.formats) & fixed):
                refuse(d, ", ".join(already), "an approved rule already reads that format")
            formats = sorted(set(d.formats) & set(readable) - fixed)
            if missing := sorted(set(d.formats) - set(readable) - fixed):
                refuse(d, ", ".join(missing), "no date in the file has that shape")
            if formats:
                rules.append(Rule(
                    id=f"M{len(rules) + 1:02d}", origin="model", dataset=d.dataset, column=d.column, op="parse_dates", category="mixed_date_format",
                    detects=f"{d.column} is written as {' or '.join(formats)}", does="rewrite it as YYYY-MM-DD; leave it if it can be read two ways",
                    reason=d.reason, confidence=d.confidence, severity="low", expected=covered(readable, formats), quarantines=False,
                    validated_by=f"{d.dataset}.{d.column}.bad_format", formats=formats))
    return rules, refused


def covered(readable: dict, formats: list[str]) -> int:
    """Day-first and month-first share one shape, so count each shape once."""
    return sum({re.sub("[DM]", "9", f) if re.match("[DM]+[/.-][DM]", f) else f: readable[f] for f in formats}.values())


# ---------- The plan ----------
WHY = {
    "missing": "a required value is missing and can't be known",
    "bad_format": "the value can't be read safely",
    "out_of_range": "the value is impossible and the true one can't be known",
    "unknown_category": "nothing safely says what this value means",
}


def set_aside(number: int, dataset: str, column: str, check: str, expected: int, suggestions: dict | None = None) -> Rule:
    return Rule(id=f"S{number:02d}", origin="system", dataset=dataset, column=column, op="set_aside", category=check, detects=f"{column}: {check.replace('_', ' ')}",
                does="set the row aside with its original values", reason=WHY[check], confidence=1, severity="high", expected=expected,
                quarantines=True, validated_by=f"{dataset}.{column}.{check}", check=check, suggestions=suggestions or None)


def build(profile: dict, model_rules: list[Rule], refused: list[Refused], settled: list[Rule] = [], mappings: dict | None = None,
          version: int = 1, about: dict | None = None) -> dict:
    """The approved rules, the model's accepted rules and the fixed system rules, in the order they will run."""
    rules: list[Rule] = []
    n = 0

    def system(dataset: str, op: str, column: str | None, category: str, detects: str, reason: str, expected: int, validated_by: str) -> None:
        nonlocal n
        n += 1
        rules.append(Rule(id=f"S{n:02d}", origin="system", dataset=dataset, column=column, op=op, category=category, detects=detects,
                          does="keep the first copy" if op in COPIES else "remove them" if op == "tidy_text" else "set the row aside with its original values",
                          reason=reason, confidence=1, severity="low" if OPERATIONS[op]["risk"] == "low" else "high", expected=expected,
                          quarantines=op.startswith("set_aside"), validated_by=f"{dataset}.{validated_by}"))

    # Parents first, in the order of the checks: a profile read back from the database has lost its own order.
    for d in (d for d in CHECKS["datasets"] if d in profile["datasets"]):
        data, spec, mine = profile["datasets"][d], CHECKS["datasets"][d], [r for r in [*settled, *model_rules] if r.dataset == d]
        system(d, "drop_duplicates", None, "duplicate_row", "every column is identical to an earlier row", "an exact copy adds no information",
               data["duplicate_rows"], "duplicates_are_real")
        # First where each column comes from, then the copies, then what its values mean. A unit is converted last, once its numbers can be read.
        rules[-1:-1] = [r for r in mine if r.op in COLUMN_OPS]
        for column, p in data["columns"].items():
            if p.get("untidy"):
                system(d, "tidy_text", column, "unseen_characters", f"{column} has characters nobody can see, or unusual spaces", "they say nothing, and make equal values different", p["untidy"], "changes_explained")
        rules += [r for r in mine if r.op not in (*COLUMN_OPS, "convert_unit")] + [r for r in mine if r.op == "convert_unit"]
        for column, p in data["columns"].items():
            numbers = {"out_of_range": 0} if any(r.op in ("read_numbers", "read_whole") and r.column == column for r in mine) else {}  # known only once they are read
            for check, count in {**numbers, **p["problems"]}.items():
                left = count - sum(r.expected for r in mine if r.column == column and r.validated_by.endswith(check))
                read = check in numbers or check == "bad_format" and any(r.origin == "person" and r.op in ("parse_dates", "read_numbers") and r.column == column for r in mine)
                if left > 0 or read:  # a date can have a known shape and still not exist, such as 31/02/2020
                    n += 1
                    ideas = {k: v for r in refused if (r.dataset, r.column) == (d, column) for k, v in r.suggests.items()}
                    rules.append(set_aside(n, d, column, check, max(left, 0), ideas if check == "unknown_category" else None))
        if data["conflicting_ids"] or any(data["columns"][c].get("untidy") for c in data["columns"]) or any(r.op in ("take_id", "tidy_id") and r.column == spec["id"] for r in mine):
            system(d, "drop_same_after_cleaning", None, "same_after_cleaning", "every column is identical to an earlier row once both are cleaned", "one record that was written in two ways", 0, "duplicates_are_real")
        system(d, "set_aside_conflicting_ids", spec["id"], "duplicate_id", f"the same {spec['id']} has different details", "nobody can tell which row is right",
               data["conflicting_ids"], f"{spec['id']}.duplicate_id")
        if "order" in spec:
            check = f"{spec['order'][1]}.wrong_order"
            system(d, "set_aside_wrong_order", spec["order"][1], "wrong_order", f"{spec['order'][1]} is before {spec['order'][0]}", "one of the two dates is wrong",
                   data["relationships"].get(f"{d}.{check}", 0), check)
        if spec.get("parent"):
            key = spec["parent"]["column"]
            system(d, "set_aside_unmatched", key, "broken_relationship", f"{key} matches no clean row in {spec['parent']['dataset']}"
                   + (f", or {spec['not_before_parent'][0]} is before its {spec['not_before_parent'][1]}" if "not_before_parent" in spec else ""),
                   "a row needs a valid parent", sum(v for k, v in data["relationships"].items() if not k.endswith("wrong_order")), f"{key}.orphan")
    return freeze(version, rules, refused, mappings, about)


COPIES = ("drop_duplicates", "drop_same_after_cleaning")
PARAMETERS = {n.rstrip("?") for o in OPERATIONS.values() for n in o["needs"].split()}


def check(plan: dict) -> None:
    """Refuse a plan that holds anything but known operations, with exactly their own parameters, for this batch's files, in the order they depend on each other."""
    rules = [Rule(**r) for r in plan["rules"]]
    datasets, given = [*CHECKS["datasets"]], {f["dataset"] for f in plan["inputs"]} if "inputs" in plan else set(CHECKS["datasets"])
    if len({r.id for r in rules}) != len(rules):
        raise ValueError("two rules of the plan have the same id")
    for r in rules:
        columns, needs = CHECKS["datasets"][r.dataset]["columns"], OPERATIONS[r.op]["needs"].split()
        has = {p for p in PARAMETERS if getattr(r, p) is not None}
        if r.dataset not in given:
            raise ValueError(f"rule {r.id} is for a file that isn't in this batch")
        if (r.column is None) != (OPERATIONS[r.op]["on"] is None) or r.column is not None and r.column not in columns:
            raise ValueError(f"rule {r.id} is for a column that doesn't exist")
        if r.column is not None and columns[r.column]["kind"] not in OPERATIONS[r.op]["on"]:
            raise ValueError(f"rule {r.id} is for a kind of column that {r.op} can't work on")
        if not {n for n in needs if not n.endswith("?")} <= has <= {n.rstrip("?") for n in needs}:
            raise ValueError(f"rule {r.id} doesn't have exactly the parameters of {r.op}")
        if r.op in ("map_values", "fill_constant") and (r.becomes or r.value) not in columns[r.column].get("values", []):
            raise ValueError(f"rule {r.id} writes a value that isn't allowed")
    if (order := [(datasets.index(r.dataset), REGISTRY["stages"].index(OPERATIONS[r.op]["stage"])) for r in rules]) != sorted(order):
        raise ValueError("the rules aren't in the order they depend on each other")


def loses(rule: Rule) -> str | None:
    """What a person should know before they approve this. Only a date with a time beside it loses something, no other date."""
    return OPERATIONS[rule.op]["loses"] if rule.op != "parse_dates" or "YYYY-MM-DD hh:mm" in rule.formats else None


def versions(rules: list[dict]) -> dict:
    """The version of each step a plan uses. A step whose meaning changes gets a new one, and what was approved before that doesn't run."""
    return {r["op"]: OPERATIONS.get(r["op"], {}).get("version") for r in rules}


def freeze(version: int, rules: list[Rule], refused: list[Refused], mappings: dict | None = None, about: dict | None = None) -> dict:
    """Fix the plan. Its hash covers every rule, the version of every step, the checks it will be judged by, and which files it is for (`about`)."""
    rules = [r.model_copy(update={"loses": lost}) if (lost := loses(r)) else r for r in rules]
    plan = {"version": version, **(about or {}), "checks_sha256": digest(CHECKS), "rules": (listed := [r.model_dump(exclude_none=True) for r in rules]), "steps": versions(listed),
            **({"approved_mappings": mappings} if mappings else {})}
    check(plan)
    return {"plan": plan, "version": version, "hash": digest(plan), "refused": [r.model_dump() for r in refused]}


def repair(plan: dict, failed: list[dict]) -> dict | None:
    """The next plan version: rows that still break a value check are set aside. None = this can't be repaired safely.

    The checks never change, and no value is guessed. Anything that points to broken code rather than an unreadable
    value (row accounting, unexplained changes, relationships) is not repairable.
    """
    rules = [Rule(**r) for r in plan["rules"]]
    for f in failed:
        dataset, *rest = f["check"].split(".")
        if len(rest) != 2 or rest[1] not in WHY or any(r.op == "set_aside" and r.validated_by == f["check"] for r in rules):
            return None
        new = set_aside(sum(r.origin == "system" for r in rules) + 1, dataset, *rest, expected=f["unexpected"])
        # After that dataset's last value rule, before its id and relationship rules.
        rules.insert(next(i for i, r in enumerate(rules) if r.dataset == dataset and r.op in ("drop_same_after_cleaning", "set_aside_conflicting_ids")), new)
    about = {k: plan[k] for k in ("batch", "revision", "inputs", "columns", "formats", "answers", "suggested") if k in plan} | {"repairs": plan.get("repairs", 0) + 1}
    return freeze(plan["version"] + 1, rules, [], plan.get("approved_mappings"), about) if about["repairs"] <= MAX_REPAIRS else None


# ---------- From plan to PySpark script ----------
COLUMN_OPS = tuple(name for name, o in OPERATIONS.items() if o["stage"] == "place")


def arguments(rule: Rule) -> tuple[list, dict]:
    spec = CHECKS["datasets"][rule.dataset]
    args: list = [rule.dataset]
    if rule.op == "map_values":
        args += [rule.column, rule.values, rule.becomes]
    elif rule.op == "parse_dates":
        args += [rule.column, rule.formats]
    elif rule.op == "set_aside":
        args += [rule.column, rule.check, spec["columns"][rule.column]]
    elif rule.op in ("set_aside_conflicting_ids", "tidy_text", "read_whole"):
        args += [rule.column]
    elif rule.op == "set_aside_wrong_order":
        args += spec["order"]
    elif rule.op == "set_aside_unmatched":
        args += [rule.column, spec["parent"]["dataset"], spec["parent"]["column"]]
    elif rule.op == "take_column":
        args += [rule.column, *rule.sources]
    elif rule.op == "split_column":
        args += [rule.column, *rule.sources, rule.separator, rule.part]
    elif rule.op == "join_columns":
        args += [rule.column, rule.sources, rule.separator]
    elif rule.op == "fill_constant":
        args += [rule.column, rule.value]
    elif rule.op == "convert_unit":
        args += [rule.column, rule.factor]
    elif rule.op == "read_numbers":
        args += [rule.column, rule.style]
    elif rule.op in ("take_id", "tidy_id"):
        args += [rule.column, spec["columns"][rule.column]["pattern"]]
    extra = {"rule": rule.id, "suggestions": rule.suggestions, "sure": rule.sure, "dates": spec.get("not_before_parent") if rule.op == "set_aside_unmatched" else None}
    return args, {k: v for k, v in extra.items() if v is not None}


def call(rule: Rule) -> str:
    args, extra = arguments(rule)
    # repr() of plain strings, numbers, lists and dicts: a value from a file can only ever be a quoted literal.
    return f"job.{rule.op}({', '.join([*map(repr, args), *(f'{k}={v!r}' for k, v in extra.items())])})"


def render(plan: dict) -> str:
    lines = [f"# Generated by Verity from cleaning plan v{plan['version']}, sha256 {digest(plan)}", "from cleaning import Job", "", "job = Job()"]
    current = None
    for rule in (Rule(**r) for r in plan["rules"]):
        if rule.dataset != current:
            current = rule.dataset
            lines += ["", f"job.load({current!r})"]
        lines.append(call(rule))
    return "\n".join([*lines, "", "job.finish()", ""])


METHODS = {"load", "finish", *OPERATIONS}


def inspect(code: str) -> None:
    """Refuse a script unless every line is one of: the import, job = Job(), or job.<known operation>(plain values)."""
    try:
        first, second, *rest = ast.parse(code).body
    except (SyntaxError, ValueError):
        raise ValueError("the script isn't valid Python or is too short") from None
    if ast.unparse(first) != "from cleaning import Job" or ast.unparse(second) != "job = Job()":
        raise ValueError("the script must start with the cleaning library and nothing else")
    for node in rest:
        c = node.value if isinstance(node, ast.Expr) else None
        ok = (isinstance(c, ast.Call) and isinstance(c.func, ast.Attribute) and isinstance(c.func.value, ast.Name)
              and c.func.value.id == "job" and c.func.attr in METHODS and all(k.arg for k in c.keywords))
        try:
            for value in [*c.args, *(k.value for k in c.keywords)] if ok else []:
                ast.literal_eval(value)
        except ValueError:
            ok = False
        if not ok:
            raise ValueError(f"line {node.lineno} does something a cleaning script may not do")
