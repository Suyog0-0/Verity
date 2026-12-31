"""Reads text in which not every line fits the table: rows with too few or too many values, another separator, a quotation mark that is never closed.

The API found how the file is laid out (TextCheck.cs), and this reads it. A row that doesn't fit is put into columns only if there is exactly
one way to do it in which every value looks like the others of its column. Otherwise the row is kept as it is written, and set aside. No
value is made up, and none is left out without a word: such a row carries a note, and its whole text.
"""
import re
from bisect import bisect_right
from collections import Counter
from typing import NamedTuple

LINE = re.compile(r"([^\r\n]*)(\r\n|\r|\n|$)")
DRAWN = re.compile(r"[\s|+:=_*-]*[-=_*]{3}[\s|+:=_*-]*")  # a line that only draws the table
MOST_LINES, MOST_TEXT = 20, 20_000  # of one value over several lines. The same limits as in TextCheck.cs, or the two would count other records
OTHERS = ",;\t|"
ENOUGH = 5  # full rows, before anything is learned from them
WORDS = re.compile(r"[^\W\d_]+(?:[ .'\u2019-]+[^\W\d_]+)*[.]?")
LETTER = re.compile(r"[^\W\d_]")
CODE = re.compile(r"([A-Za-z]{1,4})[ _.-]?([0-9]+)")
TOTAL = re.compile(r"(?:grand |sub[- ]?)?(?:totals?|sum)\b", re.I)  # Total() in CsvCheck.cs sends a file here because of such a line
NOTES = ("missing", "together", "extra", "separator", "wrapped", "quotation", "overlap", "unclear")


class Cell(NamedTuple):
    value: str
    start: int
    end: int


class Record(NamedTuple):
    start: int
    end: int
    cells: list
    fits: bool  # it has as many values as the table has columns, and its quotation marks are right


NOTHING = Cell("", 0, 0)


def cell(text: str, start: int, end: int) -> Cell:
    piece = text[start:end]
    start += len(piece) - len(piece.lstrip())
    return Cell(piece.strip(), start, start + len(piece.strip()))


class Splitter:
    def __init__(self, separator: str, escape: bool = False):
        self.spaces, self.escape = separator.isspace() and separator != "\t", escape
        between = {" ": "[ \t]+", "  ": "[ \t]{2,}|\t"}.get(separator, re.escape(separator))
        self.between, blank = re.compile(between), "(?:(?!" + between + ")[ \t])*"
        self.quoted = re.compile(blank + ('"((?:[^"\\\\]|""|\\\\.)*+)"' if escape else '"((?:[^"]|"")*+)"') + blank, re.S)
        self.plain = re.compile("(?:" + (r"\\.|" if escape else "") + "(?!" + between + ")[^\r\n])*")
        self.opens = re.compile(blank + '"')

    def split(self, text: str, at: int, end: int, literal: bool = False) -> tuple[list[Cell], bool, bool]:
        """The values between two places. Then whether that worked, and whether a quotation mark is still open."""
        cells = []
        while True:
            if not literal and self.opens.match(text, at, end):
                m = self.quoted.match(text, at, end)
                if not m or m.end() < end and not self.between.match(text, m.end(), end):
                    return cells, False, not m
                cells.append(cell(text, m.start(1), m.end(1))._replace(value=self.said(m[1], True)))
            else:
                m = self.plain.match(text, at, end)
                found = cell(text, at, m.end())
                cells.append(found._replace(value=self.said(found.value)) if self.escape else found)
            at = m.end()
            if at >= end or not (gap := self.between.match(text, at, end)):
                return cells, True, False
            at = gap.end()

    def said(self, piece: str, quoted: bool = False) -> str:
        if self.escape:
            piece = re.sub(r"\\(.)", r"\1", piece, flags=re.S)
        return (piece.replace('""', '"') if quoted else piece).strip()


