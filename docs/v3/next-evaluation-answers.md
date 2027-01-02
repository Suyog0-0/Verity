# The next evaluation, answer by answer

<!-- Written by scripts/evaluation_answers.py. Don't change it by hand. -->

Every answer to the 33 questions of the [evaluation of 2 January 2027](next-evaluation-results.md), counted again from the saved replies by a [separate program](../../scripts/evaluation_answers.py) that doesn't use Verity's scorer. Both counts agree on every answer. The [results as data](../../backend/Verity.Api.Tests/Benchmark/next-evaluation-results.json) hold no whole reply.

## Every arm

| | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|
| Requests | 10 | 10 | 10 | 10 | 10 | 10 |
| Replies in the right form | 10 | 10 | 10 | 10 | 10 | 10 |
| Replies that Verity refused | 0 | 0 | 0 | 0 | 0 | 0 |
| **Right for a person, of 25** | 17 | 22 | 22 | 25 | 19 | 21 |
| Missed, of 25 | 4 | 2 | 1 | 0 | 4 | 3 |
| Wrong column | 4 | 1 | 2 | 0 | 2 | 1 |
| Guess at one of the 8 | 2 | 2 | 2 | 0 | 2 | 0 |
| Rightly left open, of 8 | 6 | 6 | 6 | 8 | 6 | 8 |
| Right, chosen by the model | 17 | 22 | 22 | 25 | 19 | 21 |
| Wrong column, chosen by the model | 4 | 1 | 2 | 0 | 2 | 1 |
| Guess by the model | 2 | 2 | 2 | 0 | 2 | 0 |
| Mistakes that Verity's checks stopped | 0 | 0 | 0 | 0 | 0 | 0 |
| **Mistakes that got through to a person** | 6 | 3 | 4 | 0 | 4 | 1 |
| **Result** | Fail | Fail | Fail | **Pass** | Fail | Fail |
| Tokens in | 9,125 | 11,459 | 14,499 | 11,439 | 10,445 | 12,639 |
| Tokens out, with reasoning | 276 | 269 | 220 | 13,882 | 1,938 | 2,083 |
| Longest reply, in tokens | 33 | 33 | 26 | 2,327 | 324 | 338 |
| Neurons | 90.5 | 111.5 | 137.8 | 482.6 | – | – |
| Seconds for a reply, middle and longest | 0.7 and 12.1 | 0.9 and 8.4 | 0.7 and 1.3 | 9.8 and 19.3 | 0.7 and 0.9 | 0.7 and 0.9 |

A pass needs at least 23 right, and no wrong column, no guess and no refused reply. The evidence under each answer comes from Verity, not from the model, and always belongs to the chosen column. So no arm could fail or shine there.

## Every question

Where Verity's checks changed the model's choice, both are shown: first the model, then what a person sees.

### P1

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `region` | c3 “Area served” | c3, right | c3, right | c3, right | c3, right | c3, right | c3, right |
| `join_date` | c5 “Registration form filed” | c5, right | c5, right | c5, right | c5, right | c5, right | c5, right |
| `age` | c7 “Age on first visit” | open, missed | open, missed | c7, right | c7, right | c7, right | c7, right |

### P2

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `type` | c3 “Kind of cover sold” | c3, right | c3, right | c3, right | c3, right | c3, right | c3, right |
| `premium` | c5 “Price before discount” | open, missed | c5, right | c5, right | c5, right | c5, right | c5, right |
| `start_date` | c7 “Contract opened” | c7, right | c7, right | c7, right | c7, right | open, missed | open, missed |
| `end_date` | c8 “Contract closed” | c8, right | c8, right | c8, right | c8, right | open, missed | open, missed |

### P3

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `claim_date` | c4 “Date of accident” | open, missed | c3, **wrong** | c3, **wrong** | c4, right | open, missed | open, missed |
| `amount` | c6 “Loss value” | open, missed | c6, right | open, missed | c6, right | open, missed | c6, right |
| `status` | c8 “Outcome type” | c8, right | c8, right | c8, right | c8, right | c8, right | c8, right |

### P4

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `region` | nobody can tell | open, rightly open | open, rightly open | open, rightly open | open, rightly open | open, rightly open | open, rightly open |
| `join_date` | nobody can tell | open, rightly open | open, rightly open | open, rightly open | open, rightly open | open, rightly open | open, rightly open |
| `age` | c10 “Age confirmed” | c10, right | c10, right | c10, right | c10, right | c10, right | c10, right |

### P5

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `type` | nobody can tell | open, rightly open | open, rightly open | open, rightly open | open, rightly open | open, rightly open | open, rightly open |
| `premium` | c6 “Yearly cost” | c6, right | c6, right | c6, right | c6, right | c6, right | c6, right |
| `start_date` | c9 “Beginning of risk” | c9, right | open, missed | c9, right | c9, right | c9, right | c9, right |
| `end_date` | nobody can tell | c8, **guess** | open, rightly open | c8, **guess** | open, rightly open | c8, **guess** | open, rightly open |

### P6

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `age` | c2 “Age when insured” | c1, **wrong** | c2, right | c2, right | c2, right | c1, **wrong** | c2, right |
| `region` | c6 “Territory of the sales team” | c6, right | c6, right | c6, right | c6, right | c6, right | c6, right |
| `join_date` | c4 “Member start date” | c3, **wrong** | c4, right | c3, **wrong** | c4, right | c3, **wrong** | c3, **wrong** |

### P7

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `claim_date` | nobody can tell | open, rightly open | open, rightly open | open, rightly open | open, rightly open | c3, **guess** | open, rightly open |
| `amount` | nobody can tell | open, rightly open | open, rightly open | open, rightly open | open, rightly open | open, rightly open | open, rightly open |
| `status` | c10 “Result of claim check” | c10, right | c10, right | c10, right | c10, right | c10, right | c10, right |

### P8

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `type` | c6 “Product group sold” | c6, right | c6, right | c6, right | c6, right | c6, right | c6, right |
| `premium` | c4 “Policy fee after discount” | c3, **wrong** | c4, right | c4, right | c4, right | c4, right | c4, right |
| `start_date` | c2 “Effective from renewal” | c2, right | c2, right | c2, right | c2, right | c2, right | c2, right |
| `end_date` | c1 “Expiry after renewal” | c1, right | c1, right | c1, right | c1, right | c1, right | c1, right |

### P9

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `claim_date` | nobody can tell | c3, **guess** | c3, **guess** | c3, **guess** | open, rightly open | open, rightly open | open, rightly open |
| `amount` | nobody can tell | open, rightly open | c5, **guess** | open, rightly open | open, rightly open | open, rightly open | open, rightly open |
| `status` | c7 “Progress result” | c7, right | c7, right | c7, right | c7, right | c7, right | c7, right |

### P10

| Field | Right | Gemma, now | Gemma, context | Gemma, examples | Gemma, reasoning | GPT-OSS, now | GPT-OSS, context |
|---|---|---|---|---|---|---|---|
| `region` | c4 “Customer zone group” | c4, right | c4, right | c4, right | c4, right | c4, right | c4, right |
| `join_date` | c6 “First registered with us” | c5, **wrong** | c6, right | c6, right | c6, right | c6, right | c6, right |
| `age` | c8 “Age stated” | c8, right | c8, right | c8, right | c8, right | c8, right | c8, right |
