"""What only a person can decide: which questions a profile raises, and what the answers mean as cleaning rules.

Fixed rules write every question, from counts the profile already holds. No AI is asked. A guess is never applied: a look-alike is
offered as a suggestion, and whatever a person leaves out is set aside with its original values.
"""
from __future__ import annotations

import re
from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field

from .plan import CHECKS, SAFE_VALUE, Rule, covered, similar

MOST = 30  # more questions than anyone would answer; what is left is set aside. The database refuses more than 40.
ONE_WAY = ("YYYY/MM/DD", "DD Mon YYYY", "Mon DD, YYYY", "YYYY/M/D", "YYYY-M-D", "YYYYMMDD", "DD-Mon-YYYY", "DD Month YYYY", "Month DD, YYYY", "YYYY-MM-DD hh:mm")  # a date written like this has one meaning only
TWO_WAYS = {"99/99/9999": ("DD/MM/YYYY", "MM/DD/YYYY"), "99-99-9999": ("DD-MM-YYYY", "MM-DD-YYYY")}
ASIDE = "The rest is set aside with its original values, and is never loaded."


def rows(n: int) -> str:
    return f"{n:,} row{'' if n == 1 else 's'}"


def ask(profile: dict, settled: list[Rule]) -> list[dict]:
    """Every open question, the biggest first. Questions about a single row may be skipped; the others need an answer."""
    asked = []
    for d, data in profile["datasets"].items():
        for column, p in data["columns"].items():
            fixed = [r for r in settled if (r.dataset, r.column) == (d, column)]
            if p.get("values") is not None:
                asked += spellings(d, column, p["values"], CHECKS["datasets"][d]["columns"][column]["values"], {v for r in fixed for v in r.values or []})
            if p.get("readable"):
                asked += dates(d, column, p, {f for r in fixed for f in r.formats or []})
            if p.get("written"):
                asked += numbers(d, column, p["written"])
            if p.get("whole"):
                asked.append(whole(d, column, p["whole"]))
            if p.get("inside"):
                asked.append(ids(d, column, p["inside"]))
            if p.get("loose"):
                asked.append(loose(d, column, p["loose"]))
    asked.sort(key=lambda q: (-q["body"]["count"], q["key"]))
    return asked[:MOST]


def question(d: str, column: str, key: str, count: int, **body) -> dict:
    return {"key": f"{d}.{column}:{key}", "required": count > 1, "body": {"dataset": d, "column": column, "count": count, **body}}


def near(value: str, target: str) -> bool:
    """One slip of the finger: a letter missing, added, wrong, or swapped with the next."""
    a, b = value.lower(), target.lower()
    if min(len(a), len(b)) < 4:
        return False
    before, last = [], [*range(len(b) + 1)]
    for i, x in enumerate(a, 1):
        line = [i]
        for j, y in enumerate(b, 1):
            line.append(min(last[j] + 1, line[-1] + 1, last[j - 1] + (x != y), *([before[j - 2] + 1] if i > 1 < j and x == b[j - 2] and a[i - 2] == y else [])))
        before, last = last, line
    return last[-1] <= 1


