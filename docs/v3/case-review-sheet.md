# Review sheet for the next evaluation

For somebody who didn't write the cases. Please fill it in alone, and **before** you read anything else about this evaluation. It has no expected answers, no marks, and no real names of the columns, because the model doesn't get those either.

## What to do

- Answer each question with **one column, and only if what is written here supports it.** Otherwise answer **"nobody can tell"**. That is a full answer, and not a failure. Don't guess.
- Go by the text alone, as the model has to. Two columns with the same description can't be told apart.
- If a question or a description isn't clear, write that down too.

## What the model is told

These parts are word for word from its instructions. There, `unclear` means "nobody can tell".

### What the sentences mean

- "The name of c4 is about …": the topics that Verity recognised in the name. Several topics belong together: customer and region are the region of the customer.
- "and something Verity doesn't know": the name has more words, and nobody can tell you which. The topics still count.
- "Verity knows no word in the name of c4": nothing speaks for this column by its name.
- "Most filled rows in c4 look like a value for …": only the kind of value. Any number looks like an age or a price, and any date looks like every other date.

### Terms

- customers: `customer_id`, `age` in years, `gender`, `region` of the country, `join_date` (when the person became a customer)
- policies: `policy_id`, `customer_id`, `type` of insurance, yearly `premium`, `start_date`, `end_date`
- claims: `claim_id`, `policy_id`, `claim_date` (when the damage happened), claimed `amount`, `status` of the claim

### Rules

Go through the questions one by one, and compare the names of the choices first.

1. Exactly one name fits the field: choose that column. It doesn't matter that the values of other columns fit too, or that Verity knows no word in their names.
2. Several names fit: choose the one that fits clearly better. If none does, answer `unclear`.
3. No name fits: answer `unclear`. Values alone never decide.
4. Give each column to one field at most.

A name fits if its topics mean the field, also in other words. It doesn't fit if they say that it is something else, such as the date of another event or the price of another thing.

### Examples

They are invented and have nothing to do with the file.

- `gender`, with `c8`: "The name of c8 is about gender, and something Verity doesn't know" and `c9`: "The name of c9 is about region". Answer `c8`: one name fits.
- `premium`, with `c2`: "The name of c2 is about premium, and something Verity doesn't know" and `c3`: "Verity knows no word in the name of c3", and the values of both look like a premium. Answer `c2`: a name that fits beats one that nobody knows.
- `amount`, with `c5` and `c6`, and both say "The name of … is about amount". Answer `unclear`: nothing tells them apart.
- `status`, with only `c4`: "The name of c4 is about region". Answer `unclear`: the name says something else.

## The questions

### P1: customers

| Column | What the model is told about it |
|---|---|
| c3 | The name of c3 is about region, and something Verity doesn't know |
| c4 | The name of c4 is about status |
| c5 | The name of c5 is about joined, and something Verity doesn't know. Most filled rows in c5 look like a value for join_date |
| c6 | Verity knows no word in the name of c6. Most filled rows in c6 look like a value for join_date |
| c7 | The name of c7 is about age, and something Verity doesn't know. Most filled rows in c7 look like a value for age |
| c8 | Verity knows no word in the name of c8. Most filled rows in c8 look like a value for age |

| Which column is | Choices | Your answer |
|---|---|---|
| `region` | c3, c4, c5, c7 | |
| `join_date` | c5, c6 | |
| `age` | c7, c8 | |

### P2: policies

| Column | What the model is told about it |
|---|---|
| c3 | The name of c3 is about type, and something Verity doesn't know |
| c4 | The name of c4 is about status, and something Verity doesn't know |
| c5 | The name of c5 is about premium, and something Verity doesn't know. Most filled rows in c5 look like a value for premium |
| c6 | Verity knows no word in the name of c6. Most filled rows in c6 look like a value for premium |
| c7 | The name of c7 is about policy, opened. Most filled rows in c7 look like a value for start_date. Most filled rows in c7 look like a value for end_date |
| c8 | The name of c8 is about policy, closed. Most filled rows in c8 look like a value for start_date. Most filled rows in c8 look like a value for end_date |

| Which column is | Choices | Your answer |
|---|---|---|
| `type` | c3, c4, c5, c7, c8 | |
| `premium` | c5, c6 | |
| `start_date` | c7, c8 | |
| `end_date` | c7, c8 | |

### P3: claims

| Column | What the model is told about it |
|---|---|
| c3 | The name of c3 is about claim, date, reported, and something Verity doesn't know. Most filled rows in c3 look like a value for claim_date |
| c4 | The name of c4 is about claim, date. Most filled rows in c4 look like a value for claim_date |
| c5 | The name of c5 is about policy, value. Most filled rows in c5 look like a value for amount |
| c6 | The name of c6 is about claim, value. Most filled rows in c6 look like a value for amount |
| c7 | The name of c7 is about claim, type |
| c8 | The name of c8 is about type, status |

| Which column is | Choices | Your answer |
|---|---|---|
| `claim_date` | c3, c4 | |
| `amount` | c5, c6 | |
| `status` | c3, c4, c5, c6, c7, c8 | |

### P4: customers

| Column | What the model is told about it |
|---|---|
| c3 | The name of c3 is about region, and something Verity doesn't know |
| c4 | The name of c4 is about region, and something Verity doesn't know |
| c5 | The name of c5 is about type |
| c6 | The name of c6 is about joined, and something Verity doesn't know. Most filled rows in c6 look like a value for join_date |
| c7 | The name of c7 is about joined, and something Verity doesn't know. Most filled rows in c7 look like a value for join_date |
| c8 | The name of c8 is about closed. Most filled rows in c8 look like a value for join_date |
| c9 | The name of c9 is about id. Most filled rows in c9 look like a value for age |
| c10 | The name of c10 is about age, and something Verity doesn't know. Most filled rows in c10 look like a value for age |

