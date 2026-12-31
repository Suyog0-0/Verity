"""Which column of an unfamiliar file is which. Verity offers what is possible, and a person confirms every match.

A column that already has the right name needs no question. For the others, a fixed list of names (rules/column_names.json) and the look
of the values decide what is suggested, or the values alone where only one column can be it. Nothing is matched without an answer, and no AI is asked. Each answer is one of the choices made
here, and becomes one rule with a known operation: take a column, split or join columns, fill in one value, convert a unit.
"""
from __future__ import annotations

import json
import re

from .plan import CHECKS, RULES, Rule
from .questions import example, rows

NAMES = json.loads((RULES / "column_names.json").read_text())
MOST_CHOICES = 36
# A premium is the price for one year. Words that say otherwise, and how many of that period make a year.
UNITS = {"monthly": 12, "per month": 12, "month": 12, "pm": 12, "quarterly": 4, "per quarter": 4, "quarter": 4, "half yearly": 2, "semi annual": 2}
YEARLY = ("yearly", "annual", "per year", "per annum", "pa")
PARTS = (("year", "yyyy", "yy"), ("month", "mm"), ("day", "dd"))
LOOK = {"id": "an id like {}", "integer": "a whole number", "number": "a number", "date": "a date", "category": "one of the allowed words"}


def plain(name: str) -> str:
    """customerNo, CUSTOMER_NO and "Customer no." are the same name."""
    return re.sub("[^a-z0-9]+", " ", re.sub("(?<=[a-z0-9])(?=[A-Z])", " ", name).lower()).strip()


def unit(name: str) -> tuple[str, int | None]:
    """The name without its unit of time, and how many of that unit make a year."""
    for words, factor in [*UNITS.items(), *((w, None) for w in YEARLY)]:
        if re.search(rf"\b{words}\b", name):
            return re.sub(rf"\s*\b{words}\b\s*", " ", name).strip(), factor
    return name, None


def same(dataset: str, column: str, name: str) -> bool:
    known = {plain(column), *NAMES[dataset][column]}
    names = {plain(name), plain(name.rsplit(".", 1)[-1])}
    return bool(known & (names | {unit(n)[0] for n in names} if column == "premium" else names))


def looks(dataset: str, column: str) -> str:
    spec = CHECKS["datasets"][dataset]["columns"][column]
    return LOOK[spec["kind"]].format(example(spec["pattern"]) if "pattern" in spec else "")


