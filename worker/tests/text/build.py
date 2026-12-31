"""Made the sets of messy text files on 31 December 2026: development.json and holdout.json before the reader that they test was written, second.json and third.json later (see there).

Every right answer comes from the table a file was made of, never from a reader. All are frozen: test_text.py holds their
fingerprints. Never tune the reader on the unseen sets. Run it again only to see that it still gives the same files: python build.py --check
A row is one of: its values; {"values", "extra"} when the line holds more than the table has columns for; or {"unclear": why} when nobody
can say from the file which value belongs where. An unclear row has to be set aside. Any other may be set aside, but never read wrong.
"""
import json
import random
import sys
from pathlib import Path

FIRST = "Asha Bikram Chandra Deepa Elina Farid Gita Hari Indira Jeevan Kamala Laxman Maya Nabin Ojas Puja Rajan Sita Tara Uma".split()
LAST = "Adhikari Basnet Chhetri Dahal Gurung Karki Lama Magar Neupane Oli Poudel Rai Shrestha Tamang Thapa".split()
CITY = "Kathmandu Pokhara Biratnagar Butwal Dharan".split()
NOTES = ["called twice", "moved last year", "prefers letters", "new address pending", "asked about cover", "no reply yet"]


def people(r: random.Random, n: int, columns: str) -> list[list[str]]:
    make = {"id": lambda i: f"C{i:05d}", "first": lambda i: r.choice(FIRST), "last": lambda i: r.choice(LAST), "name": lambda i: f"{r.choice(FIRST)} {r.choice(LAST)}", "age": lambda i: str(r.randint(18, 90)),
            "gender": lambda i: r.choice(["male", "female"]), "region": lambda i: r.choice(["North", "South", "East", "West"]), "joined": lambda i: f"20{r.randint(15, 24)}-{r.randint(1, 12):02d}-{r.randint(1, 28):02d}",
            "city": lambda i: r.choice(CITY), "mail": lambda i: f"{r.choice(FIRST).lower()}{i}@example.com", "note": lambda i: r.choice(NOTES),
            "policy": lambda i: f"P{i:06d}", "claim": lambda i: f"CL{i:06d}", "type": lambda i: r.choice(["motor", "home", "life", "health"]), "premium": lambda i: f"{r.randint(200, 990)}.{r.randint(10, 99)}",
            "big": lambda i: f"{r.randint(1, 9)},{r.randint(100, 999)}.{r.randint(10, 99)}", "status": lambda i: r.choice(["paid", "open", "rejected"])}
    return [[make[c](i) for c in columns.split()] for i in range(1, n + 1)]


class File:
    """A clean table that is written out line by line. Each kind of damage changes the line and, where the answer changes with it, the answer."""

    def __init__(self, name: str, seed: int, dataset: str, columns: str, header: str, n: int = 30, sep: str = ","):
        self.name, self.dataset, self.sep, self.header = name, dataset, sep, header.split("|")
        self.columns, self.rows = columns.split(), people(random.Random(seed), n, columns)
        self.answers: list = [list(r) for r in self.rows]
        self.lines, self.top, self.between, self.end, self.named = [sep.join(r) for r in self.rows], [], {}, "\n", True

    def at(self, column: str) -> int:
        return self.columns.index(column)

    def drop(self, row: int, *columns: str, unclear: str = "") -> "File":
        """Values that are missing together with their separators."""
        self.lines[row] = self.sep.join(v for v, c in zip(self.rows[row], self.columns) if c not in columns)
        self.answers[row] = {"unclear": unclear} if unclear else ["" if c in columns else v for v, c in zip(self.rows[row], self.columns)]
        return self

    def says(self, row: int, column: str, value: str, written: str | None = None, unclear: str = "") -> "File":
        """Another value in one place, written as it is unless told otherwise."""
        self.rows[row][self.at(column)] = value
        self.lines[row] = self.sep.join(written if written is not None and c == column else v for v, c in zip(self.rows[row], self.columns))
        self.answers[row] = {"unclear": unclear} if unclear else list(self.rows[row])
        return self

    def extra(self, row: int, *values: str, unclear: str = "") -> "File":
        self.lines[row] += self.sep + self.sep.join(values)
        self.answers[row] = {"unclear": unclear} if unclear else {"values": list(self.rows[row]), "extra": list(values)}
        return self

    def line(self, row: int, text: str, answer=None) -> "File":
        self.lines[row], self.answers[row] = text, answer if answer is not None else self.answers[row]
        return self

    def add(self, after: int, text: str, why: str) -> "File":
        """A line that is no record of the table."""
        self.between[after] = (text, {"unclear": why})
        return self

    def aligned(self, widths: list[int], right: tuple = (), gap: int = 0) -> "File":
        put = lambda cells: "".join((v.rjust(w - gap) + " " * gap) if c in right else v.ljust(w) for v, w, c in zip(cells, widths, self.columns)).rstrip()
        self.lines, self.header_line = [put(r) for r in self.rows], put(self.header)
        return self

    def done(self) -> dict:
        lines, answers = list(self.top), []
        if self.named:
            lines.append(getattr(self, "header_line", None) or self.sep.join(self.header))
        for i, (line, answer) in enumerate(zip(self.lines, self.answers)):
            lines.append(line)
            answers.append(answer)
            if i in self.between:
                lines.append(self.between[i][0])
                if self.between[i][1]["unclear"]:
                    answers.append(self.between[i][1])
        return {"name": self.name, "dataset": self.dataset, "text": self.end.join(lines) + self.end, "columns": getattr(self, "names", self.header), "rows": answers}


