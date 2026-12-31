# Text files in other formats

Phase 5 of [V2](../development.md#the-phases-of-v2). It isn't the [Phase 5](phase-5.md) in which review and loading were built.

> [!IMPORTANT]
> Live since 25 December 2026, in the database, the API and the website. One invented `Label: value` file was read on the live site. The other formats were tested only on a computer: [what was checked where](../release-phases-3-5.md#what-is-live).

V3 can also read uneven, lined-up and damaged text files. That isn't live: [messy text files](../v3/text-files.md).

A file no longer has to be a CSV. It still has to hold customers, policies or claims. **Reading a file gives a plain table, and from there everything goes the way a CSV goes, with the same questions and the same two approvals.** No AI is involved.

| Format | Example |
|---|---|
| Text with commas, semicolons, tabs or vertical bars | `C00001;34;North` |
| JSON | `[{"customer_id": "C00001", "age": 34}]` |
| JSON Lines | One such record on each line |
| Labels and values | `Customer No: C00001`, one on each line |

A file name may end in `.csv`, `.tsv`, `.txt`, `.json` or `.jsonl`. The ending decides nothing. What is in the file does.

## How the format is found

```mermaid
flowchart TB
    F["Uploaded file"] --> J{"Starts with { or [ ?"}
    J -->|yes| JS["JSON"]
    J -->|no| T["Try all four separators<br/>and both kinds of label blocks"]
    T -->|"none fits every line"| R["Refused, with a reason"]
    T -->|"one fits"| O["That one"]
    T -->|"several fit"| Q(["You choose, before anything else is asked"])
    JS --> W["The worker reads the file again<br/>and must find the same records and fields"]
    O --> W
    Q --> W
```

*A separator fits only if it gives at least two columns and every row has as many values as the header.*

One exception: if one of the readings gives exactly Verity's column names, that one is used.

## The rules for each format

**Separated text.** The first line holds the names. A value in quotation marks may hold the separator or a line break, and `""` stands for one quotation mark. Empty values are missing values.

**JSON.** The records are in one list, follow one another, or are in a list that is the only thing in an object.

| In the file | What Verity does |
|---|---|
| A field inside a field | Names it by its path, such as `address.city`. At most 8 levels |
| `null`, or a field that isn't there | Missing |
| Records with different fields | Every field becomes a column |
| A number | Keeps it as it is written, so `1.50` stays `1.50` |
| A list inside a record | Refused. No rule can say which entry counts |
| The same field twice in a record | Refused. Verity doesn't choose |

**Labels.** Each line is `Label: value`. The first colon counts, so `Time: 12:30` is fine.

| In the file | What Verity does |
|---|---|
| A blank line, or a line like `-----` | Ends the record |
| The first label again, with no blank line before it | Starts the next record |
| Both would fit, with different records | Asks you |
| A label without a value, or a label that isn't there | Missing |
| Labels written in different ways | Different columns. The column question then offers them together, if no record has both |
| The same label twice in a record | Refused. Verity doesn't choose |
| A line without a label | Refused. Verity doesn't guess what it belongs to |

A record without a customer number isn't given one. Its row is set aside.

## Every value leads back to the file

For each value Verity keeps the place where it stands in the upload. Before you see a result, the [row checks](phase-4-columns.md#how-it-is-checked) look there again, in the original file. If a value doesn't stand there word for word, nothing is kept. The review shows the line beside each row.

The plan you approve names the format, the separator or the way records are split, and the field each column comes from. Another answer gives another plan, which needs a new approval.

## What is refused at upload

A message gives the line where there is one, and never quotes the file.

| Code | Why |
|---|---|
| `unknown_format` | No reading fits |
| `invalid_csv` | Rows of different length, or a quotation mark that isn't closed |
| `invalid_json` | Not valid JSON, or cut off |
| `unsupported_structure` | A list inside a record, more than one list, or fields nested too deeply |
| `invalid_labels` | A line without a label |
| `duplicate_field` | A field or label twice in one record |
| `invalid_encoding` | Not UTF-8 text |
| `empty_file` | No records |

The [rules for column names](phase-4-columns.md#what-is-refused-at-upload) apply to every format.

## Safety

- The API reads a file in small pieces. Its size, the length of one value, the number of fields and the nesting all have limits.
- The worker reads it in a container without network, passwords or access to other files.
- Field names never reach the cleaning code. It only sees `c1`, `c2` and so on.
- The name of a file is only shown. Verity makes the storage path itself.

## Before a release

Nothing beyond [phase 4](phase-4-columns.md#before-a-release): the same migration, then the API, the website and the preparation worker.

## Limits

- No PDF, pictures, Excel files or running text.
- UTF-8 only.
- A quotation mark written as `\"` in separated text isn't understood. The standard form is `""`.
- A label's value ends with its line.

**Where it is in the code:** `FileCheck.cs` and `CsvCheck.cs` in the API, `read_job.py` and `columns.py` in the worker. Both sides are tested with the same examples, [`formats.json`](../../worker/tests/formats.json).

**Related:** [Files with other columns](phase-4-columns.md) · [The first approval](phase-3-approvals.md) · [The second approval](phase-4-output-approval.md)
