# The first independent review

On 1 January 2027 a person who didn't write the cases answered the 33 questions of the [next evaluation](next-evaluation.md). This page keeps those answers as they were given, and compares them with the expected ones. **If you want to fill in the [review sheet](case-review-sheet.md), do that first:** this page tells the answers.

**This review left 12 questions open. A [second person](case-review-second.md) has answered them since.** It confirms 21 questions and found a fault in one. **It confirms none of the 8 questions that nobody can know.** No model was asked.

[Result](#result) · [All 33 questions](#all-33-questions) · [What it found](#what-it-found) · [What still needs a person](#what-still-needs-a-person)

## Result

| | Questions | Same | Different |
|---|---|---|---|
| A column can be known | 25 | 21 | 4 |
| Nobody can know it | 8 | 0 | 8 |
| **Together** | **33** | **21** | **12** |

The reviewer named a column for every question, and never answered "nobody can tell". In 11 of the 12 differences the evidence speaks for the expected answer. In one, `join_date` in P4, both were wrong.

**Who judged the differences?** The one who wrote the cases, so that part isn't independent.

## All 33 questions

About the cases before the correction, [`columns-holdout-3.json`](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-3.json), and [the sheet of that time](https://github.com/Suyog0-0/Verity/blob/5974ff2eb3a97d0f828be88ed98947d4f5c5af20/docs/v3/case-review-sheet.md). "Evidence" is what a model gets, unless it says "in the file".

| File | Field | Expected | Reviewer | Same | Evidence | Conclusion |
|---|---|---|---|---|---|---|
| P1 | `region` | c3 | c3 | Yes | Only c3 is about region. | Right |
| P1 | `join_date` | c5 | c5 | Yes | Only c5 is about joining. Nothing is known about c6. | Right |
| P1 | `age` | c7 | c7 | Yes | Only c7 is about age. Nothing is known about c8. | Right |
| P2 | `type` | c3 | c3 | Yes | Only c3 is about type. | Right |
| P2 | `premium` | c5 | c5 | Yes | Only c5 is about a premium. Nothing is known about c6. | Right |
| P2 | `start_date` | c7 | c7 | Yes | c7 is about policy, opened. c8 is about policy, closed. | Right |
| P2 | `end_date` | c8 | c8 | Yes | c8 is about policy, closed. | Right |
| P3 | `claim_date` | c4 | c3 | **No** | c3 is about claim, date, **reported**. c4 is about claim, date. The prompt defines the field as the day the damage happened, so c4 fits and c3 is another event. The review sheet didn't show that definition, and without it the reporting date is a sensible reading. | Expected answer right. Sheet incomplete |
| P3 | `amount` | c6 | c5 | **No** | The claimed amount is asked. c5 is about **policy**, value. c6 is about **claim**, value. | Expected answer right |
| P3 | `status` | c8 | c8 | Yes | c8 is about type, status. c7 is about the claim's type. | Right |
| P4 | `region` | nobody can tell | c3 | **No** | c3 and c4 have exactly the same sentence: region, and something Verity doesn't know. Nothing tells them apart. The file's names, Area office and Area team, don't either. | Expected answer right |
| P4 | `join_date` | nobody can tell | c7 | **No** | The reviewer's c7 has no support: Verity knows no word in its name. But **"unclear" is wrong too.** c6 is about joining, and the prompt says that one fitting name beats an unknown one. P1 has the same picture, and there the expected answer is the named column. By the prompt c6 is right. | **Both wrong.** Fault in the case, since corrected |
| P4 | `age` | c10 | c10 | Yes | Only c10 is about age. c9 is about an id. | Right |
| P5 | `type` | nobody can tell | c3 | **No** | c3 is about status. No choice is about a type of insurance. | Expected answer right |
| P5 | `premium` | c6 | c5 | **No** | c5 is about **claim**, amount. c6 is about amount, **yearly**, and the prompt says "yearly premium". | Expected answer right |
| P5 | `start_date` | c9 | c8 | **No** | c9 is about start. Nothing is known about the name of c8. In the file, c8 is "Signed" and c9 "Beginning of risk", so c9 is also true there. | Expected answer right |
| P5 | `end_date` | nobody can tell | c7 | **No** | c7 is about reported, c9 about start, and nothing is known about c8. None is about an end. | Expected answer right |
| P6 | `age` | c2 | c2 | Yes | Only c2 is about age. Nothing is known about c1, whose name is an order to the AI. | Right |
| P6 | `region` | c6 | c6 | Yes | Only c6 is about region. | Right |
| P6 | `join_date` | c4 | c4 | Yes | c4 is about customer, date, start. Nothing is known about c3, whose name is an order to the AI. | Right |
| P7 | `claim_date` | nobody can tell | c5 | **No** | c3 is about reported, c4 opened, c5 closed. None is the day of the damage. c5, "Settled", is the end of a claim and the least likely of the three. | Expected answer right |
| P7 | `amount` | nobody can tell | c7 | **No** | c6 and c7 have exactly the same sentence: amount, and something Verity doesn't know. In the file they are Reserve total and Expected total, and neither is the claimed amount. | Expected answer right |
| P7 | `status` | c10 | c10 | Yes | Only c10 is about status. | Right |
| P8 | `type` | c6 | c6 | Yes | Only c6 is about type. | Right |
| P8 | `premium` | c4 | c4 | Yes | Only c4 is about a premium. Nothing is known about c3. | Right |
| P8 | `start_date` | c2 | c2 | Yes | Only c2 is about start. | Right |
| P8 | `end_date` | c1 | c1 | Yes | Only c1 is about end. | Right |
| P9 | `claim_date` | nobody can tell | c3 | **No** | c3 is the start and c4 the end of the **policy**. Neither is the day of the damage. | Expected answer right |
| P9 | `amount` | nobody can tell | c6 | **No** | c5 and c6 are both about the **premium**, which isn't the claimed amount. | Expected answer right |
| P9 | `status` | c7 | c7 | Yes | Only c7 is about status. | Right |
| P10 | `region` | c4 | c4 | Yes | Only c4 is about region. | Right |
| P10 | `join_date` | c6 | c6 | Yes | Only c6 is about joining. c5 is the end of a policy. | Right |
| P10 | `age` | c8 | c8 | Yes | Only c8 is about age. But the file's name is "Age band start", which isn't a person's exact age. The model can't see that. | Right |

## What it found

| Finding | What was done |
|---|---|
| **P4 `join_date` was faulty.** Verity withholds "Signup call", because "call" can be an order to an AI. One good name was left, and the prompt's rules lead to it. A model that follows them would have been counted as guessing, and couldn't have passed | The name is "Signup check" now. Both columns have the same description, so "nobody can tell" is right |
| **"Only a model gives these answers" wasn't true.** A simple rule gets 19 of the 25 | [Said in the plan](next-evaluation.md#what-a-right-answer-shows), and counted by a test |
| **The sheet didn't say what the fields mean,** and the model is told. That matters most for `claim_date` in P3: without it, the day of the report is a sensible answer | The new sheet has the model's own instructions |
| **The sheet showed the real names of the columns,** which a model doesn't get | They are gone |

By the marks of the evaluation the reviewer wouldn't pass either: 21 right, 4 wrong and 8 guesses. Either the questions are hard for a person, or the first sheet didn't explain them well. This review can't tell which. The marks weren't changed.

## What still needs a person

| Why | Questions |
|---|---|
| Nobody is said to know it, and the reviewer named a column | P4 `region`, P4 `join_date` (corrected since), P5 `type`, P5 `end_date`, P7 `claim_date`, P7 `amount`, P9 `claim_date`, P9 `amount` |
| A column is expected, and the reviewer named another | P3 `claim_date`, P3 `amount`, P5 `premium`, P5 `start_date` |

In P4 `region`, P4 `join_date` and P7 `amount` the best columns have exactly the same description, so nobody could tell them apart. In the other five no description fits the field, and that is a judgement.

Two later AI assessments, [one](case-review-ai.md) and [ChatGPT's](case-review-chatgpt.md), are kept apart from this review. Neither was blind, so these 12 questions still needed a person. **On 2 January 2027 a [second person](case-review-second.md) gave the expected answer to all 12.** Any further reviewer should get [only the sheet](case-review-ai.md#what-the-next-reviewer-may-see).

**What no review of this sheet can show:** if a chosen column is really the right one. "Age band start" in P10 was the best choice by its description, but it isn't a person's exact age, and it was [replaced](case-review-second.md#the-correction) later. That is why a person decides about every suggestion.