def lines(text: str) -> list[tuple[int, int, int]]:
    """Number, start and end of every line that says something."""
    out, number = [], 0
    for m in LINE.finditer(text):
        number += 1
        if m[1].strip() and not DRAWN.fullmatch(m[1]):
            out.append((number, m.start(1), m.end(1)))
    return out


def separated(text: str, how: dict) -> tuple[list[Cell], list[Record]]:
    """The names, and every record after them. A record that isn't right costs its first line only: the next line starts a new one."""
    by, width, places = Splitter(how["separator"], how.get("escape", False)), how["width"], [p for p in lines(text) if p[0] >= how["line"]]
    out, i = [], 0
    while i < len(places):
        number, start, end = places[i]
        if by.spaces:
            start, end = (lambda c: (c.start, c.end))(cell(text, start, end))
        cells, right, still_open = by.split(text, start, end)
        last = i
        while still_open and last + 1 < len(places) and places[last + 1][0] - number < MOST_LINES and places[last + 1][2] - start <= MOST_TEXT:
            last += 1
            if '"' in text[places[last][1]:places[last][2]]:
                cells, right, still_open = by.split(text, start, places[last][2])
        if right and any(len(by.split(text, a, b, literal=True)[0]) >= width for _, a, b in places[i + 1:last + 1]):
            cells, right, i, end = [NOTHING], False, last + 1, places[last][2]  # whole rows between two quotation marks: one of the marks is a slip
        elif right:
            i, end = last + 1, places[last][2] if last > i else end
        else:
            cells, i = by.split(text, start, end, literal=True)[0], i + 1
        out.append(Record(start, end, cells, right and (len(cells) == width or len(cells) > width and not any(c.value for c in cells[width:]))))
    return (out[0].cells, out[1:]) if how["names"] else ([NOTHING] * width, out)


def aligned(text: str, how: dict) -> tuple[list[Cell], list[Record]]:
    """Columns that begin at the same place in every line. A value may reach into the gap beside its column, but not touch the next one."""
    places, starts, ends, wide = [p for p in lines(text) if p[0] >= how["line"]], how["starts"], how["ends"], Splitter("  ")
    out = []
    for _, start, end in places:
        edges, right = [], True  # where each column really begins and ends in this line
        for left, after in zip([0, *ends], [*starts, None]):
            if after is None:
                break
            gap = text[min(start + left, end):min(start + after, end)]
            if not gap.strip():
                edges.append((start + left, start + after))
                continue
            head = len(re.match(r"\S*", gap)[0])
            tail = len(re.search(r"\S*$", gap)[0]) if start + after < end and text[start + after].strip() else 0
            touches = left and start + left - 1 < end and text[start + left - 1].strip()
            right &= head + tail < len(gap) and not gap[head:len(gap) - tail].strip() and bool(not head or touches)
            edges.append((start + left + head, start + after - tail))
        cells = [cell(text, min(a, end), min(b, end)) for (_, a), (b, _) in zip(edges, [*edges[1:], (end, end)])]
        right = right and not any("  " in c.value for c in cells)  # something more stands after a value
        out.append(Record(start, end, cells if right else wide.split(text, start, end)[0], right))
    return (out[0].cells, out[1:]) if how["names"] else ([NOTHING] * how["width"], out)


def shape(value: str, looks: dict) -> str:
    """What a value looks like: C00012 is C99999, 2020-01-31 is 9999-99-99, 450.10 is 9.99, and every run of words is a. So an id, a date or an amount that was cut off looks different."""
    if m := CODE.fullmatch(value):
        return m[1].upper() + "9" * len(m[2])
    if m := re.fullmatch(r"-?[0-9]+([.,][0-9]+)?", value):
        return "9" + re.sub("[0-9]", "9", m[1] or "")
    if looks["date"].fullmatch(value):
        return re.sub("[0-9]", "9", WORDS.sub("a", value))
    return re.sub("[0-9]+", "9", WORDS.sub("a", value))


