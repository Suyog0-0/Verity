# Cleaning steps

Verity cleans files with a fixed list of steps. A plan can only hold steps from that list, whoever suggested them: a person, a rule or an AI. **Nobody's text ever becomes code.** This page is about `v3-dev`. V2, which is live, has the older steps only.

**In short:**

1. The list is one file: [`operations.json`](../../worker/rules/operations.json), with 19 steps.
2. On 71 messy values that the new steps had never seen, the old engine got 35 right and 1 wrong. The new one gets **70 right and 0 wrong**, and sets 1 aside.
3. No model had a part in this. It says nothing about AI.

[How a plan runs](#how-a-plan-runs) · [The steps](#the-steps) · [How well it works](#how-well-it-works) · [What it can't read](#what-it-cant-read) · [A new step](#a-new-step)

## How a plan runs

```mermaid
flowchart LR
  F[Files] --> P[Measure every column]
  P --> Q[Questions]
  Q --> H1[A person answers]
  H1 --> L[Plan, only steps from the list]
  L --> C{Check}
  C -->|unknown step, wrong column,<br/>wrong value or order| X[Refused]
  C --> H2[A person approves]
  H2 --> S[Sandbox runs exactly this plan]
  S --> A[Separate checker works it out again]
  A --> H3[A person approves the result]
```

- The **original file never changes.** Every changed value and every row that was set aside can be traced back to its line.
- The **checker** doesn't use the cleaning code. It is plain Python without Spark, with its own table of months, and works every new value out again. A test makes each new step go wrong on purpose, and the checker stops it each time.
- **An order, not a graph.** The steps run in ten stages, always the same: `place, copies, tidy, read, unit, doubt, same, ids, order, parents`. Each needs the one before it for all rows, so there is nothing to branch or to run side by side. A graph would add ways to be wrong and no plan that can't be written today.

## The steps

`operations.json` says for each step: its version, stage and purpose, the kinds of columns it fits, its parameters, what happens to empty values and to rows, what gets lost, how risky it is, and how the checker proves it. New in V3:

| Step | What it does | Lost |
|---|---|---|
| `tidy_text` | Removes characters nobody can see, and turns unusual spaces into ordinary ones | Nothing you can see |
| `read_whole` | Reads `45.0` or `45 years` as 45 | The word beside the number |
| `tidy_id` | Writes `c-00123` as `C00123` | Nothing |
| `set_aside_unread` | Sets aside the rows of a text file that nobody could split into columns for sure: [messy text files](text-files.md) | Nothing. The whole original row is kept |
| `drop_same_after_cleaning` | Keeps one of several rows that are the same once they are cleaned | Nothing. The row it equals is named |

`parse_dates` knows 13 more forms, such as `3/4/2020`, `3 April 2020` and `2020-04-03 14:30`. If a form can be read in two ways, a person decides. `read_numbers` knows more ways to write a currency, and never puts two currencies in one column.

**A mistake of the old engine is fixed.** It looked for equal rows before cleaning. So one record that was written in two ways, once with `2020-04-03` and once with `3 April 2020`, looked like two different records with the same id, and both were set aside.

A **model** can still only suggest the steps it knew before. The new ones never go into what it is told.

## How well it works

Two sets of invented messy values, written before the steps. The second one was run once with each engine, after the steps were finished.

| | Values and pairs of rows | Old engine | New engine |
|---|---|---|---|
| [Used while building](../../worker/tests/messy/development.json) | 74 | 32 right, 42 set aside, 0 wrong | **74 right** |
| [Unseen](../../worker/tests/messy/holdout.json) | 71 | 35 right, 35 set aside, **1 wrong** | **70 right**, 1 set aside, 0 wrong |

"Right" includes values that must be set aside and were. The miss is `1st May 2018`. It stays missed: a rule made for it would turn the unseen set into one that was used while building. Both files are frozen by their fingerprint, and both run on GitHub with every push.

**The limit of this:** the same author wrote the values and the steps. The next honest test is a real file from somebody else, and using one needs a yes.

## What it can't read

If no step can read a value, its row is set aside. The plan then names the column, the form of the value, such as `9aa Aaa 9999`, and how often it occurs. That is the wish for a new step. A person reads it, and nothing runs because of it.

| Not read | What happens |
|---|---|
| Excel and ZIP files, and UTF-16 without its mark | Refused at upload, with what to do instead |
| Text in Windows-1252 | Refused at upload |
| Rows with too few or too many values | Put right if only one way makes sense, and otherwise set aside: [messy text files](text-files.md) |
| `1st May 2018`, years with two digits, ids without their letters | Set aside |
| Two currencies in one column | Set aside. Verity has no exchange rates |

**Columns with unfamiliar names.** For an id or a category, Verity suggests a column by its values alone, but only if no other column fits and it fits no other field. For dates and numbers it never does: any date could be a birthday. The suggestion reads "Looks likely", isn't selected, and a person decides.

## What was looked at again

On 1 January 2027 the engine was read once more for gaps. **No step was added,** because no real file has shown that one is missing.

| Question | Today |
|---|---|
| Put steps together | Yes, in ten fixed stages. Nothing was found that needs another order |
| Versions | Each step has one, and a plan with an outdated one doesn't run |
| What must be true before | The plan is checked for steps, columns, values and order |
| What must be true after | A separate checker works every change out again, and Great Expectations checks the approved result |
| Undo | Not needed. The original file never changes, and a new plan starts from it |
| See it before it runs | The plan shows an example before and after, and how many values or rows it touches at most |
| One step fails | The whole run stops and nothing is kept. There is no half-cleaned result |
| Who did what | Every changed value and every row set aside names its step and its original line |
| A new step without a new table | Yes. Steps are in `operations.json`, and plans are stored as JSON |

**The first candidate is dates such as `1st May 2018`.** They are clear, and a small change would read them. The plans of real files will show how often they occur, under the values nobody could read.

## A new step

1. Add it to `operations.json`. A test fails if anything is missing.
2. `cleaning.py`: a method with the same name in `Job`. `plan.py`: when it is proposed, in `build()`, and how it is written, in `render()`.
3. `audit_job.py`: work the result out again **without** the code from step 2.
4. `rules.ts` and `Explanations.cs`: the words for people.
5. `test_messy.py`: values it must read, values it must leave alone, and a slip that the checker has to catch.

If its meaning changes later, raise its `version`. Every plan holds the versions of its steps. If one has changed since the approval, the plan doesn't run, and a person approves a new one. Plans that were approved before V3 hold no versions, so they need a new approval too.
