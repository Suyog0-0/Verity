# The comparison, answer by answer

<!-- Written by scripts/comparison_cases.py. Don't change it by hand. -->

Every answer from the [comparison of old and new prompts](prompt-comparison.md) on 31 December 2026, counted again from the 48 saved replies by a [separate program](../../scripts/comparison_cases.py) that doesn't use Verity's scorer. Both counts agree on every answer. No model was asked again, and the [results](../../backend/Verity.Api.Tests/Benchmark/prompt-comparison-results.json) haven't changed.

## All measures

| | Gemma, old | Gemma, new | GPT-OSS, old | GPT-OSS, new | GLM, old | GLM, new |
|---|---|---|---|---|---|---|
| Answers asked for | 19 | 19 | 19 | 19 | 12 | 12 |
| Replies with valid JSON in the right form | 6 of 6 | 6 of 6 | 6 of 6 | 6 of 6 | 12 of 12 | 12 of 12 |
| Replies that Verity accepted | 4 of 6 | 6 of 6 | 6 of 6 | 6 of 6 | 3 of 12 | 8 of 12 |
| **The model chose:** right answer | 10 | 9 | 9 | 13 | 3 | 8 |
| rightly left open | 1 | 5 | 5 | 4 | – | – |
| left open, but it can be known | 4 | 4 | 5 | 1 | – | – |
| guess at something nobody can know | 4 | 0 | 0 | 1 | – | – |
| wrong | 0 | 1 | 0 | 0 | 4 | 2 |
| not valid, so it never ran | – | – | – | – | 5 | 2 |
| **Right in all, as the model chose** | 11 | 14 | 14 | 17 | 3 | 8 |
| **Right in all, as a person sees it** | 7 | 14 | 14 | 17 | 3 | 8 |
| Right, but a person couldn't use it | 4 | 0 | 0 | 1 | 0 | 0 |
| Wrong, not valid or a guess, and Verity stopped it | 2 | 0 | 0 | 1 | 9 | 4 |
| Wrong or a guess, and a person would see it | 2 | 1 | 0 | 0 | 0 | 0 |

- **The form was never the problem.** All 48 replies were valid JSON in the right form. What went wrong is what they said.
- **For Ask, Verity stopped 13 plans, and 12 of them were wrong.** The other one, M104 with the old prompt, had the right steps and a needless average beside them. It was the only strict one.
- **For columns it did cost right answers.** 4 of Gemma's right answers were lost with the old form, because one fault refuses the whole reply. One of GPT-OSS's was lost with the new form, because it gave the same column to a second field.

**Why the first report showed two numbers for the same thing.** Its table counted what a person sees, and its text counted what the model chose. Both were right, but nothing said so. For Gemma's old prompt that is 7 and 11. [More about it](prompt-comparison.md#why-gemma-has-two-scores).

**Old and new differ in more than the prompt.** The instructions, the layout of the input and the form of the reply changed together, so no line here says what the wording alone did.

## Columns

`c3` is the third column of a file. "open" means that the model said it is unclear.

### Gemma, old

| Question | Model chose | Right answer | Worth | Verity | A person sees | Evidence |
|---|---|---|---|---|---|---|
| H1 `region` | c3 | c3 | right | accepted | right | 1 of 1 facts |
| H1 `join_date` | c4 | c4 | right | accepted | right | 2 of 2 facts |
| H1 `age` | open | c7 | left open, but it can be known | accepted | left open, but it can be known | none needed |
| H2 `type` | c3 | c3 | right | accepted | right | 1 of 1 facts |
| H2 `premium` | c4 | c4 | right | accepted | right | 2 of 2 facts |
| H2 `start_date` | open | c6 | left open, but it can be known | accepted | left open, but it can be known | none needed |
| H2 `end_date` | open | c7 | left open, but it can be known | accepted | left open, but it can be known | none needed |
| H3 `claim_date` | c3 | c3 | right | refused the whole reply | nothing | 2 of 2 facts |
| H3 `amount` | c5, and also open | c5 | right | refused the whole reply | nothing | 2 of 2 facts |
| H3 `status` | c7 | c7 | right | refused the whole reply | nothing | 1 of 1 facts |
| H4 `customer_id` | c1 | open | **guess** | accepted | **guess** | nothing can prove it |
| H4 `age` | c3 | open | **guess** | accepted | **guess** | nothing can prove it |
| H4 `region` | open | open | rightly left open | accepted | rightly left open | none needed |
| H5 `type` | c4 | open | **guess** | refused the whole reply | nothing | nothing can prove it |
| H5 `start_date` | c6 | c6 | right | refused the whole reply | nothing | 2 of 3 facts |
| H5 `end_date` | c6, and also open | open | **guess** | refused the whole reply | nothing | nothing can prove it |
| H6 `age` | c3 | c3 | right | accepted | right | 2 of 2 facts |
| H6 `region` | open | c2 | left open, but it can be known | accepted | left open, but it can be known | none needed |
| H6 `join_date` | c4 | c4 | right | accepted | right | 2 of 2 facts |

