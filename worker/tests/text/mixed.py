"""Mixes everything that can be odd about a text file, by chance but the same every time: python mixed.py development|fresh

Two worlds share no column names, no words and no seeds. The reader may be changed because of `development`. `fresh` was made and frozen after the
last change, run once, and nothing may be changed because of it. The right answer comes from the table that a file was made of, never from a reader.
"""
import json
import random
import sys
from pathlib import Path

LETTERS = "abcdefghijklmnopqrstuvwxyz"


def pick(*words):
    return lambda r, i: r.choice(words)


def date(r, i):
    return f"20{r.randint(15, 25)}-{r.randint(1, 12):02d}-{r.randint(1, 28):02d}"


# column: (kind, how a value is made). Two values of one kind look alike. Some words are used in two columns.
WORLDS = {
    "development": (4100, [
        ("customers", {"Client": ("code", lambda r, i: f"C{i:05d}"), "Years": ("small", lambda r, i: str(r.randint(18, 90))), "Sex": ("sex", pick("male", "female")), "Area": ("area", pick("North", "South", "East", "West")), "Since": ("date", date), "Town": ("text", pick("Kathmandu", "Pokhara", "Butwal", "Dharan", "Hetauda"))}),
        ("policies", {"Policy no": ("code", lambda r, i: f"P{i:06d}"), "Client no": ("code2", lambda r, i: f"C{r.randint(1, 99999):05d}"), "Cover": ("cover", pick("motor", "home", "life", "health")), "Price": ("money", lambda r, i: f"{r.randint(200, 990)}.{r.randint(10, 99)}"), "Begin": ("date", date), "End": ("date", date)}),
        ("customers", {"First": ("text", pick("Asha", "Hari", "Maya", "Sita", "Tara", "Uma")), "City": ("text", pick("Kathmandu", "Pokhara", "Tara", "Dharan")), "Sex": ("sex", pick("male", "female")), "Area": ("area", pick("North", "South", "East", "West")), "Kind": ("cover", pick("motor", "home", "life", "health"))}),
    ], ["Customer list", "Printed on Monday", "Branch: Butwal; all clients", "For internal use, do not copy"], ["Total", "End of list", "Grand total: {n}", "Checked by Hari"]),
    "fresh": (90210, [
        ("claims", {"Case": ("code", lambda r, i: f"CL{i:06d}"), "Contract": ("code2", lambda r, i: f"P{r.randint(1, 999999):06d}"), "Reported": ("date", date), "Sum claimed": ("money", lambda r, i: f"{r.randint(50, 9000)}.{r.randint(10, 99)}"), "Decision": ("state", pick("paid", "open", "rejected")), "Handler": ("text", pick("Ward", "Okafor", "Silva", "Novak", "Haddad", "Meyer"))}),
        ("customers", {"Member": ("code", lambda r, i: f"C{i:05d}"), "Surname": ("text", pick("Ward", "Okafor", "Silva", "Novak", "Haddad")), "Given name": ("text", pick("Lena", "Omar", "Ruth", "Rowan", "Silva")), "Age now": ("small", lambda r, i: str(r.randint(18, 95))), "M/F": ("sex", pick("F", "M")), "Zone": ("area", pick("north", "south", "east", "west")), "Joined on": ("date", date)}),
        ("customers", {"Given name": ("text", pick("Lena", "Omar", "Ruth", "Rowan", "Silva")), "Village": ("text", pick("Alder", "Birch", "Cedar", "Rowan")), "M/F": ("sex", pick("F", "M")), "Zone": ("area", pick("north", "south", "east", "west")), "Plan": ("cover", pick("car", "house", "life", "care"))}),
    ], ["CLAIMS AND MEMBERS", "as of 31 January 2025", "Office: Harbour Road, second floor", "Page 1 | confidential"], ["Totals", "*** end of report ***", "Sum: {n}", "Prepared by the night shift"]),
}
SEPARATORS = {"comma": ",", "semicolon": ";", "tab": "\t", "bar": "|", "airy bar": " | ", "airy semicolon": " ; ", "caret": "^", "tilde": "~", "two spaces": "  ", "lined up": None}