def spellings(d: str, column: str, values: list[dict], allowed: list[str], known: set[str]) -> list[dict]:
    """Look-alikes of one allowed value make one question together. Anything else that occurs more than once gets its own.

    A value that isn't a short word, or that occurs once and looks like nothing known, may be somebody's data in the wrong column.
    It isn't shown here. Its row is set aside.
    """
    like: dict[str, dict[str, int]] = {}
    alone: list[tuple[str, int, str | None]] = []
    for v, n in ((v["value"], v["count"]) for v in values):
        if v in allowed or v in known or not SAFE_VALUE.fullmatch(v):
            continue
        close = [a for a in allowed if similar(v, a)] or [a for a in allowed if near(v, a)]
        if len(close) == 1:
            like.setdefault(close[0], {})[v] = n
        elif n > 1:
            alone.append((v, n, None))
    for target, group in [*like.items()]:
        if len(group) == 1:
            alone += [(v, n, target) for v, n in like.pop(target).items()]

    why = f"“{column}” may only hold {', '.join(allowed[:-1])} or {allowed[-1]}."
    out = [question(d, column, target, sum(group.values()), subject="spelling", kind="multiple", allowed=allowed, becomes=target,
                    found=[{"value": v, "count": n} for v, n in group.items()], title=f"Which of these mean “{target}”?",
                    why=f"{why} These look like “{target}”, but Verity doesn't change a value on looks alone.",
                    effect=f"What you tick becomes “{target}”. {ASIDE}",
                    choices=[{"value": v, "label": v, "detail": rows(n), "suggested": True} for v, n in group.items()])
           for target, group in like.items()]
    return out + [question(d, column, f"={v}", n, subject="spelling", kind="single", allowed=allowed, found=[{"value": v, "count": n}],
                           title=f"What does “{v}” mean?", why=f"{why} “{v}” is none of them" + (f", though it looks like “{target}”." if target else "."),
                           effect=f"{rows(n).capitalize()} with “{v}” {'gets' if n == 1 else 'get'} the value you choose.",
                           choices=[*({"value": a, "label": a, "detail": None, "suggested": a == target} for a in allowed),
                                    {"value": "set_aside", "label": "None of these", "detail": "Set these rows aside", "suggested": False}])
                  for v, n, target in alone]


def dates(d: str, column: str, p: dict, read: set[str]) -> list[dict]:
    out = []
    plain = {f: n for f in ONE_WAY if (n := p["readable"].get(f)) and f not in read}
    if plain:
        out.append(question(d, column, "written", sum(plain.values()), subject="date", kind="multiple", allowed=[*plain], found=[{"value": f, "count": n} for f, n in plain.items()],
                            title="Which of these dates should be rewritten?", why=f"Dates in “{column}” must be written as YYYY-MM-DD, and these are written another way.",
                            effect=f"Only the way a ticked date is written changes. {ASIDE}",
                            choices=[{"value": f, "label": f, "detail": rows(n), "suggested": True} for f, n in plain.items()]))
    seen = {day: (shape, s["first_over_12"], s["second_over_12"]) for shape, (day, _) in TWO_WAYS.items() for s in p["other_shapes"] if s["shape"] == shape}
    seen |= {day: (re.sub("[DMY]", "9", day), *sides) for day, sides in p.get("ways", {}).items()}
    for day, (shape, first, second) in seen.items():
        n, month = p["readable"].get(day), re.sub("[DM]", lambda m: "M" if m[0] == "D" else "D", day)
        if not n or read & {day, month}:
            continue
        # A part above 12 can only be the day, so such dates show how the column is written. If both kinds occur, nothing is suggested.
        sample = day.replace("DD", "03").replace("MM", "04").replace("D", "3").replace("M", "4").replace("YYYY", "2020")
        out.append(question(d, column, shape, n, subject="date", kind="single", allowed=[day, month], found=[{"value": shape.replace("9", "0"), "count": n}],
                            title="Is the day or the month written first?",
                            why=f"A date such as {sample} can be read two ways. In “{column}”, {rows(first)} can only be day first and {rows(second)} can only be month first.",
                            effect=f"Every date of this shape is read the way you choose. One that doesn't fit is set aside.",
                            choices=[{"value": day, "label": "Day first", "detail": f"{sample} is 3 April 2020", "suggested": first > 0 == second},
                                     {"value": month, "label": "Month first", "detail": f"{sample} is 4 March 2020", "suggested": second > 0 == first},
                                     {"value": "set_aside", "label": "I can't tell", "detail": "Set these rows aside", "suggested": False}]))
    return out


MONEY = {"£": "GBP", "€": "EUR", "$": "USD", "₹": "INR"}