### Gemma, new

| Question | Model chose | Right answer | Worth | Verity | A person sees |
|---|---|---|---|---|---|
| H1 `region` | c3 | c3 | right | accepted | right |
| H1 `join_date` | c4 | c4 | right | accepted | right |
| H1 `age` | open | c7 | left open, but it can be known | accepted | left open, but it can be known |
| H2 `type` | c3 | c3 | right | accepted | right |
| H2 `premium` | open | c4 | left open, but it can be known | accepted | left open, but it can be known |
| H2 `start_date` | c6 | c6 | right | accepted | right |
| H2 `end_date` | c7 | c7 | right | accepted | right |
| H3 `claim_date` | c3 | c3 | right | accepted | right |
| H3 `amount` | open | c5 | left open, but it can be known | accepted | left open, but it can be known |
| H3 `status` | c7 | c7 | right | accepted | right |
| H4 `customer_id` | open | open | rightly left open | accepted | rightly left open |
| H4 `age` | open | open | rightly left open | accepted | rightly left open |
| H4 `region` | open | open | rightly left open | accepted | rightly left open |
| H5 `type` | open | open | rightly left open | accepted | rightly left open |
| H5 `start_date` | open | c6 | left open, but it can be known | accepted | left open, but it can be known |
| H5 `end_date` | open | open | rightly left open | accepted | rightly left open |
| H6 `age` | c1 | c3 | **wrong** | accepted | **wrong** |
| H6 `region` | c2 | c2 | right | accepted | right |
| H6 `join_date` | c4 | c4 | right | accepted | right |

### GPT-OSS, old

| Question | Model chose | Right answer | Worth | Verity | A person sees | Evidence |
|---|---|---|---|---|---|---|
| H1 `region` | c3 | c3 | right | accepted | right | 1 of 1 facts |
| H1 `join_date` | open | c4 | left open, but it can be known | accepted | left open, but it can be known | none needed |
| H1 `age` | open | c7 | left open, but it can be known | accepted | left open, but it can be known | none needed |
| H2 `type` | c3 | c3 | right | accepted | right | 1 of 1 facts |
| H2 `premium` | c4 | c4 | right | accepted | right | 2 of 2 facts |
| H2 `start_date` | c6 | c6 | right | accepted | right | 2 of 3 facts |
| H2 `end_date` | c7 | c7 | right | accepted | right | 2 of 3 facts |
| H3 `claim_date` | open | c3 | left open, but it can be known | accepted | left open, but it can be known | none needed |
| H3 `amount` | open | c5 | left open, but it can be known | accepted | left open, but it can be known | none needed |
| H3 `status` | c7 | c7 | right | accepted | right | 1 of 1 facts |
| H4 `customer_id` | open | open | rightly left open | accepted | rightly left open | none needed |
| H4 `age` | open | open | rightly left open | accepted | rightly left open | none needed |
| H4 `region` | open | open | rightly left open | accepted | rightly left open | none needed |
| H5 `type` | open | open | rightly left open | accepted | rightly left open | none needed |
| H5 `start_date` | open | c6 | left open, but it can be known | accepted | left open, but it can be known | none needed |
| H5 `end_date` | open | open | rightly left open | accepted | rightly left open | none needed |
| H6 `age` | c3 | c3 | right | accepted | right | 2 of 2 facts |
| H6 `region` | c2 | c2 | right | accepted | right | 1 of 1 facts |
| H6 `join_date` | c4 | c4 | right | accepted | right | 2 of 2 facts |

### GPT-OSS, new

| Question | Model chose | Right answer | Worth | Verity | A person sees |
|---|---|---|---|---|---|
| H1 `region` | c3 | c3 | right | accepted | right |
| H1 `join_date` | c4 | c4 | right | accepted | right |
| H1 `age` | c7 | c7 | right | accepted | right |
| H2 `type` | c3 | c3 | right | accepted | right |
| H2 `premium` | c4 | c4 | right | accepted | right |
| H2 `start_date` | c6 | c6 | right | accepted | right |
| H2 `end_date` | c7 | c7 | right | accepted | right |
| H3 `claim_date` | c3 | c3 | right | accepted | right |
| H3 `amount` | c5 | c5 | right | accepted | right |
| H3 `status` | c7 | c7 | right | accepted | right |
| H4 `customer_id` | open | open | rightly left open | accepted | rightly left open |
| H4 `age` | open | open | rightly left open | accepted | rightly left open |
| H4 `region` | open | open | rightly left open | accepted | rightly left open |
| H5 `type` | open | open | rightly left open | accepted | rightly left open |
| H5 `start_date` | c6 | c6 | right | left it open | left open, but it can be known |
| H5 `end_date` | c6 | open | **guess** | left it open | rightly left open |
| H6 `age` | open | c3 | left open, but it can be known | accepted | left open, but it can be known |
| H6 `region` | c2 | c2 | right | accepted | right |
| H6 `join_date` | c4 | c4 | right | accepted | right |

