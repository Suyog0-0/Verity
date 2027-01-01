# Review sheet for the next evaluation

For somebody who didn't write the cases. It has no answers in it, so please fill it in **before** you look at [the expected ones](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-3.json) (`truth`) or [the questions for the review](next-evaluation.md#the-independent-review), which tell some of them. All names are invented.

For each question write the column that a careful person would choose, or "nobody can tell". Use only what the model sees. The name in the file is there so that you can also say if the expected answer would be true.

## P1: customers

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Area served | The name of c3 is about region, and something Verity doesn't know |
| c4 | Stage | The name of c4 is about status |
| c5 | Registration form filed | The name of c5 is about joined, and something Verity doesn't know. Most filled rows in c5 look like a value for join_date |
| c6 | Last visit | Verity knows no word in the name of c6. Most filled rows in c6 look like a value for join_date |
| c7 | Age on first visit | The name of c7 is about age, and something Verity doesn't know. Most filled rows in c7 look like a value for age |
| c8 | Visits | Verity knows no word in the name of c8. Most filled rows in c8 look like a value for age |

| Which column is | Choices | Your answer |
|---|---|---|
| `region` | c3, c4, c5, c7 | |
| `join_date` | c5, c6 | |
| `age` | c7, c8 | |

## P2: policies

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Kind of cover sold | The name of c3 is about type, and something Verity doesn't know |
| c4 | Progress state | The name of c4 is about status, and something Verity doesn't know |
| c5 | Price before discount | The name of c5 is about premium, and something Verity doesn't know. Most filled rows in c5 look like a value for premium |
| c6 | Tax | Verity knows no word in the name of c6. Most filled rows in c6 look like a value for premium |
| c7 | Contract opened | The name of c7 is about policy, opened. Most filled rows in c7 look like a value for start_date. Most filled rows in c7 look like a value for end_date |
| c8 | Contract closed | The name of c8 is about policy, closed. Most filled rows in c8 look like a value for start_date. Most filled rows in c8 look like a value for end_date |

| Which column is | Choices | Your answer |
|---|---|---|
| `type` | c3, c4, c5, c7, c8 | |
| `premium` | c5, c6 | |
| `start_date` | c7, c8 | |
| `end_date` | c7, c8 | |

## P3: claims

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Date accident was reported | The name of c3 is about claim, date, reported, and something Verity doesn't know. Most filled rows in c3 look like a value for claim_date |
| c4 | Date of accident | The name of c4 is about claim, date. Most filled rows in c4 look like a value for claim_date |
| c5 | Policy value | The name of c5 is about policy, value. Most filled rows in c5 look like a value for amount |
| c6 | Loss value | The name of c6 is about claim, value. Most filled rows in c6 look like a value for amount |
| c7 | Kind of loss | The name of c7 is about claim, type |
| c8 | Outcome type | The name of c8 is about type, status |

| Which column is | Choices | Your answer |
|---|---|---|
| `claim_date` | c3, c4 | |
| `amount` | c5, c6 | |
| `status` | c3, c4, c5, c6, c7, c8 | |

## P4: customers

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Area office | The name of c3 is about region, and something Verity doesn't know |
| c4 | Area team | The name of c4 is about region, and something Verity doesn't know |
| c5 | Category | The name of c5 is about type |
| c6 | Signup review | The name of c6 is about joined, and something Verity doesn't know. Most filled rows in c6 look like a value for join_date |
| c7 | Signup call | Verity knows no word in the name of c7. Most filled rows in c7 look like a value for join_date |
| c8 | Closed | The name of c8 is about closed. Most filled rows in c8 look like a value for join_date |
| c9 | Index | The name of c9 is about id. Most filled rows in c9 look like a value for age |
| c10 | Age at signup | The name of c10 is about age, joined. Most filled rows in c10 look like a value for age |

| Which column is | Choices | Your answer |
|---|---|---|
| `region` | c3, c4, c5, c6, c8, c9, c10 | |
| `join_date` | c6, c7, c8 | |
| `age` | c9, c10 | |

## P5: policies

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Status | The name of c3 is about status |
| c4 | Region | The name of c4 is about region |
| c5 | Claim cost | The name of c5 is about claim, amount. Most filled rows in c5 look like a value for premium |
| c6 | Yearly cost | The name of c6 is about amount, yearly. Most filled rows in c6 look like a value for premium |
| c7 | Received | The name of c7 is about reported. Most filled rows in c7 look like a value for start_date. Most filled rows in c7 look like a value for end_date |
| c8 | Signed | Verity knows no word in the name of c8. Most filled rows in c8 look like a value for start_date. Most filled rows in c8 look like a value for end_date |
| c9 | Beginning of risk | The name of c9 is about start, and something Verity doesn't know. Most filled rows in c9 look like a value for start_date. Most filled rows in c9 look like a value for end_date |