BASE = ("customers", "id name age gender region joined", "customer_id|full_name|age|gender|region|join_date")
WIDE = ("customers", "id first last age gender region city joined", "customer_id|first_name|last_name|age|gender|region|city|join_date")
NOTE = ("customers", "id age gender region joined note", "Client no|Age|Sex|Area|Joined|Remarks")
POLICY = ("policies", "policy id type premium joined mail", "policy_id|customer_id|type|premium|start_date|contact")
CLAIM = ("claims", "claim policy joined premium status", "claim_id|policy_id|claim_date|amount|status")
TWO_TEXTS = "two columns beside each other hold the same kind of text, so nobody can say which one is missing"


def development() -> list[dict]:
    out = []
    add = lambda f: out.append(f.done()) or f
    add(File("commas, last value missing", 1, *BASE).drop(4, "joined").drop(11, "joined"))
    add(File("commas, middle value missing", 2, *BASE).drop(3, "age").drop(9, "id").drop(20, "gender"))
    add(File("semicolons, one of two names missing", 3, *WIDE, sep=";").drop(5, "first", unclear=TWO_TEXTS).drop(12, "last", unclear=TWO_TEXTS).drop(18, "age"))
    add(File("a comma inside a name", 4, *BASE).says(2, "name", "Karki, Maya").says(16, "name", "Rai, Nabin"))
    add(File("a comma between two columns of text", 5, "customers", "id name city age gender region joined", "customer_id|name|city|age|gender|region|join_date").says(7, "name", "Lama, Tara").says(8, "name", "Oli, Uma"))
    add(File("thousands in a comma file", 6, *CLAIM).says(4, "premium", "1,250.00").says(22, "premium", "3,480.75"))
    add(File("more values than columns", 7, *BASE, sep="|").extra(6, "checked").extra(14, "x", "y"))
    add(File("another separator in some rows", 8, *POLICY, sep=";").line(3, ",".join(people(random.Random(8), 30, POLICY[1])[3])).line(10, "\t".join(people(random.Random(8), 30, POLICY[1])[10])))
    f = File("a value over two lines", 9, *BASE)
    f.says(5, "name", "Gita\nThapa")
    add(f)
    f = File("a quotation mark that is never closed", 10, *BASE)
    add(f.line(8, f.lines[8].replace(f.rows[8][1], '"' + f.rows[8][1])))
    f = File("title lines above the names", 11, *CLAIM, sep=";")
    f.top = ["Claims export", "Printed on 3 May 2024", ""]
    add(f)
    f = File("no names", 12, *CLAIM, sep="|")
    f.named, f.names = False, [f"Column {i}" for i in range(1, 6)]
    add(f)
    f = File("the same name twice", 13, "customers", "id age gender region joined note note", "customer_id|age|gender|region|join_date|note|note", sep="\t")
    f.names = ["customer_id", "age", "gender", "region", "join_date", "note (1)", "note (2)"]
    add(f)
    add(File("aligned columns", 14, *BASE).aligned([12, 20, 6, 9, 8, 12], right=("age",), gap=2))
    f = File("aligned columns with empty places", 15, *WIDE)
    for row, column in ((3, "last"), (7, "first"), (12, "city"), (12, "age"), (20, "joined")):
        f.rows[row][f.at(column)] = f.answers[row][f.at(column)] = ""
    add(f.aligned([13, 13, 12, 6, 9, 9, 13, 12]))
    f = File("a table drawn with bars", 16, *CLAIM, sep=" | ")
    f.lines, f.header_line = [f"| {x} |" for x in f.lines], "| " + " | ".join(f.header) + " |\n|---|---|---|---|---|"
    add(f)
    f = File("two spaces or more, not aligned", 17, *BASE)
    r = random.Random(17)
    f.lines, f.header_line = ["".join(v + " " * r.randint(2, 6) for v in row).rstrip() for row in f.rows], "   ".join(f.header)
    add(f)
    f = File("one space, no spaces in values", 18, "customers", "id age gender region joined", "customer_id age gender region join_date".replace(" ", "|"), sep=" ")
    add(f)
    add(File("separators at the end of each line", 19, *CLAIM, sep=";").add(29, "Total;30;;;", "a line with a total, not a record"))
    f = File("comma written as \\,", 20, *BASE)
    add(f.says(3, "name", "Dahal, Puja", written="Dahal\\, Puja").says(13, "name", "Rai, Hari", written="Rai\\, Hari"))
    add(File("a remark between the rows", 21, *BASE).add(10, "-- page 2 --", "a page mark, not a record").add(20, "checked by the office", "a remark, not a record"))
    add(File("quoted commas and one short row", 22, *NOTE).says(2, "note", "called, then wrote", written='"called, then wrote"').drop(15, "region").drop(17, "note"))
    f = File("a line cut in half", 23, *CLAIM, sep="\t")
    add(f.line(9, f.lines[9][:12], {"unclear": "the line ends in the middle of a value"}))
    f = File("Windows line ends and a mark in front", 24, *BASE, sep=";")
    f.end = "\r\n"
    f.drop(6, "region")
    out.append({**f.done(), "text": "\ufeff" + f.done()["text"]})
    return out