def numbers(d: str, column: str, w: dict) -> list[dict]:
    """Currency signs and separators. With two different signs there are two kinds of money, and Verity can't tell what one is worth in the other."""
    count = w["point_only"] + w["comma_only"] + w["either"] + w["same"]
    if not count or len({MONEY.get(s, s) for s in w["signs"]}) > 1:
        return []
    sign = f" The sign {' or '.join(w['signs'])} is dropped." if w["signs"] else ""
    return [question(d, column, "numbers", count, subject="number", kind="single", found=[], title="How are these numbers written?",
                     why=f"Numbers in “{column}” must be written like 1234.50. {rows(w['point_only'])} can only have a decimal point, {rows(w['comma_only'])} can only have a decimal comma, and {rows(w['either'])} can be read both ways.",
                     effect=f"Every number in the column is read the way you choose, also one such as 1.234.{sign} One that doesn’t fit is set aside.",
                     choices=[{"value": "1,234.50", "label": "With a decimal point", "detail": "1,234.50 becomes 1234.50", "suggested": not w["comma_only"] and (w["point_only"] > 0 or not w["either"]), "says": "Numbers have a decimal point: 1,234.50 becomes 1234.50."},
                              {"value": "1.234,50", "label": "With a decimal comma", "detail": "1.234,50 becomes 1234.50", "suggested": w["comma_only"] > 0 == w["point_only"], "says": "Numbers have a decimal comma: 1.234,50 becomes 1234.50."},
                              {"value": "set_aside", "label": "I can't tell", "detail": "Set these rows aside", "suggested": False, "says": "These numbers aren't changed, and their rows will be set aside."}])]


def whole(d: str, column: str, count: int) -> dict:
    return question(d, column, "whole", count, subject="number", kind="single", found=[], title=f"Read these as whole numbers?",
                    why=f"“{column}” must be a whole number. In {rows(count)} it is written like 45.0 or 45 years.", effect="Only the number is kept. One such as 45.5 is never rounded, and its row is set aside.",
                    choices=[{"value": "whole", "label": "Yes, keep the number", "detail": "“45.0” and “45 years” become 45", "suggested": True, "says": "Whole numbers are taken as they are: “45.0” and “45 years” become 45."},
                             {"value": "set_aside", "label": "No", "detail": "Set these rows aside", "suggested": False, "says": "These numbers aren't changed, and their rows will be set aside."}])


def loose(d: str, column: str, count: int) -> dict:
    one = example(CHECKS["datasets"][d]["columns"][column]["pattern"])
    letters = one.rstrip("0123456789")
    other = f"{letters.lower()}-{one[len(letters):]}"
    return question(d, column, "loose", count, subject="id", kind="single", found=[], title=f"Write these ids the usual way?",
                    why=f"An id in “{column}” looks like {one}. In {rows(count)} it has small letters, or a space or mark after the letters.", effect=f"The digits never change. If two rows then have the same id, Verity compares them as it always does.",
                    choices=[{"value": "tidy", "label": "Yes, they are the same ids", "detail": f"“{other}” becomes {one}", "suggested": True, "says": f"These ids are written the usual way: “{other}” becomes {one}."},
                             {"value": "set_aside", "label": "No", "detail": "Set these rows aside", "suggested": False, "says": "These ids aren't changed, and their rows will be set aside."}])


def ids(d: str, column: str, count: int) -> dict:
    one = example(CHECKS["datasets"][d]["columns"][column]["pattern"])
    return question(d, column, "inside", count, subject="id", kind="single", found=[], title=f"Take the {column} out of the text around it?",
                    why=f"In {rows(count)}, “{column}” holds an id and something else with it.", effect=f"Only the id is kept, such as {one}. A text with two ids is set aside.",
                    choices=[{"value": "take", "label": "Yes, take the id", "detail": f"“No. {one}” becomes {one}", "suggested": True, "says": f"The id is taken out of the text around it: “No. {one}” becomes {one}."},
                             {"value": "set_aside", "label": "No", "detail": "Set these rows aside", "suggested": False, "says": "These ids aren't changed, and their rows will be set aside."}])