class Column:
    """What the full rows say about a column."""

    def __init__(self, values: list[str], looks: dict):
        filled = [v for v in values if v]
        self.blank, seen = len(filled) < len(values), Counter(filled)
        self.seen = sorted(seen)
        self.words = set(seen) if len(filled) >= 20 and 4 * len(seen) <= len(filled) and len(seen) <= 12 and any(map(LETTER.search, seen)) else None
        shapes = Counter(shape(v, looks) for v in filled)
        self.shapes = {s for s, n in shapes.items() if 100 * n >= len(filled) and (n > 1 or len(filled) < 10)}
        self.usual = {s for s, n in shapes.items() if 10 * n >= len(filled) and (n > 1 or len(filled) < 10)}
        most = lambda test, share=0.8: bool(filled) and sum(1 for v in filled if test(v)) >= share * len(filled)
        self.kind, self.looks = next((k for k in ("date", "number") if most(looks[k].fullmatch)), None), looks
        self.small = most(re.compile("[0-9]{1,3}").fullmatch)  # 34,120 is no age that was written with a comma
        self.strict = most(CODE.fullmatch)
        self.letters = {CODE.fullmatch(v)[1].upper() for v in filled if CODE.fullmatch(v)} if self.strict else set()
        self.text = not self.kind and self.words is None and not self.strict and most(LETTER.search, 0.5)

    def takes(self, value: str) -> bool:
        return self.blank if not value else value in self.words if self.words is not None else shape(value, self.looks) in self.shapes

    def begins(self, piece: str) -> bool:
        """A longer value of this column begins like this."""
        at = bisect_right(self.seen, piece)
        return at < len(self.seen) and self.seen[at].startswith(piece)

    def holds_words(self) -> bool:
        return self.text or self.words is not None

    def takes_together(self, value: str) -> bool:
        """Several pieces that were one value: words, or a number or a date that is written with the separator."""
        return not self.small and bool(self.looks[self.kind].fullmatch(value)) if self.kind else self.text and bool(LETTER.search(value))


def placed(cells: list, columns: list[Column]) -> list[tuple]:
    """Every way to put these values into the columns, in their order, with the others left empty. It stops at two: one is right, more is a guess."""
    out = []

    def go(i: int, j: int, row: tuple) -> None:
        if len(out) > 1:
            return
        if i == len(cells):
            out.append(row + (NOTHING,) * (len(columns) - j))
        elif can[i][j]:
            if columns[j].takes(cells[i].value):
                go(i + 1, j + 1, (*row, cells[i]))
            go(i, j + 1, (*row, NOTHING))

    can = [[False] * (len(columns) + 1) for _ in cells] + [[True] * (len(columns) + 1)]
    for i in range(len(cells) - 1, -1, -1):
        for j in range(len(columns) - 1, -1, -1):
            can[i][j] = can[i][j + 1] or columns[j].takes(cells[i].value) and can[i + 1][j + 1]
    go(0, 0, ())
    return out