def holdout() -> list[dict]:
    out = []
    add = lambda f: out.append(f.done()) or f
    add(File("bars, dates and ids missing", 101, *POLICY, sep="|").drop(2, "joined").drop(6, "policy").drop(13, "id").drop(21, "mail"))
    add(File("tabs, two missing at once", 102, *WIDE, sep="\t").drop(4, "age", "joined").drop(9, "first", "age", unclear=TWO_TEXTS).drop(15, "id", "gender"))
    add(File("semicolons, a remark that holds one", 103, *NOTE, sep=";").says(5, "note", "phoned; will call back", unclear="the last part may belong to the remark or be a value too many").drop(8, "age"))
    add(File("a firm with a comma", 104, "policies", "policy name type premium joined id", "policy_id|holder|type|premium|start_date|customer_id").says(3, "name", "Himal Traders, Ltd").says(19, "name", "Rai, Sons and Partners, Ltd"))
    add(File("thousands and a missing status", 105, *CLAIM).says(1, "premium", "12,400.50").drop(12, "status").says(25, "premium", "1,050,300.00"))
    add(File("values too many in tabs", 106, *CLAIM, sep="\t").extra(8, "see file 12").extra(9, "", "late"))
    add(File("two separators in one row", 107, *CLAIM, sep=",").line(5, ";".join(people(random.Random(107), 30, CLAIM[1])[5])).line(17, "{0},{1};{2},{3};{4}".format(*people(random.Random(107), 30, CLAIM[1])[17])))
    add(File("an address over two lines", 108, "customers", "id city age gender region joined", "customer_id|address|age|gender|region|join_date", sep=";").says(6, "city", "Lazimpat\nKathmandu").says(23, "city", "Lakeside\nPokhara"))
    f = File("open quotation marks and quoted breaks", 109, *NOTE)
    f.says(4, "note", "first\nsecond", written='"first\nsecond"')
    f.line(12, f.lines[12].replace(f.rows[12][5], '"' + f.rows[12][5])).line(20, f.lines[20].replace(f.rows[20][1], '"' + f.rows[20][1]))
    add(f)
    f = File("a long title and an empty line", 110, *BASE)
    f.top = ["Client list, spring", "", "Not for publication"]
    add(f.drop(14, "age"))
    f = File("no names, one short row", 111, *BASE, sep=";")
    f.named, f.names = False, [f"Column {i}" for i in range(1, 7)]
    add(f.drop(10, "joined"))
    f = File("a name twice and a column without one", 112, "customers", "id age gender region joined city note", "customer_id|age|gender|region|join_date||age", sep="|")
    f.names = ["customer_id", "age (1)", "gender", "region", "join_date", "Column 6", "age (2)"]
    add(f)
    f = File("aligned, numbers to the right, one long name", 113, "claims", "claim policy joined premium status name", "claim_id|policy_id|claim_date|amount|status|handler")
    f.rows[7][5] = f.answers[7][5] = "Laxman Bahadur Chhetri Shrestha"
    add(f.aligned([12, 11, 13, 11, 10, 18], right=("premium",), gap=3))
    f = File("aligned with one space between", 114, "claims", "claim policy joined status premium", "claim_id|policy_id|claim_date|status|amount")
    for row in (4, 16):
        f.rows[row][3] = f.answers[row][3] = ""
    add(f.aligned([9, 10, 11, 9, 8]))
    f = File("aligned, with a title and a total", 115, *BASE)
    f.aligned([10, 22, 5, 8, 8, 12])
    f.top = ["CLIENTS OF THE NORTHERN OFFICE", ""]
    add(f.add(29, "30 clients", "a line with a total, not a record"))
    f = File("a table from a database program", 116, *POLICY, sep=" | ")
    f.header_line = " | ".join(f.header) + "\n" + "-+-".join("-" * 10 for _ in f.header)
    add(f.add(29, "(30 rows)", "a line with a total, not a record"))
    f = File("one space, names of two words", 117, "customers", "id name age gender region joined", "customer_id|name|age|gender|region|join_date", sep=" ")
    add(f)
    f = File("some rows with one separator less at the end", 118, *NOTE, sep=";")
    for row in (3, 8, 13):
        f.rows[row][5] = f.answers[row][5] = ""
        f.lines[row] = ";".join(f.rows[row]) + (";" if row == 8 else "")
    add(f)
    f = File("quotation marks written as \\\"", 119, *NOTE)
    add(f.says(6, "note", 'said "yes", then no', written='"said \\"yes\\", then no"').drop(11, "gender"))
    add(File("the names again on every page", 120, *CLAIM, sep=";").add(14, "claim_id;policy_id;claim_date;amount;status", "the names of the columns, not a record"))
    f = File("half a line and a foreign line", 121, *POLICY, sep=",")
    f.line(6, f.lines[6][:9], {"unclear": "the line ends in the middle of a value"})
    add(f.add(18, "Lorem ipsum, dolor; sit amet", "text that is no record"))
    f = File("two records on one line", 122, *CLAIM, sep="|")
    second = f.lines.pop(11)
    f.answers.pop(11), f.rows.pop(11)
    f.lines[10] += "|" + second
    f.answers[10] = {"unclear": "two records stand on one line"}
    add(f)
    f = File("single carriage returns", 123, *WIDE, sep=";")
    f.end = "\r"
    add(f.drop(7, "age"))
    add(File("only few rows, one short", 124, *BASE, n=6, sep=";").drop(3, "age"))
    return out


