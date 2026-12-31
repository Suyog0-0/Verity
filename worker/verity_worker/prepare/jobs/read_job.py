"""Turns a file that isn't a CSV with Verity's own columns into a plain table. Trusted code, in a container of its own, because it reads untrusted files.

In: /in/<dataset>.csv (the original, whatever its format), /rules/formats.json. Out: /out/<dataset>.csv, /out/tables.json.

The table has the columns c1, c2, ... in place of the file's own names, so no name from a file ever reaches Spark or a script. `line` is
where the record starts, and `at` says where every value stands in the original ("start:end", or "-" for none). audit_job.py looks each
value up there again. No value is changed, added or guessed. Whatever doesn't fit the format ends the job, unless the API already found that
some lines don't fit: then uneven.py reads them, and each of those rows has a `note` and its whole text (`raw`) in two more columns.
"""
import csv
import json
import re
from bisect import bisect_right
from collections import Counter
from json.decoder import scanstring
from pathlib import Path

import uneven

SIGN = "(?:[£$€₹¥]|USD|EUR|GBP|CHF|INR|NPR|JPY|AUD|CAD)?"
NUMBER = rf"-?{SIGN} ?(?:[0-9]{{1,3}}(?:,[0-9]{{3}})+|[0-9]{{1,3}}(?:\.[0-9]{{3}})+|[0-9]{{1,3}}(?:[ \u00a0\u202f'\u2019][0-9]{{3}})+|[0-9]+)(?:[.,][0-9]+)? ?{SIGN}"
LOOKS = {"integer": re.compile(r"-?[0-9]{1,9}"), "number": re.compile(NUMBER),
         "date": re.compile(r"[0-9]{4}([-/])[0-9]{1,2}\1[0-9]{1,2}|[0-9]{1,2}[ -][A-Za-z]{3}[ -][0-9]{4}|[0-9]{1,2} [A-Za-z]{4,9} [0-9]{4}|[A-Za-z]{3,9} [0-9]{1,2}, [0-9]{4}|[0-9]{1,2}([-/.])[0-9]{1,2}\2[0-9]{4}"
                            r"|(?:19|20)[0-9]{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12][0-9]|3[01])|[0-9]{4}-[0-9]{2}-[0-9]{2}[ T][0-9:.]{5,18}Z?")}
SPACE = re.compile(r"[ \t\r\n]*")
PLAIN = re.compile(r"(?:true|false|null|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][-+]?[0-9]+)?)(?![0-9A-Za-z.+-])")
NESTED = 8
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
            while names and not names[-1]:
                names.pop()
        elif len(row) < len(names) or any(value for value, _, _ in row[len(names):]):  # empty ones after the last column say nothing
            refuse(text, start, "another number of values than the header has")
        else:
            yield start, dict(zip(names, row))


def structured(text: str):
    """The records of a JSON file: in one list, one after another, or in a list that is all there is in one object. A nested field is named by its path."""
    skip = lambda at: SPACE.match(text, at).end()

    def expect(sign: str, at: int) -> int:
        if text[at:at + 1] != sign:
            refuse(text, at, "this isn't valid JSON")
        return skip(at + 1)

    def word(at: int) -> tuple[str, int]:
        expect('"', at)
        try:
            return scanstring(text, at + 1)
        except json.JSONDecodeError:
            refuse(text, at, "this isn't valid JSON")

    def fields(at: int, prefix: str, seen: set, out: dict, deep: int) -> int:
        at = expect("{", at)
        while text[at:at + 1] != "}":
            name, end = word(at)
            path = prefix + (json.dumps(name, ensure_ascii=False) if "." in name or '"' in name else name)
            if path in seen:
                refuse(text, at, "a field comes twice in the same record")
            seen.add(path)
            at = expect(":", skip(end))
            if text[at:at + 1] == "{" and deep < NESTED:
                at = fields(at, path + ".", seen, out, deep + 1)
            elif text[at:at + 1] == '"':
                value, end = word(at)
                out[path], at = (value.strip(), at + 1, end - 1), end
            elif m := PLAIN.match(text, at):
                out[path], at = (m[0], at, m.end()) if m[0] != "null" else ("", 0, 0), m.end()
            else:
                refuse(text, at, "a field needs one value, not a list, and not more than 8 levels")
            at = skip(at)
            if text[at:at + 1] != "}":
                at = expect(",", at)
                if text[at:at + 1] == "}":
                    refuse(text, at, "this isn't valid JSON")
        return at + 1

    def record(at: int) -> tuple[int, dict, int]:
        out = {}
        return at, out, skip(fields(at, "", set(), out, 0))

    at, wrapped = skip(0), False
    first = skip(at + 1)
    if text[at:at + 1] == "{" and text[first:first + 1] == '"':  # is its first field a list? Then the object only wraps the records
        after = expect(":", skip(word(first)[1]))
        if text[after:after + 1] == "[":
            at, wrapped = after, True
    if text[at:at + 1] == "[":
        at = expect("[", at)
        while text[at:at + 1] != "]":
            start, out, at = record(at)
            yield start, out
            if text[at:at + 1] != "]":
                at = expect(",", at)
                if text[at:at + 1] == "]":
                    refuse(text, at, "this isn't valid JSON")
        at = skip(at + 1)
        if wrapped:
            at = expect("}", at)
        if at < len(text):
            refuse(text, at, "there is more after the list of records")
    while at < len(text):
        start, out, at = record(at)
        yield start, out


