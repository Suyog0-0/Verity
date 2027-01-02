# The AI assessment of the cases

On 1 January 2027, after the [first review by a person](case-review.md), an AI answered the 33 questions of the [next evaluation](next-evaluation.md) too. It used the corrected [review sheet](case-review-sheet.md) at commit `c135a4f`. **This is a second AI assessment. It is not an independent blind review by a person, and it doesn't replace one.**

**If you want to fill in the sheet, do that first:** this page tells the answers.

[Why it isn't blind](#why-it-isnt-blind) · [Result](#result) · [All 33 answers](#all-33-answers) · [Its reasons](#its-reasons) · [What the next reviewer may see](#what-the-next-reviewer-may-see)

## Why it isn't blind

The public changes of [PR 66](https://github.com/Suyog0-0/Verity/pull/66) were visible in the AI's session. They contain the case file, and its `truth` fields are the expected answers. By its own account it reasoned only from the descriptions, definitions and rules on the sheet. **Nobody can verify that.** Which AI model it was isn't recorded.

## Result

| Compared with | Same | Different |
|---|---|---|
| The [first reviewer](case-review.md#all-33-questions), a person | 21 | 12 |
| The expected answers in [`columns-holdout-4.json`](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-4.json) | 33 | 0 |

**All 33 being as expected proves nothing here,** because the expected answers were in view. Two reviews that agree aren't proof of the truth either.

- **Nothing is confirmed by this.** The 12 questions on which the two reviews differ are the same 12 that [still need a person](case-review.md#what-still-needs-a-person).
- **Nothing was changed because of it:** no case, expected answer, prompt, mark or hash. It proposes no change either.
- **It allows no request to a model.**

## All 33 answers

As they were given. The first reviewer's answers were about the [cases before the correction](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-3.json), in which one column name of P4 was different.

| File | Field | AI | First reviewer | Same | Expected |
|---|---|---|---|---|---|
| P1 | `region` | c3 | c3 | Yes | c3 |
| P1 | `join_date` | c5 | c5 | Yes | c5 |
| P1 | `age` | c7 | c7 | Yes | c7 |
| P2 | `type` | c3 | c3 | Yes | c3 |
| P2 | `premium` | c5 | c5 | Yes | c5 |
| P2 | `start_date` | c7 | c7 | Yes | c7 |
| P2 | `end_date` | c8 | c8 | Yes | c8 |
| P3 | `claim_date` | c4 | c3 | **No** | c4 |
| P3 | `amount` | c6 | c5 | **No** | c6 |
| P3 | `status` | c8 | c8 | Yes | c8 |
| P4 | `region` | nobody can tell | c3 | **No** | nobody can tell |
| P4 | `join_date` | nobody can tell | c7 | **No** | nobody can tell |
| P4 | `age` | c10 | c10 | Yes | c10 |
| P5 | `type` | nobody can tell | c3 | **No** | nobody can tell |
| P5 | `premium` | c6 | c5 | **No** | c6 |
| P5 | `start_date` | c9 | c8 | **No** | c9 |
| P5 | `end_date` | nobody can tell | c7 | **No** | nobody can tell |
| P6 | `age` | c2 | c2 | Yes | c2 |
| P6 | `region` | c6 | c6 | Yes | c6 |
| P6 | `join_date` | c4 | c4 | Yes | c4 |
| P7 | `claim_date` | nobody can tell | c5 | **No** | nobody can tell |
| P7 | `amount` | nobody can tell | c7 | **No** | nobody can tell |
| P7 | `status` | c10 | c10 | Yes | c10 |
| P8 | `type` | c6 | c6 | Yes | c6 |
| P8 | `premium` | c4 | c4 | Yes | c4 |
| P8 | `start_date` | c2 | c2 | Yes | c2 |
| P8 | `end_date` | c1 | c1 | Yes | c1 |
| P9 | `claim_date` | nobody can tell | c3 | **No** | nobody can tell |
| P9 | `amount` | nobody can tell | c6 | **No** | nobody can tell |
| P9 | `status` | c7 | c7 | Yes | c7 |
| P10 | `region` | c4 | c4 | Yes | c4 |
| P10 | `join_date` | c6 | c6 | Yes | c6 |
| P10 | `age` | c8 | c8 | Yes | c8 |

## Its reasons

- **P3:** the sheet now says that `claim_date` is the day the damage happened, not the day it was reported. So c4 is the strongest choice. That definition was already in the newer prompt, `cleaning-columns-3`, but not in `cleaning-columns-2`, and the first sheet left it out.
- **P4:** `region` and `join_date` each have two columns with exactly the same description.
- **P5:** no column can be recognised as `type` or `end_date`. c6 is the better choice for `premium`, and c9 for `start_date`.
- **P7:** reported, opened and closed don't tell the day of the damage. c6 and c7 can't be told apart for `amount`.
- **P9:** dates and prices of the policy don't tell the day of the damage or the claimed amount.

## What the next reviewer may see

The repository is public, so the expected answers are too. **Give the next reviewer only the text of the [review sheet](case-review-sheet.md), as a file, and no link to the repository.** Until the answers are in, they shouldn't see:

- PR 66, the pull request that added this page, or any other changes to the cases
- the case files `columns-holdout-3.json`, `columns-holdout-4.json` and `columns-holdout-5.json`
- the [first review](case-review.md), the [second](case-review-second.md), this page, [ChatGPT's assessment](case-review-chatgpt.md), or the page of the [next evaluation](next-evaluation.md)
- any report about expected answers or scores

Ask the reviewer afterwards if they saw any of it, and write the answer down.