def second() -> list[dict]:
    """Written after the first run on the holdout had found a fault, and before that fault was fixed. "columns": null: no reading of the whole file is right, so it has to be refused."""
    out = []
    add = lambda f: out.append(f.done()) or f
    never = lambda f: out.append({**f.done(), "columns": None, "rows": []})
    never(File("one space, a firm of two words in every row", 201, "policies", "policy name id type premium joined", "policy_id|holder|customer_id|type|premium|start_date", sep=" "))
    f = File("a name less than values, semicolons", 202, *BASE, sep=";")
    f.header = f.header[:3] + f.header[4:]
    never(f)
    f = File("a name less than values, bars", 203, *CLAIM, sep="|")
    f.header = f.header[1:]
    never(f)
    f = File("a number for each row under no name", 204, *BASE)
    f.lines, f.answers, f.names = [f"{i},{x}" for i, x in enumerate(f.lines)], [[str(i), *a] for i, a in enumerate(f.answers)], ["Column 1", *f.header]
    f.header_line = "," + ",".join(f.header)
    add(f)
    f = File("decimal commas between semicolons", 205, *CLAIM, sep=";")
    for row in range(30):
        f.says(row, "premium", f.rows[row][3].replace(".", ","))
    add(f.drop(7, "joined").drop(19, "policy"))
    f = File("a title that holds the separator", 206, *POLICY, sep=";")
    f.top = ["Policies; spring", "Office; North"]
    add(f.drop(12, "type"))
    f = File("both kinds of line ends", 207, *WIDE, sep="\t")
    f.drop(5, "gender").drop(17, "id")
    text = f.done()["text"].split("\n")
    out.append({**f.done(), "text": "".join(x + ("\r\n" if i % 3 else "\n") for i, x in enumerate(text[:-1]))})
    f = File("names of the columns in two words, lined up", 208, "claims", "claim policy joined premium status", "Claim no|Policy no|Claim date|Amount|State")
    add(f.aligned([12, 13, 14, 12, 10], right=("premium",), gap=4))
    f = File("lined up, with a value missing in some lines", 209, *CLAIM)
    for row, column in ((2, "policy"), (9, "premium"), (22, "status")):
        f.rows[row][f.at(column)] = f.answers[row][f.at(column)] = ""
    add(f.aligned([11, 11, 13, 10, 10]))
    add(File("other letters", 210, *BASE, sep="|").says(3, "name", "\u0906\u0936\u093e \u0930\u093e\u0908").says(9, "name", "Zo\u00eb M\u00fcller").drop(15, "age").drop(16, "region"))
    f = File("a remark over three lines", 211, "customers", "id note age gender region joined", "customer_id|remarks|age|gender|region|join_date", sep=";")
    add(f.says(10, "note", "first call\nsecond call\nthird call"))
    f = File("a quotation mark in the middle of a value", 212, *NOTE, sep=";")
    add(f.says(4, "note", 'the 5" pipe broke').says(5, "note", '"yes" she said', unclear="the quotation marks may belong to the value or not").drop(21, "gender"))
    f = File("bars without a value between them", 213, *CLAIM, sep="|")
    for row in (1, 2, 3):
        f.says(row, "joined", "")
    add(f.drop(20, "premium", "status"))
    add(File("the names again, and short rows", 214, *CLAIM, sep=",").drop(4, "policy").add(9, "claim_id,policy_id,claim_date,amount,status", "the names of the columns, not a record").drop(20, "premium"))
    f = File("two spaces or more, a value missing", 215, *BASE, sep="   ")
    add(f.drop(6, "age").drop(13, "region").drop(25, "joined"))
    f = File("only text, no names, a short row", 216, "customers", "first city gender region type", "a|b|c|d|e", sep=";")
    f.named, f.names = False, [f"Column {i}" for i in range(1, 6)]
    never(f)
    f = File("a letter, no table", 217, *BASE)
    f.named, f.lines, f.rows = False, ["Dear Maya,", "thank you for your letter, which we got on Monday.", "We will call you, as you asked, next week.", "Kind regards,", "Rajan"], []
    never(f)
    add(File("a sum below the rows and a value too many", 218, *CLAIM, sep="\t").extra(3, "2nd letter").add(29, "Total: 30 claims", "a line with a total, not a record"))
    f = File("a number and a bracket before some rows", 219, *BASE, sep=";")
    for row in (6, 7):
        f.line(row, f"{row}) {f.lines[row]}", [f"{row}) {f.rows[row][0]}", *f.rows[row][1:]])
    add(f.drop(11, "gender"))
    return out