def example(pattern: str) -> str:
    """An invented id of the right form: ^P[0-9]{6,}$ gives P000001."""
    letters, digits = re.fullmatch(r"\^([A-Z]+)\[0-9\]\{(\d+),\}\$", pattern).groups()
    return f"{letters}{'1'.zfill(int(digits))}"


def rules(asked: list[dict], profile: dict) -> list[Rule]:
    """The answers as rules. Checked again here, because this is where a decision starts to change data."""
    out: list[Rule] = []

    def add(q: dict, **fields) -> None:
        out.append(Rule(id=f"Q{len(out) + 1:02d}", origin="person", dataset=q["dataset"], column=q["column"], confidence=1, severity="low", quarantines=False, reason="your answer", **fields))

    for q, decision in ((x["body"], x["decision"]) for x in asked if x["decision"] and x["body"]["subject"] not in ("format", "column")):  # those are columns.py
        p, spec = profile["datasets"][q["dataset"]]["columns"][q["column"]], CHECKS["datasets"][q["dataset"]]["columns"][q["column"]]
        name = f"{q['dataset']}.{q['column']}"
        if q["subject"] == "spelling":
            found = {v["value"]: v["count"] for v in p["values"]}
            groups: dict[str, list[str]] = {}
            for v, becomes in sorted(decision["map"].items()):
                if v not in found or v in spec["values"] or becomes is not None and becomes not in spec["values"]:
                    raise ValueError("an answer names a value that wasn't offered")
                if becomes is not None:
                    groups.setdefault(becomes, []).append(v)
            for becomes, values in groups.items():
                add(q, op="map_values", category="inconsistent_category", detects=f"{q['column']} is one of: {', '.join(values)}", does=f"change it to {becomes}",
                    expected=sum(found[v] for v in values), validated_by=f"{name}.unknown_category", values=values, becomes=becomes)
        elif q["subject"] == "number":
            if (style := decision["choice"]) == "set_aside":
                continue
            if style == "whole":
                add(q, op="read_whole", category="number_format", detects=f"{q['column']} is written like 45.0 or 45 years", does="keep only the whole number", expected=p["whole"], validated_by=f"{name}.bad_format")
                continue
            w = p["written"]
            add(q, op="read_numbers", category="number_format", detects=f"{q['column']} is written like {style}", does="rewrite it as a plain number, such as 1234.50; leave it if it isn't one",
                expected=w["point_only" if style == "1,234.50" else "comma_only"] + w["either"] + w["same"], validated_by=f"{name}.bad_format", style=style)
        elif q["subject"] == "id":
            if decision["choice"] == "tidy":
                add(q, op="tidy_id", category="id_format", detects=f"{q['column']} has small letters, or a space or mark after its letters", does="write it the usual way", expected=p["loose"], validated_by=f"{name}.bad_format")
            elif decision["choice"] == "take":
                add(q, op="take_id", category="text_around_id", detects=f"{q['column']} has other text around its id", does="keep only the id", expected=p["inside"], validated_by=f"{name}.bad_format")
        elif q["subject"] in ("format", "column"):
            continue  # they decided how the file was read, before anything was measured
        elif formats := decision["formats"]:
            if not set(formats) <= set(q["allowed"]) & set(p["readable"]):
                raise ValueError("an answer names a date format that wasn't offered")
            add(q, op="parse_dates", category="mixed_date_format", detects=f"{q['column']} is written as {' or '.join(formats)}", does="rewrite it as YYYY-MM-DD; leave it if it isn't a real date",
                expected=covered(p["readable"], formats), validated_by=f"{name}.bad_format", formats=formats, sure=True if q["kind"] == "single" else None)
    return out


