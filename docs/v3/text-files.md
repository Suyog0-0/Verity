# Messy text files

How Verity turns a `.txt` file that somebody made by hand, or that came out of an old program, into rows and columns. This page is about `v3-dev`. V2, which is live, refuses most of these files. **No AI takes part.**

**In short:**

1. Verity tries every way that a file can be read, and measures each. One way that fits is used. If several fit, a person sees each as a small table and chooses. If none fits, the file is refused.
2. A row that is too short or too long no longer stops the file. Verity puts it right only if exactly one way makes sense. Otherwise the row is **set aside, whole, with its original text**.
3. On a fresh set of 120 files that the reader had never seen, **4,248 of 4,501 rows were read right, none wrong and none lost.** The other 253 were set aside or refused. Three older sets got 130 rows wrong at their first try, and those faults are fixed. The [numbers](#how-well-it-works) show both.

[What it can read](#what-it-can-read) · [How a layout is found](#how-a-layout-is-found) · [Uneven rows](#uneven-rows) · [What you see](#what-you-see) · [How it is checked](#how-it-is-checked) · [How well it works](#how-well-it-works) · [Limits](#limits)

## What it can read

| Layout | Example |
|---|---|
| Commas, semicolons, tabs, bars, `^`, `~` | `C00001;34;North` |
| Blanks between the values | `C00001   34   North` |
| Lined up in columns, also with blanks inside a value | `C00001  Anna Lee      North West` |
| A table drawn with bars and lines | `\| C00001 \| 34 \|` |
| Titles above and totals below the table | `Customer report 2024` |
| No line with names | The columns get numbers, and you say what they hold |
| Only words, and perhaps no line with names | You are asked whether the first line holds names or is a record |
| The names again on every page, or a total | That line is set aside |
| UTF-16, if the file starts with its mark | What some Windows programs save |

## How a layout is found

```mermaid
flowchart TB
  F[Uploaded file, never changed] --> S{Does one strict way fit every line?}
  S -->|yes| R[Read as before]
  S -->|no| T[Try each separator, blanks and lined-up columns]
  T --> M[Measure: how many lines have the usual number of values,<br/>and does each column hold one kind of value?]
  M -->|one way fits| U[Use it, and show it]
  M -->|several fit| P([A person chooses, with a preview of each])
  M -->|none fits| X[Refused, with the reason]
```

The API finds the layout at upload. The worker reads the file again with its own code, and has to find the same layout, the same number of records and the same columns. A test holds both to that.

## Uneven rows

| In the file | What Verity does | Note on the row |
|---|---|---|
| Too few values, and only one place where the gap can be | Leaves that place empty | `missing` |
| Two values that ran together, such as `34North` | Splits them, if both columns say so | `together` |
| Too many values, and it is clear which belong | Keeps the row. The rest stays in the original text | `extra` |
| Another separator than in the other rows | Reads that row with its own | `separator` |
| One record on two lines, and a separator at the break or a value in two pieces shows it | Joins them | `wrapped` |
| A quotation mark that isn't closed | Ends the value where the columns say so | `quotation` |
| A value that is longer than its column | Moves the border for that row | `overlap` |
| **More than one way makes sense, or none** | **Sets the row aside, whole** | `unclear` |

"The columns say so" means: at least 20 complete rows show what a column holds, such as whole numbers, dates, or a short list of words. **Verity never makes up a value and never moves one silently.** An empty place stays empty.

## What you see

- Before you answer anything: the first rows as a table, for each way that the file can be read.
- In the plan: how each file was read, how many rows were put right and why, with examples beside their original text, and how many are set aside.
- In the result: each row with its line in the file. A row that was put right or set aside also shows its original text.

Rows that are set aside aren't loaded. If a file has any, the plan has a step for them, `set_aside_unread`, and a person approves it like every other step.

## How it is checked

- The **original stays as it is.** Every value keeps its place in the file, and the separate checker reads it there again.
- The checker also makes sure that **nothing was dropped**: every line of the file is in a row, in the names, or in the list of lines that aren't part of the table.
- An unread row can never be clean. A test tries to pass one off as clean, and the checker stops it.

## How well it works

All files are invented, and each has the right table written beside it. A set counts as unseen only once, at its first run.

### The fresh set, 31 December 2026

120 files, 4,501 rows. It has its own column names, words and seeds, and was frozen before the only run that counts. It mixes ten layouts with titles, missing names, missing and extra values, torn rows, rows over two lines, stray quotation marks, totals and lines that are no record.

| Result | Rows |
|---|---|
| **Read right** | **4,248** |
| of these, uneven rows that were put right | 77 |
| **Read wrong** | **0** |
| **Lost** | **0** |
| Set aside, and nobody could read them for sure | 127 |
| Set aside, although one reading was right | 80 |
| In the one file that was refused | 46 |

For 20 files a person has to say first whether the first line holds names. Their rows are counted with the right answer.

### Large files

A file of 202,001 rows then showed a fault that no small file had: **two torn records were joined into one, without a word.** One had lost its end, and the next its beginning. The reader now joins two lines only if the file shows that they belong together. It gives the same result for the fresh set as before.

After that, 11 other large files with about 807,000 rows had 0 wrong and 0 lost. They come from the development words, so they are no unseen test.

### The older sets

| Set | Files, rows | First try: right | Set aside | File refused | Wrong | Accepted though unclear | Lost |
|---|---|---|---|---|---|---|---|
| Unseen 1 | 24, 699 | 593 | 8 | 6 | **29** | 1 | 1 |
| Unseen 2 | 19, 422 | 396 | 5 | 2 | **81** | 1 | 0 |
| Unseen 3 | 16, 361 | 331 | 3 | 2 | **20** | 1 | 4 |

*In unseen 1, a person had to choose the layout of 2 files, so their rows aren't counted. In unseen 2, 19 of the 81 were a mistake in the scoring and not in the reading. "Wrong" also counts rows that were read from a file which should have been refused, so a line can add up to more than its rows.*

Today all of them have 0 wrong, 0 accepted though unclear and 0 lost. **That isn't a test of unseen files,** because the faults were found in these files. The last 29 wrong rows were one file with only words and no names. Its first record was taken for the names. Verity now asks.

**Random damage.** 6,000 files with about 129,000 rows were damaged by a program: values removed, doubled, joined, cut or given another separator. No value ended in a wrong column. 294 rows that were cut off at the end were accepted, because what was left still looked complete.

**The limit of all this:** the same author wrote the files and the reader, also for the fresh set. A real file from somebody else is the next honest test, and using one needs a yes.

## Limits

| Not solved | What happens |
|---|---|
| A file with only words and no names, in which nothing of the first line comes again | **The first record is taken for the names.** Nothing in the file says otherwise. The preview shows it before anything is cleaned, so look at it |
| Two torn records with a separator exactly at the break | Could still be joined into one. The row is marked `wrapped`, and the plan shows it beside its original text |
| A line that was cut off inside its last value | Can't be seen. The shorter value is taken |
| Names that are glued together, such as `customeridage` | Refused |
| Blanks between values and no line with names | Refused |
| Fewer than 20 complete rows | Fewer rows can be put right, so more are set aside |
| Lined up in more than 30 columns | Refused |
| Windows-1252, Excel, ZIP | Refused, with what to do instead |
| Values that were too many | Kept only in the original text of the row |
| About 50 MB | 34 MB with 400,000 rows took 15 seconds and 1.3 GB of the 2 GB that the sandbox has. A much larger file could run out, and then stops without a result |

## Where it is

[`TextCheck.cs`](../../backend/Verity.Api/Application/TextCheck.cs) finds the layout at upload, [`uneven.py`](../../worker/verity_worker/prepare/jobs/uneven.py) reads the rows, and [`audit_job.py`](../../worker/verity_worker/prepare/jobs/audit_job.py) checks them. The files are in [`worker/tests/text`](../../worker/tests/text), frozen by their fingerprint, and run with every push. [`mixed.py`](../../worker/tests/text/mixed.py) makes the fresh set again, byte for byte.
