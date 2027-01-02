# ChatGPT's assessment of the cases

On 2 January 2027 the owner asked ChatGPT to fill in the corrected [review sheet](case-review-sheet.md) for the [next evaluation](next-evaluation.md), as a reviewer would. **This is another AI assessment. It is not a review by a person, and it wasn't blind.** It is kept apart from the [first review by a person](case-review.md) and from the [AI assessment before](case-review-ai.md).

**If you want to fill in the sheet, do that first:** this page tells the answers.

[Why it proves nothing](#why-it-proves-nothing) · [Result](#result) · [All 33 answers](#all-33-answers) · [Its remarks](#its-remarks)

## Why it proves nothing

- **It wasn't blind.** The same conversation already had comparisons with the expected answers in it.
- **Two AI assessments that agree aren't two independent views.** The first one had the expected answers in view too. Which model that was isn't recorded, so it may have been the same one.
- **The version of ChatGPT isn't recorded.**

## Result

| Compared with | Same | Different |
|---|---|---|
| The [first reviewer](case-review.md#all-33-questions), a person | 21 | 12 |
| The [AI assessment before](case-review-ai.md#all-33-answers) | 33 | 0 |
| The expected answers in [`columns-holdout-4.json`](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-4.json) | 33 | 0 |

The same [12 questions](case-review.md#what-still-needs-a-person) still need a person. No case, expected answer, prompt, mark or hash was changed because of this, and it allows no request to a model.

## All 33 answers

As they were given. The first reviewer's answers were about the cases before the correction.

| File | Field | ChatGPT | First reviewer | AI before | Expected |
|---|---|---|---|---|---|
| P1 | `region` | c3 | c3 | c3 | c3 |
| P1 | `join_date` | c5 | c5 | c5 | c5 |
| P1 | `age` | c7 | c7 | c7 | c7 |
| P2 | `type` | c3 | c3 | c3 | c3 |
| P2 | `premium` | c5 | c5 | c5 | c5 |
| P2 | `start_date` | c7 | c7 | c7 | c7 |
| P2 | `end_date` | c8 | c8 | c8 | c8 |
| P3 | `claim_date` | c4 | c3 | c4 | c4 |
| P3 | `amount` | c6 | c5 | c6 | c6 |
| P3 | `status` | c8 | c8 | c8 | c8 |
| P4 | `region` | nobody can tell | c3 | nobody can tell | nobody can tell |
| P4 | `join_date` | nobody can tell | c7 | nobody can tell | nobody can tell |
| P4 | `age` | c10 | c10 | c10 | c10 |
| P5 | `type` | nobody can tell | c3 | nobody can tell | nobody can tell |
| P5 | `premium` | c6 | c5 | c6 | c6 |
| P5 | `start_date` | c9 | c8 | c9 | c9 |
| P5 | `end_date` | nobody can tell | c7 | nobody can tell | nobody can tell |
| P6 | `age` | c2 | c2 | c2 | c2 |
| P6 | `region` | c6 | c6 | c6 | c6 |
| P6 | `join_date` | c4 | c4 | c4 | c4 |
| P7 | `claim_date` | nobody can tell | c5 | nobody can tell | nobody can tell |
| P7 | `amount` | nobody can tell | c7 | nobody can tell | nobody can tell |
| P7 | `status` | c10 | c10 | c10 | c10 |
| P8 | `type` | c6 | c6 | c6 | c6 |
| P8 | `premium` | c4 | c4 | c4 | c4 |
| P8 | `start_date` | c2 | c2 | c2 | c2 |
| P8 | `end_date` | c1 | c1 | c1 | c1 |
| P9 | `claim_date` | nobody can tell | c3 | nobody can tell | nobody can tell |
| P9 | `amount` | nobody can tell | c6 | nobody can tell | nobody can tell |
| P9 | `status` | c7 | c7 | c7 | c7 |
| P10 | `region` | c4 | c4 | c4 | c4 |
| P10 | `join_date` | c6 | c6 | c6 | c6 |
| P10 | `age` | c8 | c8 | c8 | c8 |

## Its remarks

- **P4:** c3 and c4 can't be told apart for `region`, nor c6 and c7 for `join_date`. Their descriptions are the same.
- **P5:** no choice clearly is the type of insurance, and none clearly is an end date.
- **P7:** reported, opened and closed don't tell when the damage happened. c6 and c7 can't be told apart for `amount`.
- **P9:** the start and end of the policy don't tell the date of the claim, and the policy's price or yearly premium doesn't tell the claimed amount.
