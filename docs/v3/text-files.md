# Messy text files

How Verity turns a `.txt` file that somebody made by hand, or that came out of an old program, into rows and columns. This page is about `v3-dev`. V2, which is live, refuses most of these files. **No AI takes part.**

**In short:**

1. Verity tries every way that a file can be read, and measures each. One way that fits is used. If several fit, a person sees each as a small table and chooses. If none fits, the file is refused.
2. A row that is too short or too long no longer stops the file. Verity puts it right only if exactly one way makes sense. Otherwise the row is **set aside, whole, with its original text**.
3. On a fresh set of 120 files that the reader had never seen, **4,248 of 4,501 rows were read right at the first run, none wrong and none lost.** Today it is 4,237, because Verity no longer [joins two lines](#two-lines-are-never-joined). The other 264 were set aside or refused. Three older sets got 130 rows wrong at their first try, and those faults are fixed.
4. On 120 more unseen files of the kind that programs print, **4,095 of 4,592 rows were read right at the only run, none wrong and none lost.** The reader of the day before got 416 wrong and lost 311 in the same files. The [numbers](#how-well-it-works) show both.

[What it can read](#what-it-can-read) · [How a layout is found](#how-a-layout-is-found) · [Uneven rows](#uneven-rows) · [What you see](#what-you-see) · [How it is checked](#how-it-is-checked) · [How well it works](#how-well-it-works) · [Limits](#limits)

## What it can read

| Layout | Example |
|---|---|
| Commas, semicolons, tabs, bars, `^`, `~` | `C00001;34;North` |
| Blanks between the values | `C00001   34   North` |
| Lined up in columns, also with blanks inside a value | `C00001  Anna Lee      North West` |
| Lined up closely, with numbers at the right | `C00001  34 male   North` |
| A table drawn with bars and lines, also `│`, `┃` and `║` | `\| C00001 \| 34 \|` |
| Colons between all values, in three columns or more | `C00001:34:North` |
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

**Where do two columns meet?** In a closely printed table only one blank may be between them, and a name such as "Full name" has one too. Verity takes a blank for a border only if it runs through the file **and** the values beside it show it: they have different lengths, and all end there or are filled up with blanks until there. In "Ruth Novak" and "Bo Silva" the shorter word pulls the next one into the gap, so that is one column. If the values don't show it, a person gets both readings.

The API finds the layout at upload. The worker reads the file again with its own code, and has to find the same layout, the same number of records and the same columns. A test holds both to that.

## Uneven rows

| In the file | What Verity does | Note on the row |
|---|---|---|
| Too few values, and only one place where the gap can be | Leaves that place empty | `missing` |
| Two values that ran together, such as `34North` | Splits them, if both columns say so | `together` |
| Too many values, and it is clear which belong | Keeps the row. The rest stays in the original text | `extra` |
| Another separator than in the other rows | Reads that row with its own | `separator` |
| One record on two lines, or the halves of two torn ones | [Never joins them](#two-lines-are-never-joined). Sets both lines aside, whole | `unclear` |
| A short line below a lined-up row, with nothing in the first column | May be the rest of a value above it. Sets both lines aside, whole | `unclear` |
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

### Tables as programs print them, 1 January 2027

Every set before had simple columns that were lined up to the left. So on 1 January a [second program](../../worker/tests/text/odd.py) made tables that are lined up to the left, right or middle, one to three blanks apart, indented, drawn with five kinds of lines, with page headings, titles, totals and values that go on below. **The reader of the day before failed on many of them without a word,** for example by taking "Age Sex" for one column.

The first unseen set found a fault in the new reader too. Two files had "Full name" cut in two. That was fixed, so that set proves nothing any more, and another one was frozen with other words before its only run:

| | First set, 4,830 rows | **Second set, 4,592 rows** | The same second set with the old reader |
|---|---|---|---|
| Files read without a question | 100 of 120 | **106 of 120** | 70 of 120 |
| Files with a choice that holds the right reading | 5 | **6** | not counted |
| Files refused | 15 | **8** | not counted |
| Rows read right, with the right choice | 3,979 | **4,095** | 1,839 in the 70 files |
| **Rows read wrong** | **46** | **0** | 416 |
| **Rows lost** | 0 | **0** | 311 |
| Accepted though unclear | 0 | **2** | 6 |
| Set aside, and nobody could read them for sure | 82 | **56** | 27 |
| Set aside, although one reading was right | 8 | **3** | 34 |
| Rows in refused files | 715 | **436** | not counted |

**The 2 that were accepted though unclear:** "please turn over" stood below a row, and both pieces looked like values of their columns. It became a row of its own, and the row above it lost its rest. Such lines are set aside now. That was changed after the run, so the table stays as it is.

**The second set again, with the corrected reader,** on 1 January 2027, commit `168755a`. It is a check of the fix and no longer an unseen test, because the fix was made after seeing this set:

| | Read without a question, 106 files | With the right choice, 6 files | Together |
|---|---|---|---|
| Rows read right | 3,794 | 301 | 4,095 |
| **Rows read wrong** | **0** | **0** | **0** |
| **Rows lost** | **0** | **0** | **0** |
| **Accepted though unclear** | **0** | **0** | **0** |
| Set aside, and nobody could read them for sure | 53 | 5 | 58 |
| Set aside, although one reading was right | 3 | 0 | 3 |

The other 436 rows are in the 8 refused files. A second count, written apart from the one in the tests, gave the same numbers. With the reader from before the fix it found the 2 lines. This run compared the finding of the layout and the reading of the rows. It didn't go through an upload, Spark or the sandbox.

After the last change, 2,400 more files of the same program had 0 wrong, 0 lost and 0 accepted though unclear. 125 of them asked a person, and 101 were refused. Their words were known, so they are no unseen test.

**The price:** 4 files of the older sets are read with more care. 3 that were a choice or read before are refused, and 1 became a choice.

### Large files

A file of 202,001 rows then showed a fault that no small file had: **two torn records were joined into one, without a word.** One had lost its end, and the next its beginning. For a day the reader joined two lines only if the file seemed to show that they belong together. That wasn't enough either, so it [doesn't join any more](#two-lines-are-never-joined).

After that, 11 other large files with about 807,000 rows had 0 wrong and 0 lost. They come from the development words, so they are no unseen test.

These were run on 1 January 2027, on a laptop and without the sandbox. Every row was compared with the right one:

| File | Rows | Finding the layout | Reading and comparing | Memory of the worker | Result |
|---|---|---|---|---|---|
| Lined up, one blank apart | 200,000 | 1.1 s | 6.8 s | 512 MB | All right |
| Drawn with `│` | 200,000 | 1.9 s | 7.8 s | 610 MB | All right |
| 4% of the rows too short or too long | 200,000 | 1.5 s | 6.6 s | 510 MB | All right |
| Ten empty lines after every row | 60,000 | 0.3 s | 1.1 s | 152 MB | All right |
| Some values of 90,000 letters | 2,000 | 0.1 s | 0.3 s | 44 MB | All right |
| A quotation mark that never closes, in every row | 60,000 | 0.8 s | | | Refused, as it should be |

### Two lines are never joined

**One record over two lines and the halves of two torn records can look exactly the same.** `C00050;44;` and then `male;Butwal` is either one person, or the end of one and the beginning of another. Nothing in the file tells.

On 1 January 2027 a program tore 4,000 pairs of neighbours at random places and looked at what the reader made of them:

| The file has | Joined into one record before | Now |
|---|---|---|
| No column with free text | 21 of 4,000 | **0** |
| A column with free text, such as a note | **about 1,130 of 4,000** | **0** |

A joined pair is a record that never existed, with the values of two people. So both lines are set aside now, with their text, and a person sees them.

**The price:** 31 rows in all sets that were joined rightly before are set aside now. In the fresh set it is 11, so 4,237 rows are read right, and 91 are set aside although one reading was right. Still none is wrong and none is lost. The table above stays as it was at the first run.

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

**Verity doesn't read messy text files in general.** It reads the layouts in the [list above](#what-it-can-read), with damage like that in the tests. Everything else is refused, asked about or set aside. What is below was tried, and [tests](../../worker/tests/test_text.py) hold the borders.

| Not solved | What happens |
|---|---|
| A file with only words and no names, in which nothing of the first line comes again | **The first record is taken for the names.** Nothing in the file says otherwise. The preview shows it before anything is cleaned, so look at it |
| A record that goes on in the next line | Both lines are [set aside](#two-lines-are-never-joined). Only a value in quotation marks may go on in the next line |
| Names over two lines, such as "Policy" and "no" below it | The values are right, but the column is called "Policy", and "no" is a row that is set aside. You say what the column holds |
| Columns that are only one blank apart, in which the values don't show the border | You get a choice, or the file is refused. In 4 of 2,400 files no choice was right, so look at the preview |
| A list, a letter, `name=value`, or several records beside each other | Not a table. Refused, or asked about |
| A line that was cut off inside its last value | Can't be seen. The shorter value is taken |
| Names that are glued together, such as `customeridage` | Refused |
| Blanks between values and no line with names | Refused |
| Fewer than 20 complete rows | Fewer rows can be put right, so more are set aside |
| Lined up in more than 30 columns | Refused |
| Windows-1252, Excel, ZIP | Refused, with what to do instead |
| Values that were too many | Kept only in the original text of the row |
| About 50 MB | 34 MB with 400,000 rows took 15 seconds and 1.3 GB of the 2 GB that the sandbox has. A much larger file could run out, and then stops without a result |

## Where it is

[`TextCheck.cs`](../../backend/Verity.Api/Application/TextCheck.cs) finds the layout at upload, [`uneven.py`](../../worker/verity_worker/prepare/jobs/uneven.py) reads the rows, and [`audit_job.py`](../../worker/verity_worker/prepare/jobs/audit_job.py) checks them. The files are in [`worker/tests/text`](../../worker/tests/text), frozen by their fingerprint, and run with every push. [`mixed.py`](../../worker/tests/text/mixed.py) makes the fresh set again, byte for byte, and [`odd.py`](../../worker/tests/text/odd.py) the printed tables.
