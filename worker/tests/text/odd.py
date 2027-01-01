"""Tables as programs print them: lined up to the left, right or middle, drawn with signs, indented, with page headings: python odd.py development|fresh|last <file>

As in mixed.py, the worlds share no seeds and hardly any names or words. The reader may be changed because of `development`. `fresh` was frozen before its first run,
which found two files with a name cut in two. The reader was changed for that, so `fresh` proves nothing any more. `last` was frozen after that change, before its only
run that counts. The right answer comes from the table that a file was made of, never from a reader.
"""
import json
import random
import sys
from pathlib import Path


def pick(*words):
    return lambda r, i: r.choice(words)


def date(r, i):
    return f"20{r.randint(15, 25)}-{r.randint(1, 12):02d}-{r.randint(1, 28):02d}"


def number(low, high, decimals=False):
    return lambda r, i: f"{r.randint(low, high)}" + (f".{r.randint(0, 99):02d}" if decimals else "")


WORLDS = {
    "development": (7300, [
        ("customers", {"Client no": lambda r, i: f"C{i:05d}", "Age": number(18, 99), "Sex": pick("male", "female"), "Region": pick("North", "South", "East", "West"), "Joined": date}),
        ("policies", {"Policy no": lambda r, i: f"P{i:06d}", "Holder": pick("Asha Rai", "Hari Karki", "Maya Lama", "Uma Oli", "Sita Gurung"), "Cover": pick("motor", "home", "life"), "Premium": number(90, 9999, True), "Start": date, "End": date}),
        ("claims", {"Claim": lambda r, i: f"CL{i:06d}", "Policy": lambda r, i: f"P{r.randint(1, 999999):06d}", "Amount": number(5, 90000), "State": pick("open", "paid", "rejected")}),
    ], ["Client report", "Printed on Monday", "Butwal office"], ["Total", "End of list"], "see file"),
    "fresh": (88100, [
        ("claims", {"Case ref": lambda r, i: f"CL{i:06d}", "Contract ref": lambda r, i: f"P{r.randint(1, 999999):06d}", "Day": date, "Loss": number(40, 250000, True), "Stage": pick("new", "settled", "refused", "waiting")}),
        ("customers", {"Member": lambda r, i: f"C{i:05d}", "Full name": pick("Lena Ward", "Omar Haddad", "Ruth Novak", "Bo Silva", "Ines Okafor"), "M/F": pick("F", "M"), "Yrs": number(1, 104), "Zone": pick("north", "south", "central"), "Since": date}),
        ("policies", {"Contract ref": lambda r, i: f"P{i:06d}", "Member": lambda r, i: f"C{r.randint(1, 99999):05d}", "Kind": pick("travel", "motor", "health", "pet"), "Yearly": number(8, 30000, True), "From": date}),
    ], ["NIGHTLY EXTRACT", "as of 31 January 2025", "Harbour Road branch"], ["Totals", "*** end of report ***"], "cont. overleaf"),
    "last": (512000, [
        ("policies", {"Agreement": lambda r, i: f"P{i:06d}", "Insured person": pick("Tom Berg", "Alexandra Lind", "Wu Chen", "Mary-Ann Stone", "Ali Reza Khan"), "Line": pick("fire", "marine", "crop", "household"), "Due per year": number(15, 120000, True), "First day": date, "Last day": date}),
        ("claims", {"Loss no.": lambda r, i: f"CL{i:06d}", "Agreement": lambda r, i: f"P{r.randint(1, 999999):06d}", "Reported on": date, "Sum": number(1, 999999), "Outcome": pick("accepted", "denied", "in review", "closed")}),
        ("customers", {"Person ID": lambda r, i: f"C{i:05d}", "Years": number(0, 101), "Gender": pick("woman", "man", "other"), "Home town": pick("Oslo", "Port Louis", "Graz", "San Jose", "Nairobi"), "With us since": date}),
    ], ["Quarter 3 overview", "Department of Records, 14 March 2024", "Internal use only"], ["Number of lines:", "Grand total", "-- end --"], "please turn over"),
}
BORDERS = {"ascii": "|-+", "thin": "\u2502\u2500\u253c", "thick": "\u2503\u2501\u254b", "double": "\u2551\u2550\u256c"}