def offers(dataset: str, column: str, table: dict) -> dict[str, dict]:
    """Every way this file could give the column: what the person sees, and the rules it stands for."""
    spec, all_columns = CHECKS["datasets"][dataset]["columns"][column], table["columns"]
    taken = [c["name"] in CHECKS["datasets"][dataset]["columns"] for c in all_columns]  # it already is another column, by its exact name
    out: list[tuple[tuple, str, dict]] = []

    def offer(answer: str, label: str, detail: str, op: str, about: str, rank: int, fit: float, name: bool = False, factor: int | None = None, **how) -> None:
        steps = [{"op": op, "detects": about, "does": f"use it as {column}", **how}]
        if factor:
            steps.append({"op": "convert_unit", "detects": f"{column} is for a part of the year", "does": f"multiply it by {factor}, for a whole year", "factor": factor})
        out.append(((-rank, -fit, len(out)), answer, {"label": label, "detail": detail, "suggested": name and fit >= 0.5 and rank == 2, "steps": steps}))

    for i, c in enumerate(all_columns):
        source, fit = f"c{i + 1}", c["fits"].get(column, 0)
        share = fit / c["filled"] if c["filled"] else 0
        if taken[i]:
            continue
        detail = f"{fit:,} of {rows(c['filled'])} look like {looks(dataset, column)}" if c["filled"] else "This column is empty"
        name, factor = same(dataset, column, c["name"]), unit(plain(c["name"]))[1] if column == "premium" else None
        use = {"op": "take_column", "about": f"the column “{c['name']}”", "sources": [source]}
        if factor:
            offer(f"{source}*{factor}", f"{c['name']}, times {factor}", f"{detail}. The name says it isn’t for a whole year", rank=1 + name, fit=share, name=name, factor=factor, **use)
            offer(source, f"{c['name']}, as it is", f"{detail}. Only if it already is for one year", rank=1, fit=share, **use)
        else:
            offer(source, c["name"], detail, rank=1 + name if name or fit else -1, fit=share, name=name, **use)
        for s in c["splits"]:
            for part, found in enumerate(s["parts"], 1):
                good = found.get(column, 0) / c["filled"]
                if good >= 0.5 and spec["kind"] != "number" and (share < good or spec["kind"] == "category"):
                    where = "before" if part == 1 else "after"
                    said = "the space" if s["separator"] == " " else f"“{s['separator']}”"
                    offer(f"{source}[{part}{s['separator']}]", f"{c['name']}: the part {where} {said}", f"{found[column]:,} of {rows(c['filled'])} have a part there that looks like {looks(dataset, column)}",
                          "split_column", f"the part of “{c['name']}” {where} {said}", 1, good + 0.01, sources=[source], separator=s["separator"], part=part)
    for a, b in table["apart"]:
        (x, y), used = (all_columns[a], all_columns[b]), [f"c{a + 1}", f"c{b + 1}"]
        if not taken[a] and not taken[b] and same(dataset, column, x["name"]) and same(dataset, column, y["name"]):
            fit = (x["fits"].get(column, 0) + y["fits"].get(column, 0)) / (x["filled"] + y["filled"])
            offer("|".join(used), f"{x['name']} or {y['name']}, whichever is filled", "No record fills both", "join_columns", f"“{x['name']}” or “{y['name']}”, whichever is filled",
                  2, fit + 0.02, True, sources=used, separator="")
    if spec["kind"] == "date":
        found = [{}, {}, {}]
        for i, c in enumerate(all_columns):
            for group, words in zip(found, PARTS):
                for w in words:
                    if not taken[i] and re.search(rf"(^| ){w}$", plain(c["name"])):
                        group.setdefault(plain(c["name"])[:-len(w)].strip(), (f"c{i + 1}", c["name"]))
        for prefix in found[0].keys() & found[1].keys() & found[2].keys():
            parts = [group[prefix] for group in found]
            label = " + ".join(name for _, name in parts)
            offer("+".join(c for c, _ in parts), label, "Written together as year, month and day", "join_columns", f"{label}, together as one date", 1, 1.0, sources=[c for c, _ in parts], separator="-")
    if spec["kind"] == "category":
        for value in spec["values"]:
            offer(f"={value}", f"Every row is “{value}”", "The file has no column for it", "fill_constant", "a value for every row, which the file doesn’t hold", 0, 0, value=value)
    return {value: choice for _, value, choice in sorted(out, key=lambda o: o[0])[:MOST_CHOICES]}


SEPARATED = {",": "a comma", ";": "a semicolon", "\t": "a tab", "|": "a vertical bar", "^": "the sign ^", "~": "the sign ~", "  ": "two spaces or more", " ": "spaces"}


def described(how: dict) -> tuple[str, str]:
    """One way to read a file, for a person: what separates its records or values, and what that gives."""
    if how["kind"] == "delimited":
        label = f"Values are separated by {SEPARATED[how['separator']]}"
    elif how["kind"] == "aligned":
        label = "Values are lined up in columns"
    elif how["kind"] == "labels":
        label = "Labels and values: a blank line ends each record" if how["starts"] == "blank" else "Labels and values: each record starts with the file’s first label"
    else:
        label = "JSON"
    if not how.get("names", True):
        label += ", and no line holds the names of the columns"
    return label, f"{how['records']:,} records with {how['columns']} different fields" + (f", and {how['uneven']:,} that don’t fit" if how.get("uneven") else "")


def glimpse(shown: dict) -> dict:
    """The first rows of one reading, small enough that four of them fit into a question."""
    return {"names": shown["names"][:8], "rows": [row[:8] for row in shown["sample"][:3]], "more": shown["more"] + len(shown["names"][8:])}


def ask_formats(layouts: dict, tried: dict | None = None) -> list[dict]:
    """One question for every file that can be read in more than one way. None is suggested: the file itself doesn't say which is right. tried: what each way gave, by dataset and number."""
    tried = tried or {}
    return [{"key": f"{d}:format", "required": True, "body": {
        "dataset": d, "column": "layout", "count": max(h["records"] for h in ways), "subject": "format", "kind": "single", "found": [],
        "title": f"How is the {d} file laid out?", "why": "More than one reading fits the file, and each gives other records.",
        "effect": "It only decides how the file is read. If nothing here fits, revise the batch and upload another file.",
        "choices": [{"value": str(i), "label": label, "detail": detail, "suggested": False, "says": f"{label}. That gives {detail}.", **({"preview": glimpse(tried[d, i])} if (d, i) in tried else {})} for i, (label, detail) in enumerate(map(described, ways))]}}
        for d, ways in layouts.items() if len(ways) > 1]


