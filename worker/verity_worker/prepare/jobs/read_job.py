"""Turns a file that isn't a CSV with Verity's own columns into a plain table. Trusted code, in a container of its own, because it reads untrusted files.

In: /in/<dataset>.csv (the original, whatever its format), /rules/formats.json. Out: /out/<dataset>.csv, /out/tables.json.

The table has the columns c1, c2, ... in place of the file's own names, so no name from a file ever reaches Spark or a script. `line` is
where the record starts, and `at` says where every value stands in the original ("start:end", or "-" for none). audit_job.py looks each
value up there again. No value is changed, added or guessed. Whatever doesn't fit the format ends the job.
"""
import csv
import json
import re
from bisect import bisect_right
from collections import Counter
from pathlib import Path

NUMBER = r"-?[£$€]? ?(?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]{1,3}(?:\.[0-9]{3})+|[0-9]+)(?:[.,][0-9]+)? ?[£$€]?"
LOOKS = {"integer": re.compile(r"-?[0-9]{1,9}"), "number": re.compile(NUMBER),
         "date": re.compile(r"[0-9]{4}[-/][0-9]{2}[-/][0-9]{2}|[0-9]{1,2} [A-Za-z]{3} [0-9]{4}|[A-Za-z]{3} [0-9]{1,2}, [0-9]{4}|[0-9]{2}([-/])[0-9]{2}\1[0-9]{4}")}
SPLITS = ("/", "|", ";", ",", "-", " ")


def refuse(text: str, at: int, why: str):
    raise SystemExit(f"line {text.count(chr(10), 0, at) + 1}: {why}")  # a place, never a value


def trimmed(text: str, start: int, end: int) -> tuple[str, int, int]:
    value = text[start:end]
    start += len(value) - len(value.lstrip())
    return value.strip(), start, start + len(value.strip())


def delimited(text: str, separator: str):
    """Rows of values with their places. The first row holds the names."""
    space = "[ ]*" if separator == "\t" else "[ \t]*"
    quoted, plain, end = re.compile(space + r'"([^"]*(?:""[^"]*)*)"' + space), re.compile(f"[^{re.escape(separator)}\r\n]*"), len(text)
    at, names = 0, None
    while at < end:
        start, row = at, []
        while True:
            if m := quoted.match(text, at):
                if m.end() < end and text[m.end()] not in (separator, "\r", "\n"):
                    refuse(text, at, "a quotation mark isn't closed properly")
                row.append((m[1].replace('""', '"').strip(), m.start(1), m.end(1)))
            else:
                m = plain.match(text, at)
                row.append(trimmed(text, m.start(), m.end()))
                if row[-1][0].startswith('"'):
                    refuse(text, at, "a quotation mark is never closed")
            at = m.end()
            if at == end or text[at] != separator:
                break
            at += 1
        at += 2 if text.startswith("\r\n", at) else 1
        if len(row) == 1 and not row[0][0]:
            continue  # a blank line
        if names is None:
            names = [name for name, _, _ in row]
        elif len(row) != len(names):
            refuse(text, start, "another number of values than the header has")
        else:
            yield start, dict(zip(names, row))


READERS = {"delimited": lambda text, how: delimited(text, how["separator"])}


def similar(value: str, target: str) -> bool:
    a, b = re.sub("[^a-z]", "", value.lower()), target.lower()
    return re.fullmatch(r"[A-Za-z]+\.?", value) is not None and (a.startswith(b) or b.startswith(a))


def fits(value: str, kinds: dict) -> list[str]:
    """Which kinds of value this could be. It only helps a person choose: nothing is decided by it."""
    return [name for name, spec in kinds.items() if (LOOKS[spec].fullmatch(value) if isinstance(spec, str) else spec.search(value) if isinstance(spec, re.Pattern)
                                                     else any(similar(value, v) for v in spec))]


def kinds_of(columns: dict) -> dict:
    """One entry for each kind of value the dataset holds: a pattern for an id, the allowed words for a category."""
    return {c: re.compile(f"(?<![A-Za-z0-9]){s['pattern'].strip('^$')}(?![A-Za-z0-9])") if s["kind"] == "id" else s["values"] if s["kind"] == "category" else s["kind"]
            for c, s in columns.items()}


def main() -> None:
    formats, checks = json.loads(Path("/rules/formats.json").read_text()), json.loads(Path("/rules/context.json").read_text())["checks"]["datasets"]
    tables = {}
    for dataset, how in formats.items():
        text = Path(f"/in/{dataset}.csv").read_bytes().decode("utf-8-sig")
        lines = [m.start() for m in re.finditer("\n", text)]
        records = list(READERS[how["kind"]](text, how))
        names = [*dict.fromkeys(name for _, record in records for name in record)]
        counts, filled = {n: Counter() for n in names}, Counter()
        with open(f"/out/{dataset}.csv", "w", newline="", encoding="utf-8") as f:
            table = csv.writer(f, lineterminator="\n")
            table.writerow(["line", "at", *(f"c{i}" for i in range(1, len(names) + 1))])
            for start, record in records:
                row = [record.get(n) or ("", 0, 0) for n in names]
                table.writerow([bisect_right(lines, start - 1) + 1, " ".join(f"{a}:{b}" if v else "-" for v, a, b in row), *(v for v, _, _ in row)])
                filled[tuple(i for i, (v, _, _) in enumerate(row) if v)] += 1
                for name, (value, _, _) in zip(names, row):
                    if value:
                        counts[name][value] += 1

        kinds, columns = kinds_of(checks[dataset]["columns"]), []
        for name in names:
            seen = counts[name]
            about = {"name": name, "filled": sum(seen.values()), "fits": Counter(), "splits": []}
            for value, n in seen.items():
                about["fits"].update(dict.fromkeys(fits(value, kinds), n))
            for separator in SPLITS:
                halves = [([p.strip() for p in value.split(separator)], n) for value, n in seen.items()]
                two = [(p, n) for p, n in halves if len(p) == 2 and all(p)]
                if two and sum(n for _, n in two) >= 0.9 * about["filled"]:
                    parts = [Counter(), Counter()]
                    for pair, n in two:
                        for part, value in zip(parts, pair):
                            part.update(dict.fromkeys(fits(value, kinds), n))
                    about["splits"].append({"separator": separator, "parts": parts})
            columns.append(about)
        # Pairs of columns of which no record fills both, such as two names for the same thing.
        both = {pair for group in filled for i, a in enumerate(group) for pair in ((a, b) for b in group[i + 1:])}
        apart = [[a, b] for a in range(len(names)) for b in range(a + 1, len(names)) if (a, b) not in both and columns[a]["filled"] and columns[b]["filled"]]
        tables[dataset] = {"rows": len(records), "columns": columns, "apart": apart}
    Path("/out/tables.json").write_text(json.dumps(tables))


if __name__ == "__main__":
    main()