def file(r: random.Random, number: int, tables: list, tops: list, ends: list, more: str) -> dict:
    dataset, columns = r.choice(tables)
    names, n = list(columns), r.choice([12, 25, 40, 70])
    how = r.choice(["lined up", "lined up", "lined up", "lined up", "drawn", "drawn", "drawn, a line between all rows", "markdown", "colons", "double signs"])
    rows = [[make(r, i) for make in columns.values()] for i in range(1, n + 1)]
    sides, told = [r.choice("<<>^") for _ in names], [how]
    lined = how == "lined up"
    gone = r.choice([0, 0, 0.06]) if how != "colons" else 0
    for row in rows:
        if r.random() < gone:
            row[r.randrange(1, len(row))] = ""
            told += [] if "gaps" in told else ["gaps"]
    widths, pad = [max(map(len, [name, *col])) for name, *col in zip(names, *rows)], r.choice([1, 1, 2, 3])
    even = lambda cells: [f"{c:{s}{w}}" for c, s, w in zip(cells, sides, widths)]
    indent = " " * r.choice([0, 0, 4]) if lined else ""
    if lined:
        told.append(f"{pad} apart, {''.join(sides)}")
    sign, flat, cross = BORDERS[kind := r.choice(list(BORDERS)) if how.startswith("drawn") else "ascii"]
    told += [kind] if how.startswith("drawn") else []
    write = {"lined up": lambda c: (indent + (" " * pad).join(even(c))).rstrip(), "markdown": lambda c: "| " + " | ".join(c) + " |", "colons": ":".join, "double signs": lambda c: "||".join(c)}.get(how, lambda c: sign + sign.join(f" {x} " for x in even(c)) + sign)
    rule = cross + cross.join(flat * (w + 2) for w in widths) + cross
    lines, answers = [], []
    if how != "colons" and r.random() < 0.3:
        lines += r.sample(tops, r.randint(1, 2)) + [""]
        told.append("title")
    lines += [rule] if how.startswith("drawn") else []
    lines.append(write(names))
    lines += [rule] if how.startswith("drawn") else ["|" + "|".join(r.choice([":---", "---:", "---"]) for _ in names) + "|"] if how == "markdown" else ["-" * 50] if lined and r.random() < 0.3 else []
    pages, goes_on = how != "colons" and r.random() < 0.2, lined and r.random() < 0.25
    for i, row in enumerate(rows):
        lines.append(write(row))
        answers.append(row)
        if goes_on and i % 17 == 8:  # the rest of a value below it: neither line can be read for sure
            at = r.randrange(1, len(names))
            lines.append(indent + " " * (sum(widths[:at]) + pad * at) + more)
            answers[-1:] = [None, None]
            told += [] if "goes on" in told else ["goes on"]
        if how == "drawn, a line between all rows":
            lines.append(rule)
        if pages and i % 20 == 19 and i + 1 < n:
            lines += ["", write(names)]
            answers.append(None)
            told += [] if "names again" in told else ["names again"]
    lines += [rule] if how == "drawn" else []
    if how != "colons" and r.random() < 0.25:
        lines.append(r.choice(ends))
        answers.append(None)
        told.append("last line")
    return {"name": f"{number:03} " + ", ".join(told), "dataset": dataset, "text": "\n".join(lines) + "\n", "columns": names,
            "rows": [{"unclear": "no single right reading"} if a is None else a for a in answers]}


def made(world: str, count: int = 120) -> list[dict]:
    seed, *rest = WORLDS[world]
    return [file(random.Random(seed + i), i, *rest) for i in range(count)]


if __name__ == "__main__":
    Path(sys.argv[2]).write_text(json.dumps(made(sys.argv[1]), ensure_ascii=False, indent=0) + "\n", encoding="utf-8")