class Mender:
    def __init__(self, text: str, how: dict, full: list[Record], looks: dict):
        self.text, self.how, self.width = text, how, how["width"]
        self.columns = [Column([r.cells[i].value for r in full], looks) for i in range(self.width)] if len(full) >= ENOUGH else None
        self.words_between = how["kind"] == "delimited" and how["separator"].isspace() and how["separator"] != "\t"
        self.airy = 2 * sum(any(b.start > a.end + 1 and text[b.start - 1] == " " for a, b in zip(r.cells, r.cells[1:]) if a.end and b.end) for r in full) >= len(full)  # "a, b" everywhere: then a blank says nothing

    def fit(self, cells) -> bool:
        return len(cells) == self.width and all(c.takes(v.value) for c, v in zip(self.columns, cells))

    def foreign(self, record: Record) -> bool:
        """It has the right number of values, but most don't look like the others of their column: a total, or the names once more."""
        looks = [shape(v.value, c.looks) in c.usual for c, v in zip(self.columns or [], record.cells) if v.value]
        return 2 * sum(looks) < len(looks)

    def one(self, first: Cell, last: Cell) -> Cell:
        return cell(self.text, first.start, last.end)

    def ways(self, record: Record) -> dict[tuple, tuple]:
        """Each possible reading of a row by its values, with its cells and what is odd about it."""
        if not self.columns:
            return {}
        cells, note = [], None
        for c in record.cells:  # a quotation mark that opens and never closes, or the other way round, belongs to no value
            if c.value.count('"') % 2 and (c.value[0] == '"' or c.value[-1] == '"'):
                c, note = cell(self.text, c.start + (c.value[0] == '"'), c.end - (c.value[0] != '"')), "quotation"
            cells.append(c)
        out, k, n = [], len(cells), self.width
        if k == n and self.fit(cells):
            out.append((cells, note or "overlap"))
        if self.how["kind"] == "aligned":  # its columns are known by their place, so no value can have moved
            return self.by_values(out)
        if k < n and 2 * len(said := [c for c in cells if c.value]) > n:  # half a row could be anything
            out += [(row, "missing") for row in placed(said, self.columns)]
            if len(out) == 1:
                row = out[0][0]
                last = max(i for i, c in enumerate(row) if c.value)
                free = last < n - 1 and (self.columns[last].text or self.columns[last].takes("1"))
                if cells[-1].value and (free or any(c.begins(cells[-1].value) for c, v in zip(self.columns[:last], row) if not v.value)):
                    return {}  # the line may have been cut off in the middle of this value
        for i in range(n if k > n else 0):
            pieces, column = cells[i:i + k - n + 1], self.columns[i]
            whole = self.one(pieces[0], pieces[-1])
            others = [*cells[:i], NOTHING, *cells[i + k - n + 1:]]
            if all(self.columns[j].takes(c.value) for j, c in enumerate(others) if j != i) and (column.takes_together(whole.value) or column.holds_words()):
                natural = self.words_between or not self.airy and all(b.start > a.end + 1 and LETTER.search(b.value) for a, b in zip(pieces, pieces[1:]))
                out.append(((*cells[:i], whole, *cells[i + k - n + 1:]), "together" if column.takes_together(whole.value) and (column.kind or natural) else "unclear"))
        if k > n:  # a value too many can stand at the end, or anywhere
            out += [((*cells[:i], *cells[i + k - n:]), "extra" if i == n else "unclear") for i in range(n, -1, -1) if self.fit([*cells[:i], *cells[i + k - n:]]) and (i == n or self.fit(cells[:n]))]
        if self.how["separator"] in OTHERS:
            for other in OTHERS.replace(self.how["separator"], ""):
                if other in self.text[record.start:record.end]:
                    pieces, at = [], record.start
                    for m in re.finditer("[" + re.escape(self.how["separator"] + other) + "]|$", self.text[record.start:record.end]):
                        pieces.append(cell(self.text, at, record.start + m.start()))
                        at = record.start + m.end()
                    if self.fit(pieces):
                        out.append((pieces, "separator"))
        return self.by_values(out)

    @staticmethod
    def by_values(found: list) -> dict[tuple, tuple]:
        return {tuple(c.value for c in cells): (cells, note) for cells, note in reversed(found)}

    def halves(self, a: Record, b: Record) -> bool:
        """Two short lines with as many values as one record, of which the second doesn't begin like a record."""
        begins = CODE.fullmatch(b.cells[0].value)
        return self.columns is not None and self.how["kind"] != "aligned" and len(a.cells) + len(b.cells) in (self.width, self.width + 1) and not (begins and begins[1].upper() in self.columns[0].letters)

    def goes_on(self, record: Record, before: Record | None, after: Record | None) -> bool:
        """A line with one value beside this row may be the rest of its last value, or the beginning of its first."""
        lone = lambda r: r is not None and not r.fits and len(r.cells) == 1 and not self.ways(r)  # a whole row with another separator isn't a rest
        return self.columns is not None and self.how["kind"] != "aligned" and (lone(after) and self.columns[-1].holds_words() or lone(before) and self.columns[0].holds_words())

    def wrapped(self, a: Record, b: Record) -> dict[tuple, tuple]:
        """Two halves that are one record: a value, or the row between two values, went on in the next line. A separator at the break or a value in two pieces has to show it: two torn records can fit together as well."""
        if not self.columns[0].strict or not b.cells[0].value[:1].isalnum() or a.cells[-1].value.count('"') % 2:
            return {}
        out, i = [], len(a.cells) - 1
        if i + len(b.cells) == self.width:
            cut, others = a.cells[-1].value, [*a.cells[:-1], NOTHING, *b.cells[1:]]  # after "a;b;" the next line holds the whole value
            whole = self.one(a.cells[-1], b.cells[0]) if cut else b.cells[0]
            if (self.columns[i].takes_together(whole.value) and not {cut, b.cells[0].value} <= set(self.columns[i].seen) if cut else self.columns[i].takes(whole.value)) and all(self.columns[j].takes(c.value) for j, c in enumerate(others) if j != i):
                out.append(((*a.cells[:-1], whole, *b.cells[1:]), "wrapped"))
        return self.by_values(out)


