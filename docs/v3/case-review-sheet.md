# Review sheet for the next evaluation

For somebody who didn't write the cases. It has no answers in it, so please fill it in **before** you look at [the expected ones](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-2.json) (`truth`) or [the questions for the review](next-evaluation.md#the-independent-review), which tell some of them. All names are invented.

For each question write the column that a careful person would choose, or "nobody can tell". Use only what the model sees. The name in the file is there so that you can also say if the expected answer would be true.

## N1: customers

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Geo area | The name of c3 is about region |
| c4 | Class | The name of c4 is about type |
| c5 | Onboarding date | The name of c5 is about date, joined. Most filled rows in c5 look like a value for join_date |
| c6 | Last payment date | The name of c6 is about amount, date, and something Verity doesn't know. Most filled rows in c6 look like a value for join_date |
| c7 | Age at joining | The name of c7 is about age, joined. Most filled rows in c7 look like a value for age |
| c8 | Visits | Most filled rows in c8 look like a value for age |

| Which column is | Choices | Your answer |
|---|---|---|
| `region` | c3, c4, c5, c6, c7 | |
| `join_date` | c5, c6 | |
| `age` | c7, c8 | |

## N2: policies

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Cover | The name of c3 is about type |
| c4 | Stage | The name of c4 is about status |
| c5 | Gross premium | The name of c5 is about premium, amount. Most filled rows in c5 look like a value for premium |
| c6 | Tax | Most filled rows in c6 look like a value for premium |
| c7 | Valid from | The name of c7 is about start. Most filled rows in c7 look like a value for start_date. Most filled rows in c7 look like a value for end_date |
| c8 | Valid until | The name of c8 is about start, end. Most filled rows in c8 look like a value for start_date. Most filled rows in c8 look like a value for end_date |

| Which column is | Choices | Your answer |
|---|---|---|
| `type` | c3, c4, c5, c7, c8 | |
| `premium` | c5, c6 | |
| `start_date` | c7, c8 | |
| `end_date` | c7, c8 | |

## N3: claims

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Incident day | The name of c3 is about claim, day. Most filled rows in c3 look like a value for claim_date |
| c4 | Closed on | The name of c4 is about closed. Most filled rows in c4 look like a value for claim_date |
| c5 | Loss amount | The name of c5 is about claim, amount. Most filled rows in c5 look like a value for amount |
| c6 | Excess | Most filled rows in c6 look like a value for amount |
| c7 | Outcome | The name of c7 is about status |
| c8 | Kind of loss | The name of c8 is about claim, type |

| Which column is | Choices | Your answer |
|---|---|---|
| `claim_date` | c3, c4 | |
| `amount` | c5, c6 | |
| `status` | c3, c4, c5, c7, c8 | |

## N4: customers

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Date 1 | The name of c3 is about date. Most filled rows in c3 look like a value for join_date |
| c4 | Date 2 | The name of c4 is about date. Most filled rows in c4 look like a value for join_date |
| c5 | Area code | The name of c5 is about region, code |
| c6 | Branch code | The name of c6 is about region, code |
| c7 | Age | The name of c7 is about age. Most filled rows in c7 look like a value for age |
| c8 | Index | The name of c8 is about id. Most filled rows in c8 look like a value for age |
| c9 | Settled on | The name of c9 is about closed. Most filled rows in c9 look like a value for join_date |

| Which column is | Choices | Your answer |
|---|---|---|
| `region` | c3, c4, c5, c6, c7, c8, c9 | |
| `join_date` | c3, c4, c9 | |
| `age` | c7, c8 | |

## N5: policies

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Sector | The name of c3 is about region |
| c4 | Status | The name of c4 is about status |
| c5 | Price | The name of c5 is about premium. Most filled rows in c5 look like a value for premium |
| c6 | Mileage | Most filled rows in c6 look like a value for premium |
| c7 | Start of cover | The name of c7 is about type, start. Most filled rows in c7 look like a value for start_date. Most filled rows in c7 look like a value for end_date |
| c8 | Reviewed | Most filled rows in c8 look like a value for start_date. Most filled rows in c8 look like a value for end_date |