# ---------- What AI had suggested ----------
Words = Annotated[str, Field(min_length=1, max_length=20_000)]


class Suggested(BaseModel):
    """One suggested answer, as the API saved it after its own checks (SuggestionService.Proposal)."""
    model_config = ConfigDict(extra="forbid")
    key: str
    answer: int | None  # which version of the person's answer counted when the plan was written
    operation: Literal["take_column", "split_column", "join_columns", "convert_unit", "map_values", "parse_dates", "read_numbers", "take_id"]  # what a model may suggest (AiOperation in the API); the newer steps are only offered by Verity itself
    decision: dict
    says: Words
    reason: Annotated[str, Field(min_length=1, max_length=240)]
    confidence: Annotated[float, Field(ge=0, le=1)]  # the model's own estimate
    evidence: Annotated[list[Words], Field(min_length=1, max_length=12)]
    alike: list[Words] = []  # other columns with the same facts, so it was a guess


class Note(BaseModel):
    model_config = ConfigDict(extra="forbid")
    kind: Literal["unclear", "warning"]
    dataset: Literal["customers", "policies", "claims"]
    column: str
    says: Annotated[str, Field(min_length=1, max_length=240)]
    reason: Annotated[str, Field(min_length=1, max_length=240)]
    evidence: Annotated[list[Words], Field(max_length=12)]


def operation(q: dict, decision: dict) -> str | None:
    """The operation behind an answer. None if this question doesn't offer the answer, or if only a person may give it."""
    if q["subject"] == "spelling":
        means = decision.get("map")
        return "map_values" if isinstance(means, dict) and {*means} == {f["value"] for f in q["found"]} and all(m in q["allowed"] for m in means.values()) else None
    if q["subject"] == "date":
        formats = decision.get("formats")
        return "parse_dates" if isinstance(formats, list) and formats and all(f in q["allowed"] for f in formats) and (len(formats) == 1 or q["kind"] == "multiple") else None
    choice = decision.get("choice")
    if q["subject"] == "format" or choice in (None, "set_aside") or choice not in [c["value"] for c in q["choices"]]:
        return None
    if q["subject"] == "column":
        return None if choice.startswith("=") else "convert_unit" if "*" in choice else "split_column" if "[" in choice else "join_columns" if re.search("[+|]", choice) else "take_column"
    return {"whole": "read_whole", "tidy": "tidy_id", "take": "take_id"}.get(choice, "read_numbers")


def suggested(made: list[dict], asked: list[dict], settled: list[Rule]) -> list[dict]:
    """What was suggested, beside what the person decided and the rules that came from it. It goes into the plan for the person who approves it, and for the
    record. No rule is ever made from it: those come from the answers alone. One entry that doesn't fit its question raises, and then none is shown."""
    questions, seen, out = {q["key"]: q for q in asked}, set(), []
    for s in made:  # the newest first, so an older one only counts for what the newer one doesn't mention
        answers = []
        for a in map(Suggested.model_validate, s["answers"]):
            if (q := questions.get(a.key)) is None or operation(q["body"], a.decision) != a.operation:
                raise ValueError("a suggestion doesn't fit its question")
            if a.key in seen:
                continue
            seen.add(a.key)
            used, where = q["decision"] == a.decision, (q["body"]["dataset"], q["body"]["column"])
            rules = [r.id for r in settled if used and r.origin == "person" and (r.dataset, r.column) == where
                     and (r.op == a.operation or a.operation == "convert_unit" and r.op == "take_column") and (r.values is None or {*r.values} & {*a.decision["map"]})]
            answers.append({**a.model_dump(), "outcome": "used" if used else "changed" if q["decision"] else "unanswered", "rules": rules})
        notes = [Note.model_validate(n).model_dump() for n in s["notes"]]
        if answers or notes:
            out.append({**{k: s[k] for k in ("id", "provider", "model", "promptVersion", "schemaVersion")}, "answers": answers, "notes": notes})
    return out