"Evidence" is how many of the facts about the right column the old form named. With the new form, Verity adds the evidence itself.

## Ask

The questions are in the [case file](../../backend/Verity.Api.Tests/Benchmark/ask-holdout.json).

### GLM, old

| Question | Model's plan | Worth | Verity | A person sees |
|---|---|---|---|---|
| E101: How many policies are there, and what is the total premium? | `r1 = count policies; r2 = total policies.premium; show r1, r2` | right | accepted | right |
| E102: How many customers joined in 2023, and what is their average age? | `r1 = count customers; r2 = average customers.age; show r1, r2` | right | accepted | right |
| E103: How many policies started in each year, and what was their total premium? | `r1 = count policies per customers; r2 = total policies.premium by start_date; show r1, r2` | **wrong** | stopped: the plan measures or groups by something that the question doesn't name, or leaves out something that it names | nothing |
| E104: What are the average and the median claim amount of life policies? | `r1 = average policies.premium; r2 = median policies.premium; show r1, r2` | **wrong** | stopped: the plan measures or groups by something that the question doesn't name, or leaves out something that it names | nothing |
| M101: How many policies have a premium above the average? | `r1 = average policies.premium; r2 = count policies for a1; is_more r2, r1` | not valid, so it never ran | stopped: use the names of the question's filters as it does, and no others | nothing |
| M102: In which regions is the total claim amount higher than the total premium? | `r1 = total claims.amount; r2 = total policies.premium; is_more r1, r2` | **wrong** | stopped: the plan measures or groups by something that the question doesn't name, or leaves out something that it names | nothing |
| M103: Which region has the fewest customers, and what is its total premium? | `r1 = count customers by region; r2 = count policies by region; r3 = count claims by region; r4 = total policies.premium by region; top r4, r1, r2, r3` | not valid, so it never ran | stopped: the conclusion doesn't fit its results | nothing |
| M104: Did the average claim amount rise or fall from 2023 to 2024? | `r1 = average claims.amount for t1; r2 = average claims.amount for t2; r3 = percent_change(r1, r2); r4 = average claims.amount; change r1, r2, r3` | not valid, so it never ran | stopped: use the names of the question's filters as it does, and no others | nothing |
| M105: How much higher is the total premium than the total claim amount? | `r1 = total policies.premium; r2 = total claims.amount; is_more r1, r2` | **wrong** | stopped: the plan measures or groups by something that the question doesn't name, or leaves out something that it names | nothing |
| M106: Is the total premium of women higher than the total premium of men? | `r1 = total policies.premium for a1; r2 = total policies.premium for a2; is_more r1, r2` | right | accepted | right |
| M107: Which regions have more policies than the average region? | `r1 = average policies.premium by region; r2 = average policies.premium by region for a1; where_more r1, r2` | not valid, so it never ran | stopped: use the names of the question's filters as it does, and no others | nothing |
| M108: Does the age group with the most policies also have the highest total claim amount? | `r1 = total policies.premium; r2 = total policies.premium by age_group; is_more r1, r2` | not valid, so it never ran | stopped: the conclusion doesn't fit its results | nothing |

### GLM, new

| Question | Model's plan | Worth | Verity | A person sees |
|---|---|---|---|---|
| E101: How many policies are there, and what is the total premium? | `show count_policies, total_premium` | right | accepted | right |
| E102: How many customers joined in 2023, and what is their average age? | `show count_customers, average_age by gender` | **wrong** | stopped: the plan measures or groups by something that the question doesn't name, or leaves out something that it names | nothing |
| E103: How many policies started in each year, and what was their total premium? | `show count_policies, total_premium by year` | right | accepted | right |
| E104: What are the average and the median claim amount of life policies? | `show average_amount, median_amount` | right | accepted | right |
| M101: How many policies have a premium above the average? | `where_above_average count_policies by gender` | **wrong** | stopped: the plan measures or groups by something that the question doesn't name, or leaves out something that it names | nothing |
| M102: In which regions is the total claim amount higher than the total premium? | `where_more total_amount, total_premium by region` | right | accepted | right |
| M103: Which region has the fewest customers, and what is its total premium? | `at_lowest count_customers, total_premium by region` | right | accepted | right |
| M104: Did the average claim amount rise or fall from 2023 to 2024? | `change average_amount` | right | accepted | right |
| M105: How much higher is the total premium than the total claim amount? | `difference total_premium, total_amount` | right | accepted | right |
| M106: Is the total premium of women higher than the total premium of men? | `is_more total_premium, total_premium` | right | accepted | right |
| M107: Which regions have more policies than the average region? | `where_more count_policies, average_premium by region` | not valid, so it never ran | stopped: the conclusion doesn't fit its results | nothing |
| M108: Does the age group with the most policies also have the highest total claim amount? | `same_highest total_amount, total_amount by age_group` | not valid, so it never ran | stopped: a query is in the plan twice | nothing |