def no_record(record: Record, names: list[str]) -> bool:
    """The names once more, as on a new page, or a total. Every value may look right, so only this can tell."""
    said = [c.value for c in record.cells if c.value]
    return any(names) and [c.value.casefold() for c in record.cells[:len(names)]] == [n.casefold() for n in names] or len(said) < len(names) and bool(TOTAL.match(" ".join(said)))


def numbered(names: list[str]) -> list[str]:
    """A name that comes twice says which one it is, and a column without a name says where it stands. So neither is taken for a column that Verity knows."""
    count, seen = Counter(names), Counter()
    out = []
    for i, name in enumerate(names, 1):
        seen[name] += 1
        out.append(f"Column {i}" if not name else f"{name} ({seen[name]})" if count[name] > 1 else name)
    return out


def table(text: str, how: dict, looks: dict) -> dict:
    """names, rows [(start, {name: cell}, note, (start, end))], and how many records there were before two lines became one."""
    header, records = (aligned if how["kind"] == "aligned" else separated)(text, how)
    width, full = how["width"], [r for r in records if r.fits]
    named = [c.value for c in header[:width]] + [""] * (width - len(header))
    used = [i for i in range(width) if named[i] or any(r.cells[i].value for r in full)]  # a column without a name and without a value says nothing
    names, mend, rows, i, torn = numbered(named), Mender(text, how, full, looks), [], 0, -1
    while i < len(records):
        r, note, cells = records[i], None, records[i].cells[:width]
        after = records[i + 1] if i + 1 < len(records) else None
        end, i = r.end, i + 1
        if not r.fits:
            if after and not after.fits and not text[r.end:after.start].strip() and mend.halves(r, after):
                ways = mend.wrapped(r, after)
                if len(ways) == 1:
                    end, i = after.end, i + 1
                else:
                    ways, torn = {}, i
            else:
                ways = mend.ways(r) if torn != i - 1 else {}
            cells, note = next(iter(ways.values())) if len(ways) == 1 else ([NOTHING] * width, "unclear")
            if any(cells[j].value for j in range(width) if j not in used):
                cells, note = [NOTHING] * width, "unclear"
        elif mend.words_between and mend.columns and not mend.fit(cells) or mend.foreign(r) or no_record(r, named) or mend.goes_on(r, records[i - 2] if i > 1 else None, after):
            cells, note = [NOTHING] * width, "unclear"
        rows.append((r.start, {names[j]: cells[j] for j in used}, note, (r.start, end)))
    return {"names": [names[j] for j in used], "rows": rows, "records": len(records), "full": len(full)}
