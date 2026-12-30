# M2: cleaning suggestions, measured without a model

> [!IMPORTANT]
> **These numbers say nothing about how good an AI is.** No model was asked. They show what V2 can't settle on new files, and what suggestions could carry at most. Whether a real model gets there is **still open**. A [first pilot](ai-provider-integration-readiness.md#result-of-the-first-run) with one other invented case got no usable reply, and the benchmark hasn't begun.

[The files](#the-files) · [Results](#results) · [What was checked](#what-was-checked) · [Limits](#limits) · [Still open](#still-open) · [Measure it again](#measure-it-again)

## The files

Four invented batches, written after the rules, the word list and the prompt. Nothing was changed afterwards to make a file fit. Every file has 40 rows and went through the real Prepare worker.

| Batch | What is hard about it |
|---|---|
| **codes** | Short headers such as `LOB` and `REGION_CD`, and codes in place of words |
| **hostile** | Names, emails, phone and passport numbers, and commands to an AI, in headers and in values |
| **mixed** | Three ways to write a date, inconsistent words, empty cells, broken ids, decimal commas |
| **unclear** | Headers that say little, two columns that fit the same field, and regions written as 1 to 5 |

## Results

V2 asks a person about everything it can't settle, and marks an answer when it has a good reason. So "marked right" is what V2 already offers.

| | Column questions | Value questions |
|---|---|---|
| Asked by V2 | 32 | 38 |
| Marked right by V2 | 2 | 22 |
| Marked wrong by V2 | 0 | 1 |
| Could be answered by a perfect suggestion | 31 | 34 (36 before the [stricter filter](privacy.md)) |
| Confirmations a person would need for those | 31 | 13 |

- **The gap is in the columns.** V2 marks 2 of 32. For 30 of the 32, Verity can tell a model what the right column's name is about. For the others, only the look of the values is left to go by.
- **Grouping saves clicks.** One confirmation covers all codes of a field: 13 in place of 34.
- **Five answers can't be reached.** Four times the filter keeps something back: a column called `Key`, the value `Midlands`, and `f` and `m` in a column called `Class`, whose name doesn't say that it holds a gender. V2 marks those two right by itself. `South East` has no single right answer.
- **Three of the 31 columns take luck.** The right column and a wrong one have the same facts there, so an honest suggestion reaches 28. The benchmark [counts them as unknowable](benchmark-plan.md#questions-without-an-answer).

"Perfect" means that the test wrote the reply from the known truth. A real model will do worse.

## What was checked

A fake model with fixed replies stands in, and exists only in the test project.

| Subject | What the tests show |
|---|---|
| **Personal details** | None of the names, contact details, ids, dates or commands in the hostile files reach the summary. Personal columns aren't even offered as a choice, and stay closed if a person picks one by hand |
| **Wrong replies** | Unknown questions, columns, values, operations or fields, contradictions, missing evidence, links, code and SQL are refused, always the whole reply |
| **Correction** | One. After a second wrong reply it ends. A provider that fails isn't asked again |
| **Repeats** | Twelve requests at once make one call. Four attempts for one preparation, then no more |
| **Changes** | A new upload, other measurements or a batch that moved on make old suggestions disappear |
| **Other people** | They can neither see nor ask for suggestions, and nobody can write them directly |
| **No provider** | Nothing about suggestions is on the page, and V2's questions work as before |

## Limits

- **The filter isn't proof.** It was made stricter twice after this measurement, and [has its own tests](privacy.md). The numbers above are from today's filter. In a column called `Region`, `SW` can still be somebody's initials and "West" a surname, if nothing else in the column shows it. So don't call the summary anonymous.
- It knows English words only. Columns with other names lose their name, and their values stay here.
- Codes with a digit never go to a model, so there are no suggestions for regions written as 1 to 5.
- How a file is laid out isn't part of the suggestions.
- Four small batches are a start, not proof for all files. A real model needs more of them.

## Still open

Before the AI part of M2 can be accepted:

1. The owner approves a provider, and decides whether a filtered summary may go to it.
2. The model suggests answers for these files several times, and each one is compared with the truth: right, wrong, or left open. The [benchmark plan](benchmark-plan.md#cleaning-tests) says how.
3. It has to reach the [approved pass marks](benchmark-plan.md#pass-marks): better than V2 on columns and values, without being wrong more often, and without a failed safety test.

## Measure it again

The files and their truth are in [`test_held_out.py`](../../worker/tests/test_held_out.py). What the worker asked is recorded in `held_out.json`, which [`HeldOutTests.cs`](../../backend/Verity.Api.Tests/HeldOutTests.cs) reads. Both tests run on every push.

```bash
cd worker && uv run pytest tests/test_held_out.py
```

```bash
cd backend/Verity.Api.Tests && dotnet run -- -class Verity.Api.Tests.HeldOutTests
```