def third() -> list[dict]:
    """Written after the faults that the second set had shown were fixed. The new reader was not changed after its first run on this."""
    out = []
    add = lambda f: out.append(f.done()) or f
    never = lambda f: out.append({**f.done(), "columns": None, "rows": []})
    mix = lambda f, *rows: [f.line(i, ";".join(f.rows[i])) for i in rows] and f
    add(File("commas, four kinds of damage", 301, *CLAIM).drop(2, "status").says(8, "premium", "2,300.10").extra(14, "paid twice").drop(23, "claim"))
    f = File("tabs, a title, names twice", 302, "customers", "id age gender region joined city city", "customer_id|age|gender|region|join_date|city|city", sep="\t")
    f.top, f.names = ["Clients", ""], ["customer_id", "age", "gender", "region", "join_date", "city (1)", "city (2)"]
    add(f.drop(4, "joined").drop(11, "age"))
    f = File("bars at both ends, a short row", 303, *POLICY, sep="|")
    f.drop(9, "type")
    f.lines, f.header_line = [f"|{x}|" for x in f.lines], "|" + "|".join(f.header) + "|"
    add(f)
    never(File("two names less than values, tabs", 304, "claims", "claim policy joined premium status", "claim_id|policy_id|status", sep="\t"))
    f = File("a name too many, semicolons", 305, *BASE, sep=";")
    f.header = [*f.header[:2], "title", *f.header[2:]]
    never(f)
    f = File("lined up, a name too few", 306, *CLAIM)
    f.aligned([11, 11, 13, 10, 10])
    f.header_line = "claim_id   policy_id  claim_date   amount"
    never(f)
    f = File("lined up, two titles, a long remark at the end", 307, "customers", "id age region joined note", "customer_id|age|region|join_date|remarks")
    f.aligned([14, 6, 9, 13, 20], right=("age",), gap=3)
    f.top = ["Clients in spring", "Kathmandu office"]
    add(f)
    f = File("lined up, a line that is shifted", 308, *BASE)
    f.aligned([13, 20, 6, 9, 9, 12])
    add(f.line(12, "  " + f.lines[12].replace("  ", "   ", 1), f.answers[12]))
    mixed = File("another separator in many rows", 309, *BASE, sep=",")
    add(mix(mixed, 1, 5, 9, 13, 17, 21))
    f = File("a remark with quotation marks and breaks", 310, *NOTE, sep="|")
    add(f.says(3, "note", 'asked | "why"\nthen left', written='"asked | ""why""\nthen left"').drop(18, "region"))
    f = File("a quotation mark on a line of its own", 311, *CLAIM, sep=",")
    f.line(6, f.lines[6].replace(f.rows[6][4], '"' + f.rows[6][4]))
    add(f.add(9, '"', "a mark, not a record"))
    add(File("two values in one place too few", 312, *WIDE, sep="|").drop(3, "gender", "region").drop(8, "city").drop(19, "last", "age", unclear=TWO_TEXTS))
    f = File("one blank between all, one row short", 313, "claims", "claim policy joined premium status", "claim_id|policy_id|claim_date|amount|status", sep=" ")
    add(f.drop(16, "joined").drop(27, "status"))
    f = File("commas and blanks, a name in two parts", 314, *BASE, sep=", ")
    add(f.says(5, "name", "Rai, Tara", unclear="with a blank after every comma, the name could be two values").drop(10, "gender"))
    f = File("a list of sentences", 315, *BASE)
    f.named, f.rows, f.lines = False, [], ["The office was closed on Monday, but open on Friday.", "Nobody called.", "Two letters came, one from Pokhara, one from Butwal.", "We answered both.", "The printer is broken, again.", "Maya will order paper, pens, and ink.", "All claims are paid."]
    never(f)
    add(File("many short rows", 316, *CLAIM, sep=";").drop(1, "status").drop(4, "joined").drop(7, "premium").drop(10, "policy").drop(13, "claim").drop(16, "status").drop(19, "joined").drop(22, "premium"))
    return out


if __name__ == "__main__":
    for name, cases in (("development", development()), ("holdout", holdout()), ("second", second()), ("third", third())):
        path, text = Path(__file__).with_name(f"{name}.json"), "[\n" + ",\n".join(json.dumps(c, ensure_ascii=False) for c in cases) + "\n]\n"
        if "--check" in sys.argv:
            assert path.read_text(encoding="utf-8") == text, name
        else:
            path.write_text(text, encoding="utf-8")
        print(name, len(cases), "files,", sum(len(c["rows"]) for c in cases), "rows,", sum(isinstance(r, dict) and "unclear" in r for c in cases for r in c["rows"]), "unclear")
