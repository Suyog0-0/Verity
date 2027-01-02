# What V2 can do: the baseline for V3

> [!NOTE]
> These are V2's own results, **without AI**, measured on 27 December 2026 with invented data. A later milestone counts as an improvement only if it beats them.

[Ask](#ask) · [Cleaning](#cleaning) · [Measure it again](#measure-it-again) · [What this doesn't show](#what-this-doesnt-show)

**Measured version:** `v2.0.0` (`2bed055`). M1 changes neither Ask nor cleaning, so the tests on `v3-dev` measure the same code.

## Ask

515 invented questions: 365 in [`AskCorpus.cs`](../../backend/Verity.Api.Tests/AskCorpus.cs), each with the reading it must get, and 150 everyday ones in [`AskGateTests.cs`](../../backend/Verity.Api.Tests/AskGateTests.cs).

| What V2 does | Questions |
|---|---|
| Answers | 352 |
| Asks back, with choices | 39 |
| Refuses, with a reason | 124 |

| Why it refuses | Questions |
|---|---|
| A word it doesn't know | 45 |
| Not clear what is asked | 30 |
| Not in the data | 27 |
| A calculation it can't do, such as a change or a forecast | 9 |
| Several questions in one | 5 |
| Single records | 4 |
| Limits that contradict each other | 3 |
| A sign of personal details | 1 |

**352 of 515 isn't an accuracy.** Many of these questions should be refused: some are hostile, unclear or about something else. The rules were also improved with these questions, so new wording does worse. When the rules were new, two sets of unseen questions measured that: V2 read 36 of the first 47 and 31 of the next 39. It misread none.

**For M5:** the 352 must keep their answers. The gain must come from questions V2 can't answer today, such as those that need several queries.

## Cleaning

V2 has 14 fixed operations and asks a person about the rest.

### Errors planted on purpose

17,871 rows (5,030 customers, 7,989 policies, 4,852 claims) with 745 planted errors, from the [data generator](../learn/phase-1.md). Of these, 410 can be corrected: 150 regions and 260 dates. V2 asks 13 questions about them.

| | Nobody answers | Somebody answers all 13 correctly |
|---|---|---|
| Regions corrected | 0 of 150 | 150 of 150 |
| Dates corrected | 0 of 260 | 256 of 260. The other 4 rows belong to a record that was set aside |
| Rows ready to load | 16,177 | 17,306 |
| Rows without an error, set aside with the record they belong to | 949 | 226 |
| The other planted errors | All set aside or removed | All set aside or removed |
| Final checks failed | 0 | 0 |

V2 already suggests the right answer to 11 of the 13 questions. The other two ask what `Mid` and `Centre` mean. **So this data leaves little for AI to improve.**

### Files with unfamiliar columns

Three batches from [`test_prepare_files.py`](../../worker/tests/test_prepare_files.py):

| Batch | Questions about columns | Right suggestion | Other questions |
|---|---|---|---|
| Other capitals, such as `policyId` | 11 | 11 | 0 |
| Other words, such as `Years old` for age | 16 | 16 | 1 |
| Split, joined and missing columns | 16 | 12 | 4 |

V2 finds no suggestion when one column holds two things (`North / F`), when a date is spread over three columns, or when the value is in no column at all.

**For M2:** suggest more of what V2 can't, ask less, and never be wrong more often. V2 made no wrong suggestion here.

## Measure it again

No key or live database is needed. The cleaning part needs Docker, and takes about four minutes.

```bash
cd backend/Verity.Api.Tests && dotnet run -- -method '*The_baseline_of_V2*'
```

```bash
docker build -t verity-sandbox:phase0 worker/sandbox && cd worker && uv run pytest tests/test_v2_baseline.py
```

Both fail if a number on this page, a question or a generated file changes. GitHub runs them after every merge. The generator's seed for this data is public, and isn't the one behind the live data.

## What this doesn't show

- **Everything is invented,** by the same project that wrote the rules. Real files are messier.
- **The unfamiliar files are few and small:** three batches, 13 rows at most in a file. M2 needs more of them, and some must stay unseen while prompts are written.
- **The questions were partly used to improve V2.** M5 needs a set that nobody has tuned for. The [benchmark plan](benchmark-plan.md#ask-tests) has 50 other questions for the models.
- **One wrong answer of V2 was found later:** it answered "What will our claims be in 2027?" with 0. Since 28 December 2026 it refuses, as [X1](benchmark-plan.md#ask-tests) requires. The numbers on this page didn't change.
- **The time a person needs** to answer wasn't measured.
- **No model was measured here.** What one real model did is in the [first pilot](ai-provider-integration-readiness.md#result-of-the-first-run).