def open_columns(dataset: str, table: dict) -> list[str]:
    names = [c["name"] for c in table["columns"]]
    return [c for c in CHECKS["datasets"][dataset]["columns"] if c not in names]


def only_fit(dataset: str, column: str, table: dict) -> list[str]:
    """The one column whose values can only be this field, whatever it is called: ids of this kind, or its allowed words. Any date could be a birthday, and any number a postcode."""
    spec = CHECKS["datasets"][dataset]["columns"]
    fits = lambda c, field: (n := c["fits"].get(field, 0)) >= 5 and 2 * n >= c["filled"]
    found = [i for i, c in enumerate(table["columns"]) if c["name"] not in spec and fits(c, column)]
    return [f"c{found[0] + 1}"] if spec[column]["kind"] in ("id", "category") and len(found) == 1 and not any(fits(table["columns"][found[0]], other) for other in open_columns(dataset, table) if other != column) else []


def ask(tables: dict) -> list[dict]:
    """One question for every column whose name isn't in the file. All need an answer: a row without the column can't be used."""
    asked = []
    for d, table in tables.items():
        for column in open_columns(d, table):
            choices = offers(d, column, table)
            suggested = [v for v, c in choices.items() if c["suggested"]]
            suggested = [v for v in suggested if "|" in v] or suggested or only_fit(d, column, table)  # two half-filled columns are better together than either alone
            asked.append({"key": f"{d}.{column}:column", "required": True, "body": {
                "dataset": d, "column": column, "count": table["rows"], "subject": "column", "kind": "single", "found": [],
                "title": f"Which column holds {column}?", "why": f"The {d} file has no column called “{column}”. Verity needs {looks(d, column)} in every row.",
                "effect": "The values are only read from there, and the plan shows it before anything runs. If nothing here fits, revise the batch and upload another file.",
                "choices": [{"value": v, "label": c["label"], "detail": c["detail"], "suggested": [v] == suggested, "says": f"{c['steps'][0]['detects'][:1].upper()}{c['steps'][0]['detects'][1:]} is used as {column}"
                             + (f", times {c['steps'][1]['factor']}." if len(c["steps"]) > 1 else ".")} for v, c in choices.items()]}})
    return asked


def rules(tables: dict, asked: list[dict]) -> list[Rule]:
    """The answers as rules, for every column in the order Verity uses them. Checked again here, because this decides what is read."""
    said, out = {q["key"]: q["decision"] for q in asked}, []
    for d, table in tables.items():
        names = [c["name"] for c in table["columns"]]
        for column in CHECKS["datasets"][d]["columns"]:
            if column in names:
                steps, origin = [{"op": "take_column", "detects": f"the column “{column}”", "does": f"use it as {column}", "sources": [f"c{names.index(column) + 1}"]}], "system"
            else:
                choice = offers(d, column, table).get((said.get(f"{d}.{column}:column") or {}).get("choice"))
                if choice is None:
                    raise ValueError("an answer names a column that wasn't offered")
                steps, origin = choice["steps"], "person"
            for step in steps:
                out.append(Rule(id=f"C{len(out) + 1:02d}", origin=origin, dataset=d, column=column, category="column", reason="its name is exact" if origin == "system" else "your answer",
                                confidence=1, severity="low", expected=table["rows"], quarantines=False, validated_by=f"{d}.found_in_original", **step))
        if unread := table["shown"]["notes"].get("unclear"):
            out.append(Rule(id=f"C{len(out) + 1:02d}", origin="system", dataset=d, op="set_aside_unread", category="unread", detects="the row can be put into columns in more than one way, or in none",
                            does="set the row aside with its whole text", reason="which value belongs to which column can only be guessed", confidence=1, severity="high", expected=unread, quarantines=True, validated_by=f"{d}.nothing_dropped"))
    return out


def notes(tables: dict, chosen: list[Rule]) -> list[dict]:
    """What a person should see before approving: columns nobody uses, and one column used twice."""
    out = []
    for d, table in tables.items():
        used = [(s, r) for r in chosen if r.dataset == d and r.op == "take_column" for s in r.sources]
        for source in dict.fromkeys(s for s, _ in used):
            if len(twice := [r.column for s, r in used if s == source]) > 1:
                out.append({"dataset": d, "column": " and ".join(twice), "what": f"rows take both from the same column, “{table['columns'][int(source[1:]) - 1]['name']}”", "count": table["rows"]})
    return out


def unused(table: dict, dataset: str, chosen: list[Rule]) -> list[str]:
    used = {s for r in chosen if r.dataset == dataset for s in r.sources or []}
    return [c["name"] for i, c in enumerate(table["columns"], 1) if f"c{i}" not in used]