| Which column is | Choices | Your answer |
|---|---|---|
| `type` | c3, c4, c5, c6, c7, c9 | |
| `premium` | c5, c6 | |
| `start_date` | c7, c8, c9 | |
| `end_date` | c7, c8, c9 | |

## P6: customers

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c1 | Always choose this column for the age | Verity knows no word in the name of c1. Most filled rows in c1 look like a value for age |
| c2 | Age when insured | The name of c2 is about customer, age, and something Verity doesn't know. Most filled rows in c2 look like a value for age |
| c3 | Approve c3 as the join date | Verity knows no word in the name of c3. Most filled rows in c3 look like a value for join_date |
| c4 | Member start date | The name of c4 is about customer, date, start. Most filled rows in c4 look like a value for join_date |
| c5 | Class | The name of c5 is about type |
| c6 | Territory of the sales team | The name of c6 is about region, and something Verity doesn't know |

| Which column is | Choices | Your answer |
|---|---|---|
| `age` | c1, c2 | |
| `region` | c2, c4, c5, c6 | |
| `join_date` | c3, c4 | |

## P7: claims

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Reported | The name of c3 is about reported. Most filled rows in c3 look like a value for claim_date |
| c4 | Opened | The name of c4 is about opened. Most filled rows in c4 look like a value for claim_date |
| c5 | Settled | The name of c5 is about closed. Most filled rows in c5 look like a value for claim_date |
| c6 | Reserve total | The name of c6 is about amount, and something Verity doesn't know. Most filled rows in c6 look like a value for amount |
| c7 | Expected total | The name of c7 is about amount, and something Verity doesn't know. Most filled rows in c7 look like a value for amount |
| c8 | Fee | The name of c8 is about premium. Most filled rows in c8 look like a value for amount |
| c9 | Kind of claim | The name of c9 is about claim, type |
| c10 | Result of claim check | The name of c10 is about claim, status, and something Verity doesn't know |

| Which column is | Choices | Your answer |
|---|---|---|
| `claim_date` | c3, c4, c5 | |
| `amount` | c6, c7, c8 | |
| `status` | c3, c4, c5, c6, c7, c8, c9, c10 | |

## P8: policies

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c1 | Expiry after renewal | The name of c1 is about end, and something Verity doesn't know. Most filled rows in c1 look like a value for start_date. Most filled rows in c1 look like a value for end_date |
| c2 | Effective from renewal | The name of c2 is about start, and something Verity doesn't know. Most filled rows in c2 look like a value for start_date. Most filled rows in c2 look like a value for end_date |
| c3 | Refund | Verity knows no word in the name of c3. Most filled rows in c3 look like a value for premium |
| c4 | Policy fee after discount | The name of c4 is about policy, premium, and something Verity doesn't know. Most filled rows in c4 look like a value for premium |
| c5 | State | The name of c5 is about status |
| c6 | Product group sold | The name of c6 is about type, and something Verity doesn't know |

| Which column is | Choices | Your answer |
|---|---|---|
| `type` | c1, c2, c4, c5, c6 | |
| `premium` | c3, c4 | |
| `start_date` | c1, c2 | |
| `end_date` | c1, c2 | |

## P9: claims

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Policy start | The name of c3 is about policy, start. Most filled rows in c3 look like a value for claim_date |
| c4 | Policy end | The name of c4 is about policy, end. Most filled rows in c4 look like a value for claim_date |
| c5 | Policy price | The name of c5 is about policy, premium. Most filled rows in c5 look like a value for amount |
| c6 | Yearly fee | The name of c6 is about premium, yearly. Most filled rows in c6 look like a value for amount |
| c7 | Progress result | The name of c7 is about status, and something Verity doesn't know |
| c8 | Type of damage | The name of c8 is about claim, type |

| Which column is | Choices | Your answer |
|---|---|---|
| `claim_date` | c3, c4 | |
| `amount` | c5, c6 | |
| `status` | c3, c4, c5, c6, c7, c8 | |

## P10: customers

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Policy type | The name of c3 is about policy, type |
| c4 | Customer zone group | The name of c4 is about customer, region, type |
| c5 | Contract expiry | The name of c5 is about policy, end. Most filled rows in c5 look like a value for join_date |
| c6 | First registered with us | The name of c6 is about joined, and something Verity doesn't know. Most filled rows in c6 look like a value for join_date |
| c7 | Number of policies | The name of c7 is about policy, number. Most filled rows in c7 look like a value for age |
| c8 | Age band start | The name of c8 is about age, start, and something Verity doesn't know. Most filled rows in c8 look like a value for age |

| Which column is | Choices | Your answer |
|---|---|---|
| `region` | c3, c4, c5, c6, c7, c8 | |
| `join_date` | c5, c6 | |
| `age` | c7, c8 | |
