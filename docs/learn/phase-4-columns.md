# Files with other columns

Phase 4 of the [next version](../development.md#what-comes-next), second part. The first part is the [second approval](phase-4-output-approval.md).

> [!IMPORTANT]
> Live since 25 December 2026, in the database, the API and the website. One invented customers file was matched this way on the live site. Policies and claims were tested only on a computer: [what was checked where](../release-phases-3-5.md#what-is-live).

Verity knows three files: customers, policies and claims. Until now their columns needed exactly Verity's names. Now a file may say `Cust No` instead of `customer_id`, or `£1,234.50` instead of `1234.50`. **You confirm what each column is. Verity suggests, but never decides.** No AI is involved.

## The way of such a file

```mermaid
flowchart TB
    U["Upload: the API reads the file<br/>and notes how it is laid out"] --> T["A worker makes a plain table<br/>with the columns c1, c2, ..."]
    T --> Q1(["You say which column is which"])
    Q1 --> M["Measure the values"]
    M --> Q2(["You settle unclear values"])
    Q2 --> P(["First approval: the plan"])
    P --> C["PySpark cleans a copy"]
    C --> A["Row checks, against the uploaded file"]
    A --> S(["Second approval: the result"])
```

*A file with exactly Verity's columns skips the first question and goes the way it always did.*

If you change your mind about a column later, the questions that followed from it leave the page, and any approval is withdrawn. The same question asked again comes back with the answer you gave.

## Which column is which

A column with exactly the right name needs no question. For each of the others Verity asks one, and it can't be skipped, because a row without that column can't be used. Each choice says how many of its values look right.

One choice may be marked **Looks likely**. That needs both:

1. The name is on a fixed list, [`column_names.json`](../../worker/rules/column_names.json), such as `Client No` for `customer_id`.
2. At least half of the values look right.

If two columns fit equally well, none is marked. If no choice is right, revise the batch and upload another file.

## The operations

Each one is written once, for all files. Your answers only choose among them. Nothing from a file or an answer is ever run as code.

| Operation | Example | Comes from |
|---|---|---|
| Take a column | `Cust No` is `customer_id` | Your answer, or an exact name |
| Split a column | `North / F` gives a region and a gender | Your answer |
| Join columns | `Year`, `Month`, `Day` give one date. `Home phone` or `Mobile`, whichever is filled | Your answer |
| Fill one value | Every row is `motor`. Only for type, status, region and gender | Your answer |
| Read a number | `£1,234.50` or `1.234,50` gives `1234.50` | Your answer |
| Take the id out of a text | `Policy P000123` gives `P000123` | Your answer |
| Convert a unit | A monthly premium times 12. Also quarterly and half-yearly | Your answer |

What doesn't fit is never bent until it does:

| Case | Result |
|---|---|
| A text that can't be split, or holds two ids | The row is set aside with its original value |
| A number that doesn't fit the way you chose | The same |
| Two currencies in one column | No question. Those rows are set aside, because Verity can't exchange money |
| A column that nobody uses | Listed in the plan as not used |
| One column used for two things | Pointed out in the plan |

## Types

Every column of Verity has one type: id, whole number, number, date or category. The plan says where each column comes from, and which values don't fit its type, with a count. A value of the wrong type is never turned into something else. It is asked about if an answer could settle it, and otherwise set aside.

## What is refused at upload

The message names the problem and never quotes the file.

| Code | Why |
|---|---|
| `missing_column` | Something Verity needs is missing, and no other column could hold it |
| `duplicate_column` | Two columns have the same name |
| `unnamed_column` | A column has no name |
| `no_header` | The first line looks like a record |
| `invalid_header` | More than 60 columns, or a name that is too long or spans lines |

Until now a file with one extra column was refused too. It is accepted now, and the plan lists that column as not used.

## How it is checked

The row checks don't use the cleaning code. For these files they work out every value again, straight from your upload:

- Each value has to stand in the uploaded file, word for word, at the place that was noted.
- Each column has to hold exactly what its operation gives, down to the last decimal.
- If one value differs, nothing is kept.

A test for each of the seven operations changes one value on purpose, and each time the checks stop the run.

The review shows the line in your file beside each row.

## Ten invented files

| Result | Files |
|---|---|
| Finished after questions, without an error | 9 |
| Not possible | 1. It had no join date and no column that could hold one, so it was refused at upload |

They are in [`test_prepare_files.py`](../../worker/tests/test_prepare_files.py). A simple list of names was enough to suggest a match for almost every column, so no AI model was added.

## Before a release

1. Do everything listed for the [second approval](phase-4-output-approval.md#before-a-release), with one more migration at the end of step 2: `20261227090000_unfamiliar_files.sql`.
2. The new worker has to run before anyone uploads a file with other columns. An older one stops such a run and keeps nothing.

**To go back**, return the website, then the API, and leave the migration. First finish or revise the batches that wait for an answer about a column.

## Limits

- Only customers, policies and claims. Nothing else is recognised.
- A premium is meant for one year. Verity recognises a monthly, quarterly or half-yearly one only by its name, so check the plan if the name doesn't say.
- A column whose name is exact but wrong isn't asked about. The plan shows it.
- At most 36 choices are shown for a question, the best fitting first.

**Related:** [Text files in other formats](phase-5-text-files.md) · [Questions, plans and the first approval](phase-3-approvals.md) · [The second approval](phase-4-output-approval.md) · [Workflows](technical/workflows.md) · [Database](technical/database.md)