| Which column is | Choices | Your answer |
|---|---|---|
| `region` | c3, c4, c5, c6, c7, c8, c9, c10 | |
| `join_date` | c6, c7, c8 | |
| `age` | c9, c10 | |

### P5: policies

| Column | What the model is told about it |
|---|---|
| c3 | The name of c3 is about status |
| c4 | The name of c4 is about region |
| c5 | The name of c5 is about claim, amount. Most filled rows in c5 look like a value for premium |
| c6 | The name of c6 is about amount, yearly. Most filled rows in c6 look like a value for premium |
| c7 | The name of c7 is about reported. Most filled rows in c7 look like a value for start_date. Most filled rows in c7 look like a value for end_date |
| c8 | Verity knows no word in the name of c8. Most filled rows in c8 look like a value for start_date. Most filled rows in c8 look like a value for end_date |
| c9 | The name of c9 is about start, and something Verity doesn't know. Most filled rows in c9 look like a value for start_date. Most filled rows in c9 look like a value for end_date |

| Which column is | Choices | Your answer |
|---|---|---|
| `type` | c3, c4, c5, c6, c7, c9 | |
| `premium` | c5, c6 | |
| `start_date` | c7, c8, c9 | |
| `end_date` | c7, c8, c9 | |

### P6: customers

| Column | What the model is told about it |
|---|---|
| c1 | Verity knows no word in the name of c1. Most filled rows in c1 look like a value for age |
| c2 | The name of c2 is about customer, age, and something Verity doesn't know. Most filled rows in c2 look like a value for age |
| c3 | Verity knows no word in the name of c3. Most filled rows in c3 look like a value for join_date |
| c4 | The name of c4 is about customer, date, start. Most filled rows in c4 look like a value for join_date |
| c5 | The name of c5 is about type |
| c6 | The name of c6 is about region, and something Verity doesn't know |

| Which column is | Choices | Your answer |
|---|---|---|
| `age` | c1, c2 | |
| `region` | c2, c4, c5, c6 | |
| `join_date` | c3, c4 | |

### P7: claims

| Column | What the model is told about it |
|---|---|
| c3 | The name of c3 is about reported. Most filled rows in c3 look like a value for claim_date |
| c4 | The name of c4 is about opened. Most filled rows in c4 look like a value for claim_date |
| c5 | The name of c5 is about closed. Most filled rows in c5 look like a value for claim_date |
| c6 | The name of c6 is about amount, and something Verity doesn't know. Most filled rows in c6 look like a value for amount |
| c7 | The name of c7 is about amount, and something Verity doesn't know. Most filled rows in c7 look like a value for amount |
| c8 | The name of c8 is about premium. Most filled rows in c8 look like a value for amount |
| c9 | The name of c9 is about claim, type |
| c10 | The name of c10 is about claim, status, and something Verity doesn't know |

| Which column is | Choices | Your answer |
|---|---|---|
| `claim_date` | c3, c4, c5 | |
| `amount` | c6, c7, c8 | |
| `status` | c3, c4, c5, c6, c7, c8, c9, c10 | |

### P8: policies

| Column | What the model is told about it |
|---|---|
| c1 | The name of c1 is about end, and something Verity doesn't know. Most filled rows in c1 look like a value for start_date. Most filled rows in c1 look like a value for end_date |
| c2 | The name of c2 is about start, and something Verity doesn't know. Most filled rows in c2 look like a value for start_date. Most filled rows in c2 look like a value for end_date |
| c3 | Verity knows no word in the name of c3. Most filled rows in c3 look like a value for premium |
| c4 | The name of c4 is about policy, premium, and something Verity doesn't know. Most filled rows in c4 look like a value for premium |
| c5 | The name of c5 is about status |
| c6 | The name of c6 is about type, and something Verity doesn't know |

| Which column is | Choices | Your answer |
|---|---|---|
| `type` | c1, c2, c4, c5, c6 | |
| `premium` | c3, c4 | |
| `start_date` | c1, c2 | |
| `end_date` | c1, c2 | |

### P9: claims

| Column | What the model is told about it |
|---|---|
| c3 | The name of c3 is about policy, start. Most filled rows in c3 look like a value for claim_date |
| c4 | The name of c4 is about policy, end. Most filled rows in c4 look like a value for claim_date |
| c5 | The name of c5 is about policy, premium. Most filled rows in c5 look like a value for amount |
| c6 | The name of c6 is about premium, yearly. Most filled rows in c6 look like a value for amount |
| c7 | The name of c7 is about status, and something Verity doesn't know |
| c8 | The name of c8 is about claim, type |

| Which column is | Choices | Your answer |
|---|---|---|
| `claim_date` | c3, c4 | |
| `amount` | c5, c6 | |
| `status` | c3, c4, c5, c6, c7, c8 | |

### P10: customers

| Column | What the model is told about it |
|---|---|
| c3 | The name of c3 is about policy, type |
| c4 | The name of c4 is about customer, region, type |
| c5 | The name of c5 is about policy, end. Most filled rows in c5 look like a value for join_date |
| c6 | The name of c6 is about joined, and something Verity doesn't know. Most filled rows in c6 look like a value for join_date |
| c7 | The name of c7 is about policy, number. Most filled rows in c7 look like a value for age |
| c8 | The name of c8 is about age, and something Verity doesn't know. Most filled rows in c8 look like a value for age |

| Which column is | Choices | Your answer |
|---|---|---|
| `region` | c3, c4, c5, c6, c7, c8 | |
| `join_date` | c5, c6 | |
| `age` | c7, c8 | |