def places(columns: list[tuple[str, set]], left: list[tuple[str, str]]) -> int:
    """In how many ways these values fit into the columns, in their order. A word fits only where it is used in this file."""
    ways = [1] + [0] * len(left)
    for kind, seen in columns:
        for i in range(len(left), 0, -1):
            ways[i] += ways[i - 1] * (left[i - 1][0] == kind and (kind != "text" or left[i - 1][1] in seen))
    return ways[-1]


def file(r: random.Random, number: int, tables: list, tops: list, ends: list) -> dict:
    dataset, columns = r.choice(tables)
    names, kinds = list(columns), [k for k, _ in columns.values()]
    how, n = r.choice(list(SEPARATORS)), r.choice([12, 30, 45, 60])
    sep, named = SEPARATORS[how], r.random() > 0.25
    rows = [[make(r, i) for _, make in columns.values()] for i in range(1, n + 1)]
    seen = list(zip(kinds, map(set, zip(*rows))))
    widths = [max(len(v) for v in [name, *col]) + r.randint(2, 5) for name, *col in zip(names, *rows)]

    def write(cells: list[str]) -> str:
        if how == "lined up":
            return "".join(c.ljust(w) for c, w in zip(cells, widths)).rstrip()
        if how == "two spaces":
            return "".join(c + " " * r.randint(2, 6) for c in cells).rstrip()
        return sep.join(cells)

    told, lines, answers = [how, "names" if named else "no names"], [], []
    if r.random() < 0.35:
        lines += r.sample(tops, r.randint(1, 2))
        answers += [] if named else [None] * len(lines)  # without names, nothing says where the table begins, so a title is a row to set aside
        lines += [""] if r.random() < 0.5 else []
        told.append("title")
    if named:
        lines.append(write(names))
    if named and r.random() < 0.2:
        lines.append("-" * 40)
        told.append("line")
    odd = r.choice([0, 0, 0.05, 0.12])
    for i, row in enumerate(rows):
        line, answer = write(row), row
        if how != "lined up" and r.random() < odd:
            what = r.choice(["missing", "missing", "extra", "cut", "wrapped", "other", "quotation", "junk"])
            if what == "missing":
                gone = sorted(r.sample(range(len(row)), r.choice([1, 1, 2])))
                left = [j for j in range(len(row)) if j not in gone]
                line = write([row[j] for j in left])
                answer = ["" if j in gone else v for j, v in enumerate(row)] if places(seen, [(kinds[j], row[j]) for j in left]) == 1 else None
            elif what == "extra":
                more = r.choice(["checked", "see letter", "x"])
                line, answer = write([*row, more]), {"values": row, "extra": [more]}
            elif what == "cut":  # half a row could be anything
                line, answer = write(row[:2]), None
            elif what == "wrapped" and how not in ("two spaces",) and kinds[0] == "code":
                at = r.randint(2, len(row) - 2)
                line = sep.join(row[:at]) + sep.rstrip(" ") + "\n" + sep.join(row[at:])
            elif what == "other" and how in ("comma", "semicolon", "tab", "bar", "caret", "tilde"):
                line = r.choice([s for s in ",;\t|" if s != sep]).join(row)
            elif what == "quotation":
                at = r.randrange(len(row))
                line = write([('"' if j == at else "") + v for j, v in enumerate(row)])
            elif what == "junk":
                line, answer = r.choice(["#### error 17 ####", "see the other list", "?"]), None
            else:
                what = ""
            told += [what] if what and what not in told else []
        lines.append(line)
        answers.append(answer)
        if named and how != "lined up" and r.random() < 0.01:
            lines.append(write(names))
            answers.append(None)
            told.append("names again")
        if r.random() < 0.03:
            lines.append(r.choice(["", "-" * 30, "=" * 12]))
    if r.random() < 0.3:
        end = r.choice(ends).format(n=n)
        lines.append(end)
        answers.append(None)
        told.append("last line")
    return {"name": f"{number:03} " + ", ".join(told), "dataset": dataset, "text": "\n".join(lines) + "\n", "columns": names if named else [f"Column {i}" for i in range(1, len(names) + 1)],
            "rows": [{"unclear": "no single right reading"} if a is None else a for a in answers]}


def made(world: str, count: int = 120) -> list[dict]:
    seed, *rest = WORLDS[world]
    return [file(random.Random(seed + i), i, *rest) for i in range(count)]


if __name__ == "__main__":
    Path(sys.argv[2]).write_text(json.dumps(made(sys.argv[1]), ensure_ascii=False, indent=0) + "\n", encoding="utf-8")