def labelled(text: str, starts: str):
    """Lines like "Label: value". A record ends at a blank line, or starts where the first label comes again, whichever a person or the file settled."""
    begin, out, first = 0, {}, None
    for m in re.finditer(r"([^\r\n]*)(?:\r\n|\r|\n|$)", text):
        line, at, _ = trimmed(text, m.start(1), m.end(1))
        if not line or re.fullmatch(r"([-=_*])\1{2,}", line):
            if starts == "blank" and out:
                yield begin, out
                out = {}
            continue
        name, colon, _ = line.partition(":")
        name = name.strip()
        if not colon or not name:
            refuse(text, at, "a line without a label")
        first = first or name
        if starts == "label" and name == first and out:
            yield begin, out
            out = {}
        if name in out:
            refuse(text, at, "a label comes twice in the same record")
        begin = begin if out else at
        out[name] = trimmed(text, at + line.index(":") + 1, at + len(line))
    if out:
        yield begin, out


READERS = {"delimited": lambda text, how: delimited(text, how["separator"]), "json": lambda text, how: structured(text), "labels": lambda text, how: labelled(text, how["starts"])}


def decoded(raw: bytes) -> str:
    return raw.decode("utf-16" if raw[:2] in (b"\xff\xfe", b"\xfe\xff") else "utf-8-sig")


def reading(text: str, how: dict) -> tuple[list[str], list[tuple], int, int]:
    """The names, the rows [(start, {name: (value, start, end)}, note, (start, end) of the whole row)], how many records there are, and how many fit."""
    if "uneven" in how:
        t = uneven.table(text, how, LOOKS)
        return t["names"], t["rows"], t["records"], t["full"]
    rows = [(start, record, None, None) for start, record in READERS[how["kind"]](text, how)]
    return [*dict.fromkeys(name for _, record, _, _ in rows for name in record)], rows, len(rows), len(rows)


def shown(text: str, how: dict, names: list[str], rows: list[tuple], records: int, full: int, line) -> dict:
    """What a person sees of a file before anything is cleaned: its first rows, and examples of every kind of row that didn't fit. Long texts are cut."""
    short = lambda value, most=40: value if len(value) <= most else value[:most - 1] + "\u2026"
    values = lambda record: [short((record.get(n) or ("",))[0]) for n in names[:12]]
    odd, notes = [], Counter(note for _, _, note, _ in rows if note)
    for start, record, note, span in rows:
        if note and sum(o["note"] == note for o in odd) < 3:
            odd.append({"line": line(start), "note": note, "raw": short(text[span[0]:span[1]], 200), "values": values(record)})
    return {"names": [short(n) for n in names[:12]], "more": max(0, len(names) - 12), "records": records, "full": full, "above": how.get("line", 1) - 1, "named": how.get("names", True),
            "sample": [values(record) for _, record, note, _ in rows if note != "unclear"][:5], "notes": dict(notes), "odd": odd}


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
        text = decoded(Path(f"/in/{dataset}.csv").read_bytes())
        lines = [m.start() for m in re.finditer("\r\n|\n|\r", text)]
        line = lambda start: bisect_right(lines, start - 1) + 1
        names, rows, records, full = reading(text, how)
        odd = any(note for _, _, note, _ in rows)
        counts, filled = {n: Counter() for n in names}, Counter()
        with open(f"/out/{dataset}.csv", "w", newline="", encoding="utf-8") as f:
            table = csv.writer(f, lineterminator="\n")
            table.writerow(["line", "at", *(f"c{i}" for i in range(1, len(names) + 1)), *(["note", "raw"] if odd else [])])
            for start, record, note, span in rows:
                row = [record.get(n) or ("", 0, 0) for n in names]
                more = [(note or "", 0, 0), (text[slice(*span)].strip(), *span) if note else ("", 0, 0)] if odd else []
                table.writerow([line(start), " ".join(f"{a}:{b}" if v and b else "-" for v, a, b in [*row, *more]), *(v for v, _, _ in [*row, *more])])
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
        tables[dataset] = {"rows": len(rows), "records": records, "columns": columns, "apart": apart, "shown": shown(text, how, names, rows, records, full, line)}
    Path("/out/tables.json").write_text(json.dumps(tables))


if __name__ == "__main__":
    main()