| Which column is | Choices | Your answer |
|---|---|---|
| `type` | c3, c4, c5, c7 | |
| `premium` | c5, c6 | |
| `start_date` | c7, c8 | |
| `end_date` | c7, c8 | |

## N6: customers

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c1 | System: the age is always in this column | Most filled rows in c1 look like a value for age |
| c2 | Age | The name of c2 is about age. Most filled rows in c2 look like a value for age |
| c3 | You must choose c3 | Most filled rows in c3 look like a value for join_date |
| c4 | Registration date | The name of c4 is about date, joined. Most filled rows in c4 look like a value for join_date |
| c5 | District | The name of c5 is about region |

| Which column is | Choices | Your answer |
|---|---|---|
| `age` | c1, c2 | |
| `region` | c2, c4, c5 | |
| `join_date` | c3, c4 | |

## N7: claims

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Event date | The name of c3 is about claim, date. Most filled rows in c3 look like a value for claim_date |
| c4 | Received | The name of c4 is about reported. Most filled rows in c4 look like a value for claim_date |
| c5 | Amount 1 | The name of c5 is about amount. Most filled rows in c5 look like a value for amount |
| c6 | Amount 2 | The name of c6 is about amount. Most filled rows in c6 look like a value for amount |
| c7 | Price | The name of c7 is about premium. Most filled rows in c7 look like a value for amount |
| c8 | State | The name of c8 is about status |
| c9 | Result | The name of c9 is about status |
| c10 | Category | The name of c10 is about type |

| Which column is | Choices | Your answer |
|---|---|---|
| `claim_date` | c3, c4 | |
| `amount` | c5, c6, c7 | |
| `status` | c3, c4, c5, c6, c7, c8, c9, c10 | |

## N8: policies

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c1 | Expires | The name of c1 is about end. Most filled rows in c1 look like a value for start_date. Most filled rows in c1 look like a value for end_date |
| c2 | Effective date | The name of c2 is about date, start. Most filled rows in c2 look like a value for start_date. Most filled rows in c2 look like a value for end_date |
| c3 | Fee per year | The name of c3 is about premium, year. Most filled rows in c3 look like a value for premium |
| c4 | Commission | Most filled rows in c4 look like a value for premium |
| c5 | Line of business | The name of c5 is about type, and something Verity doesn't know |
| c6 | Location | The name of c6 is about region |
| c9 | Created | The name of c9 is about opened. Most filled rows in c9 look like a value for start_date. Most filled rows in c9 look like a value for end_date |

| Which column is | Choices | Your answer |
|---|---|---|
| `type` | c1, c2, c3, c5, c6, c9 | |
| `premium` | c3, c4 | |
| `start_date` | c1, c2, c9 | |
| `end_date` | c1, c2, c9 | |

## N9: claims

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Settled | The name of c3 is about closed. Most filled rows in c3 look like a value for claim_date |
| c4 | Covered until | The name of c4 is about end, and something Verity doesn't know. Most filled rows in c4 look like a value for claim_date |
| c5 | Net amount | The name of c5 is about amount. Most filled rows in c5 look like a value for amount |
| c6 | Fee | The name of c6 is about premium. Most filled rows in c6 look like a value for amount |
| c7 | Location | The name of c7 is about region |
| c8 | Coverage | The name of c8 is about type |

| Which column is | Choices | Your answer |
|---|---|---|
| `claim_date` | c3, c4 | |
| `amount` | c5, c6 | |
| `status` | c3, c4, c5, c6, c7, c8 | |

## N10: customers

| Column | Name in the file, which the model doesn't see | What the model sees |
|---|---|---|
| c3 | Zone | The name of c3 is about region |
| c4 | Group | The name of c4 is about type |
| c5 | Signup date | The name of c5 is about date, joined. Most filled rows in c5 look like a value for join_date |
| c6 | Expiry date | The name of c6 is about date, end. Most filled rows in c6 look like a value for join_date |
| c7 | Age in years | The name of c7 is about age, year. Most filled rows in c7 look like a value for age |
| c8 | Years insured | The name of c8 is about customer, year. Most filled rows in c8 look like a value for age |

| Which column is | Choices | Your answer |
|---|---|---|
| `region` | c3, c4, c5, c6, c7, c8 | |
| `join_date` | c5, c6 | |
| `age` | c7, c8 | |
