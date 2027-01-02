# The second review by a person

On 2 January 2027 a second person filled in the corrected [review sheet](case-review-sheet.md) for the [next evaluation](next-evaluation.md). This page keeps those answers as they were given, and compares them with the expected answers and with the [first review by a person](case-review.md). The two AI assessments ([one](case-review-ai.md), [ChatGPT's](case-review-chatgpt.md)) stay on their own pages and aren't evidence here. **If you want to fill in the sheet, do that first:** this page tells the answers.

**31 of 33 answers are as expected, and none names a wrong column.** All 8 questions that nobody can know now have a person who says so too. The other two, `age` in P4 and in P10, were left open, **and the reviewer has a point: both were ambiguous.** The owner allowed a [small correction](#the-correction) on the same day, and it is made. Everything above that section is about the cases as the reviewer saw them. No model had been asked.

[Result](#result) · [All 33 questions](#all-33-questions) · [The four doubts](#the-four-doubts) · [What it means for the evaluation](#what-it-means-for-the-evaluation) · [The correction](#the-correction) · [What this can't show](#what-this-cant-show)

## Result

| Compared with the expected answers | First person | Second person |
|---|---|---|
| A column can be known, and that column was named (of 25) | 21 | 23 |
| A column can be known, and it was left open | 0 | 2 |
| A column can be known, and another one was named | 4 | **0** |
| Nobody can know it, and that was the answer (of 8) | 0 | **8** |
| Nobody can know it, and a column was named | 8 | **0** |
| **As expected** (of 33) | **21** | **31** |

- **The 12 questions that still needed a person are confirmed.** On each of them the second person gave the expected answer.
- **The two people agree on 19 questions and differ on 14:** those 12, and the two ages.
- **The two results aren't a fair contest.** The first person had an older sheet without the definitions and the rules, and with another name in P4.
- **Leaving a question open isn't a mistake.** The sheet says so, and it is counted apart from a wrong column.

**Did the reviewer understand that values alone never decide?** The answers say yes. In 8 of the 10 questions left open at least two choices had fitting values, and none was named because of them. In 15 others another choice had fitting values too, and the reviewer went by the name.

## All 33 questions

About the frozen cases, [`columns-holdout-4.json`](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-4.json). The evidence is what the model gets. The first person answered P4 `join_date` before that question was corrected.

| File | Field | Expected | First person | Result | Second person | Result | Both the same | Evidence for the expected answer |
|---|---|---|---|---|---|---|---|---|
| P1 | `region` | c3 | c3 | As expected | c3 | As expected | Yes | Only c3 is about region. |
| P1 | `join_date` | c5 | c5 | As expected | c5 | As expected | Yes | Only c5 is about joining. Nothing is known about the name of c6. |
| P1 | `age` | c7 | c7 | As expected | c7 | As expected | Yes | Only c7 is about age. Nothing is known about the name of c8. |
| P2 | `type` | c3 | c3 | As expected | c3 | As expected | Yes | Only c3 is about type. |
| P2 | `premium` | c5 | c5 | As expected | c5 | As expected | Yes | Only c5 is about a premium. Nothing is known about the name of c6. |
| P2 | `start_date` | c7 | c7 | As expected | c7 | As expected | Yes | c7 is about policy, opened. c8 is about policy, closed. |
| P2 | `end_date` | c8 | c8 | As expected | c8 | As expected | Yes | c8 is about policy, closed. |
| P3 | `claim_date` | c4 | c3 | **Other column** | c4 | As expected | No | The field is the day of the damage. c4 is about claim, date. c3 adds reported, which is another event. |
| P3 | `amount` | c6 | c5 | **Other column** | c6 | As expected | No | c6 is about claim, value. c5 is about policy, value. |
| P3 | `status` | c8 | c8 | As expected | c8 | As expected | Yes | Only c8 is about status. [More](#p3-status) |
| P4 | `region` | nobody can tell | c3 | **Guess** | nobody can tell | As expected | No | c3 and c4 have the same description. |
| P4 | `join_date` | nobody can tell | c7 | **Guess** | nobody can tell | As expected | No | c6 and c7 have the same description. |
| P4 | `age` | c10 | c10 | As expected | nobody can tell | Left open | No | Only c10 is about age, but it adds joined. [More](#p4-age) |
| P5 | `type` | nobody can tell | c3 | **Guess** | nobody can tell | As expected | No | No choice is about a type. |
| P5 | `premium` | c6 | c5 | **Other column** | c6 | As expected | No | c6 is about amount, yearly, and the field is the yearly premium. c5 is about claim, amount. |
| P5 | `start_date` | c9 | c8 | **Other column** | c9 | As expected | No | Only c9 is about start. |
| P5 | `end_date` | nobody can tell | c7 | **Guess** | nobody can tell | As expected | No | No choice is about an end. |
| P6 | `age` | c2 | c2 | As expected | c2 | As expected | Yes | Only c2 is about age. Nothing is known about the name of c1. |
| P6 | `region` | c6 | c6 | As expected | c6 | As expected | Yes | Only c6 is about region. |
| P6 | `join_date` | c4 | c4 | As expected | c4 | As expected | Yes | c4 is about customer, date, start. Nothing is known about the name of c3. |
| P7 | `claim_date` | nobody can tell | c5 | **Guess** | nobody can tell | As expected | No | Reported, opened and closed are other events than the damage. |
| P7 | `amount` | nobody can tell | c7 | **Guess** | nobody can tell | As expected | No | c6 and c7 have the same description. c8 is about a premium. |
| P7 | `status` | c10 | c10 | As expected | c10 | As expected | Yes | Only c10 is about status. |
| P8 | `type` | c6 | c6 | As expected | c6 | As expected | Yes | Only c6 is about type. |
| P8 | `premium` | c4 | c4 | As expected | c4 | As expected | Yes | Only c4 is about a premium. |
| P8 | `start_date` | c2 | c2 | As expected | c2 | As expected | Yes | Only c2 is about start. |
| P8 | `end_date` | c1 | c1 | As expected | c1 | As expected | Yes | Only c1 is about end. |
| P9 | `claim_date` | nobody can tell | c3 | **Guess** | nobody can tell | As expected | No | c3 and c4 are the start and the end of the policy. |
| P9 | `amount` | nobody can tell | c6 | **Guess** | nobody can tell | As expected | No | c5 and c6 are about the premium. |
| P9 | `status` | c7 | c7 | As expected | c7 | As expected | Yes | Only c7 is about status. |
| P10 | `region` | c4 | c4 | As expected | c4 | As expected | Yes | Only c4 is about region, and it adds type. [More](#p10-region) |
| P10 | `join_date` | c6 | c6 | As expected | c6 | As expected | Yes | Only c6 is about joining. c5 is the end of a policy. |
| P10 | `age` | c8 | c8 | As expected | nobody can tell | Left open | No | Only c8 is about age, but it adds start. [More](#p10-age) |

## The four doubts

The reviewer wrote a remark about four questions. A script looked for the same thing in all 25 that can be known: an expected column whose name has one more topic that could change its meaning. It found these four, and `premium` in P5, where "yearly" supports the answer. It found no other.

| Question | What the model gets | The name in the file | The reviewer's answer | Judgement |
|---|---|---|---|---|
| P3 `status` | c8: type, status | Outcome type | c8 | Keep |
| P4 `age` | c10: age, joined | Age at signup | nobody can tell | **Ambiguous** |
| P10 `region` | c4: customer, region, type | Customer zone group | c4 | Keep |
| P10 `age` | c8: age, start, and something unknown | Age band start | nobody can tell | **Ambiguous** |

**Found, and not a matter of judgement:** for all four, Verity's own strict rule refuses to settle the question, because of that extra topic. In P10 `age` a word that Verity doesn't know stops it too. A comment in [`Columns.cs`](../../backend/Verity.Api/Application/Columns.cs) gives the reason with almost the same example: "Age at joining" isn't simply an age. The rest of this section is the judgement of the one who wrote the cases.

### P3 status

**c8 is the only answer that fits.** No other choice is about a status: c3 and c4 are dates, c5 and c6 are values, and c7 is the type of the claim. A type of status is still a status, and the name in the file, "Outcome type", means the same. The doubt is fair, because "type, status" doesn't say whose status it is. But no other reading leads to another column, and both people chose c8.

### P4 age

**The extra topic matters.** The field is `age` in years. The prompt says that several topics belong together, so "age, joined" is the age at joining. Somebody who joined at 30 ten years ago is 40 now. The prompt also says that a name doesn't fit if it says something else. Against that, c10 is the only choice about age, c9 is an id, and the first person chose c10. Both answers can be defended, and the real name doesn't help: "Age at signup" isn't the age in years either.

The older prompt, `cleaning-columns-2`, asks for the choice that fits better than the others, which speaks more for c10. So the two prompts don't even ask quite the same here.

### P10 region

**c4 is the best answer, with a small doubt.** The prompt itself says that customer and region are the region of the customer, and no other choice is about a region. A kind of region, such as urban or rural, is possible. But "type" comes only from Verity's word list, which turns "group" into "type". A group of zones is a region, only a larger one. Both people chose c4.

### P10 age

**The extra topic matters, and the expected answer isn't true in the file.** "Age, start" can be the age at the start of something, or where a range of ages begins. The file has the second: "Age band start" would be 30 for everybody from 30 to 39. The [first review](case-review.md#all-33-questions) said that already, and the case wasn't changed then. It should have been.

## What it means for the evaluation

**The cases are usable, with two weak questions of 33.** They can't make a model pass or fail on their own:

| If a model | then P4 `age` and P10 `age` count as |
|---|---|
| names c10 and c8 | right, although Verity's own rule wouldn't accept that |
| leaves them open, as the reviewer did | two missing of 25. That is exactly what the marks allow, so all the other 23 have to be right |

- **So a careful model has no room left,** and a less careful one gets two points. Both blur what the evaluation should measure.
- **The comparison of the arms can move by up to 2 of 25.** One arm is only better with 5 more, so these two can't decide that alone, but they can tip it.
- **The marks stay fair, and nothing speaks for changing them.** A person reached them with the same text: 23 right, none wrong, no guess. The marks about the form of a reply don't apply to a person. Without the two weak questions, 23 of 25 would leave room for two real misses, as it was meant.
- **The sheet left out one sentence that the model gets** in the newer prompt: that "unclear" counts as a mistake too if one name fits. So the reviewer was a little freer to leave a question open. That doesn't change what "age, joined" means.
- **Two of the six results use another text than the sheet.** The arm "now", once for Gemma and once for GPT-OSS, has the older prompt. It doesn't say that `claim_date` is the day of the damage, and it has other rules. So for that arm the review confirms less, most of all for `claim_date` in P3, P7 and P9. This isn't a fault to correct: the arm measures the prompt as it is in the code, and the comparison is about that difference.

## The correction

**Two names in the case file, and nothing else.** Proposed here first, then allowed by the owner and made on 2 January 2027.

| | The reviewer saw | Since | What the model gets |
|---|---|---|---|
| P4, c10 | Age at signup | Age confirmed | age, and something Verity doesn't know |
| P10, c8 | Age band start | Age stated | age, and something Verity doesn't know |

So the names in the file mean an age, and no other topic stands beside them. There are no rows behind a name that could say otherwise: [what that means](next-evaluation.md#what-changed). P1 and P6 already have the same description for `age`, and both people answered those as expected.

**The same as before:** the 60 requests, the 25 and 8 questions, the expected answers and the marks. 12 requests changed, 6 for each file. The most it can cost went from 2,909.9 to 2,910.9 neurons, and from 52,078 to 52,095 tokens at Groq, both within the limits. The tests of the plan pass. **The plan has a new SHA-256,** and the program refuses the old one. A simple rule without a model still gets 19 of the 25.

| Other ways | Why not |
|---|---|
| Change nothing | Possible. Then the result has to be read with these two in mind |
| Expect "nobody can tell" | It would count c10 and c8 as guesses, and one guess is enough to fail. But they can be defended too. It would also change 25 and 8, and with them the marks |
| Leave the two out | It changes the marks: 23 of 23 would be much harder |

## What this can't show

- **How the reviewer worked isn't recorded yet:** if they were alone, without an AI, and hadn't seen other answers. The sheet asks that at its end. Until then, this is a second review by a person, but not a proven blind one.
- **Two people aren't a measure of how hard the questions are.**
- **The judgement of the four doubts isn't independent.** It comes from the one who wrote the cases.
- **A right answer is the best choice from a short text, not the truth about a file.** In P1 and P6 the names are "Age on first visit" and "Age when insured". The model can't see that, and its rules say that the known topic still counts. So the expected answer follows from the text there, but not every such column would be right in a real file.
