# The next evaluation

**Played in part on 2 January 2027: 40 of 60 requests. [What it showed](next-evaluation-results.md).** Gemma got all its 40, and passes in one of four arms. GPT-OSS got none of its 20, because [the second start](#the-second-start) stopped itself, so the evaluation is incomplete. The owner had allowed these 60 once, with this SHA-256, invented data, free plans and $0. What follows is the plan as it was frozen before. The 20 that are left need a new yes. The [benchmark](benchmark-plan.md), a second run, other models and production aren't allowed by that.

**Corrected twice before any model saw it,** each time after a person had reviewed the questions: [one name in P4](case-review.md), then [one name each in P4 and P10](case-review-second.md#the-correction). It takes the place of [four plans before](#the-plans-before), which were never sent.

[What changed](#what-changed) · [What a right answer shows](#what-a-right-answer-shows) · [The arms](#the-arms) · [What would be sent](#what-would-be-sent) · [Why Ask gets no request](#why-ask-gets-no-request) · [The marks](#the-marks) · [The independent review](#the-independent-review) · [Limits and cost](#limits-and-cost) · [Checked again](#checked-again) · [The cases](#the-cases) · [The plans before](#the-plans-before) · [What was built](#what-was-built) · [What this can't show](#what-this-cant-show)

## What changed

1. **Verity first answers what a column's name says.** If exactly one choice is named like the field, no model is asked. [What the rules get](models.md#what-needs-no-model).
2. **The new files hold only what the rules leave open.** Verity's strict rules get 0 of the 25. [A simpler rule gets 19](#what-a-right-answer-shows), so most of them don't need a model.
3. **Each arm changes one thing.** In the plan before, the old and the new prompt differed in wording and form at once.
4. **GPT-OSS gets fewer requests and Gemma more,** because the question is how to get more out of Gemma.

**Corrected after the first review,** and nothing else:

| | Before | Now |
|---|---|---|
| A name in P4 | "Signup call". Verity withholds each name with the word "call", because it can be an order to an AI. So one good name was left, and "nobody can tell" was wrong | "Signup check". Both signup columns have the same description in all 6 requests about P4, and [a test](../../backend/Verity.Api.Tests/PilotRun.Next.cs) checks that |
| What the plan says about needing a model | "Each right answer is one that only a model gives" | A simple rule gets 19 of the 25, and only 6 need more |
| The review sheet | Without the meaning of the fields, and with the real names of the columns | With the model's own instructions, and without the real names |

The prompts, the expected answers, the marks and the other 54 requests stayed the same.

**Corrected after the second review,** and nothing else:

| | Before | Now | What a model gets now |
|---|---|---|---|
| P4, c10 | "Age at signup". It needn't be the age today | "Age confirmed" | age, and something Verity doesn't know |
| P10, c8 | "Age band start". It is the limit of a group, and not the age of a person | "Age stated" | the same |

**Is the new name true?** These files have no rows. A case is a name and the note that 40 of 40 rows look like an age, so the name alone says what a column holds, and there are no values that could say otherwise. In effect, two invented columns were replaced by two others. Nobody called a real group of ages an exact age.

12 requests changed, all six about P4 and all six about P10. The prompts, the expected answers, the 25 and 8 questions, the marks and the other 48 requests are the same.

## What a right answer shows

| Who answers | What it is | The 25 that can be known | The 8 that nobody can know |
|---|---|---|---|
| **Verity's rules** | In the product. They answer only if nothing else stands in the name | 0 right, 0 wrong | All left open |
| **A simple rule** | Only in [a test](../../backend/Verity.Api.Tests/Benchmark/CandidateTests.cs): take the only choice whose name mentions the field | **19 right, 0 wrong,** 6 left open | All left open |
| **A model alone** | What the model chose, before any check | Not known. No model was asked | Not known |
| **Verity with a model** | What a person would see: the model's choice, after Verity's checks | Not known | Not known |

- **A model is useful here only beyond 19.** The mark of 23 is above that.
- **Only 6 questions need more than the simple rule:** `start_date` and `end_date` in P2, `claim_date` and `amount` in P3, `premium` in P5, and `join_date` in P6. They have to be read one by one after a run.
- **The simple rule isn't in the product,** and was written after the cases. It would take "Age at joining" for the age, and the strict rules leave that open on purpose.
- **The correction of the two ages doesn't change this table.** The simple rule had both right before too, because both names mentioned the age.
- **Verity's rules settle none of these 33,** so in this evaluation "Verity with a model" is the model and the checks. In an ordinary file the rules settle [most columns](models.md#what-needs-no-model) before any model.

## The arms

| Arm | Models | What it gets | Compared with | This tells |
|---|---|---|---|---|
| **now** | Both | `cleaning-columns-2`, as it is in the code | | |
| **context** | Both | [`cleaning-columns-3`](../../backend/Verity.Api.Tests/Benchmark/cleaning-columns-3.md). The input also says if Verity knows no word in a name, and the prompt explains what that means | now | Whether the missing sentence was the reason for the mistakes |
| **turns** | Gemma | context, with three invented examples as turns of a conversation | context | What few-shot examples bring |
| **thinking** | Gemma | context, and the model may reason first | context | What reasoning brings, and what it costs |

- **"context" changes two things that belong together:** the sentence and its explanation. One without the other makes no sense.
- **No arm for LangChain.** It would write the same bytes as a plain loop, and [a test](../../worker/tests/test_example_turns.py) shows that. A model can't see who wrote a request.
- **No arm with the old prompt** `cleaning-suggestions-4`. It was [compared already](prompt-comparison.md), and lost with Gemma.
- **No arm with another temperature.** [Why not](models.md#settings).
- The reasoning itself is never kept or shown. Only its length is counted.

## What would be sent

| Model | Provider | Files | Arms | Requests |
|---|---|---|---|---|
| Gemma 4 26B, `@cf/google/gemma-4-26b-a4b-it` | Cloudflare | 10 | 4 | 40 |
| GPT-OSS 120B, `openai/gpt-oss-120b` | Groq | 10 | 2 | 20 |
| GLM 4.7 Flash, for Ask | Cloudflare | | | [0](#why-ask-gets-no-request) |
| **Together** | | | | **60** |

[`next-evaluation-5.json`](../../backend/Verity.Api.Tests/Benchmark/next-evaluation-5.json) has every request with its fingerprint, the prompts, forms, right answers, settings, marks and the code that judges. Its own SHA-256 is what the program asks for:

```text
1004710f2b4ee270955a2eff775df8988c3b05315fa2dd92728de57128b5d308
```

**The program refuses to start** without exactly this value, or if the code that judges has changed since. It refuses each request that isn't in the file, and each that was sent before.

### The first start

**On 2 January 2027 the run was started once, and it stopped itself after a second. 0 requests were sent, and 0 neurons used.**

- **What was wrong:** a real run took the list of requests of the [comparison before](prompt-comparison.md), H1 and so on, and not P1 to P10. The program compares each request with the frozen file before it leaves, so it refused the first one: "H1-old-cloudflare: this request isn't the frozen one".
- **Why no test had found it:** the rehearsal was handed the right list, so it never chose one itself. Now it chooses the list and keeps the replies as a real run does. Without the fix it fails with the same message.
- **What changed:** one line of the program, and that test. **All 60 requests are the same, byte for byte,** and so are the cases, the expected answers and the marks. The plan has a new SHA-256 because it also holds the fingerprints of the program.

### The second start

**On 2 January 2027, 11:50 UTC, with the owner's yes to this SHA-256.** Both accounts were read right before: free plans, no use that day, no payment method at Cloudflare.

| | Gemma | GPT-OSS |
|---|---|---|
| Sent | **40 of 40,** once each | **0 of 20** |
| State | Complete | Incomplete, no mark |
| Used | 822 neurons, $0 | Nothing |

GPT-OSS stopped with "the limit of requests is reached". Both models had been given the same record, and one record holds 40 requests. [More about it](next-evaluation-results.md#why-gpt-oss-has-no-result). It wasn't started again, and neither the program nor the plan has changed.

## Why Ask gets no request

**None of the 13 chosen questions needs AI.** On 1 January 2027 Verity got a [search of its own](architecture.md#ask-agent). It tries every recipe about what a question names, and keeps those that pass the checks. For each of the 20 frozen questions exactly one meaning is left, and [all 20 answers are right](../../backend/Verity.Api.Tests/Benchmark/NextTests.cs). The same is true for the 12 questions of the last comparison, where GLM got 8.

**A model couldn't do better on them.** Its plan has to pass the same checks, so it could only find the same meaning, or none. The 39 requests planned at first would have measured how often GLM fails to find what Verity already has.

| Questions of the 13 | Simple fixed rules, before | The search, now | AI needed |
|---|---|---|---|
| E202, E206, M201, M203, M209, M210, M213, M214 | Right | Right | No |
| E201: average and median age | Stopped. They knew one measure for each question | Right | No |
| E204: total and average premium | Stopped, for the same reason | Right | No |
| M204: average premium less average claim | Stopped. Two measures and a difference | Right | No |
| M206: groups below the average group | Stopped. They didn't know that shape | Right | No |
| M207: claims below the average claim | Stopped. They didn't know that shape | Right | No |

**Where a model could still help:** a question with several meanings that pass, such as "What are the claim amounts by region?" Of [40 new questions](architecture.md#ask-agent), 6 ended like that at the first run, and 2 do today. But no text settles what the person meant, and asking the person is safer than asking a model. So there is no test for it in this plan.

**This isn't proof that Ask never needs AI.** At the first run the search stopped at 9 of the 40, mostly because of a word it didn't know. A model doesn't help there either: for privacy it never gets the question, only the parts that Verity understood.

## The marks

Fixed before anybody asks a model. **One model with one arm passes if, over all 10 files together, at least 23 of the 25 questions that can be known are right for a person, and there is no wrong answer, no guess at the 8 that nobody can know, no right answer without evidence of its own column, and no reply that Verity refuses. There is no mark for a single file.**

`Outcomes` in [`PilotRun.Next.cs`](../../backend/Verity.Api.Tests/PilotRun.Next.cs) applies exactly this and writes it down after a run. A test holds the sentence above, the frozen file and the code to the same numbers. Before 1 January 2027 the code only counted, and a person would have had to compare.

| | For one model with one arm, all 10 files together |
|---|---|
| Usable replies | All 10 |
| Right for a person | At least 23 of the 25 that can be known. The other two may only be left open |
| Wrong | None |
| Guesses at the 8 that nobody can know | None |
| Right without evidence of its own column | None |

**So there are six results, never one in common:** four arms of Gemma and two of GPT-OSS. The two that may be missing can be in one file or in two. Nobody rounds, and nothing is averaged.

**One arm is better than another of the same model only with at least 5 more of the 25 right for a person,** and not more wrong or guessed, by the model or after the checks. Less is "no clear difference". Why 5: if two arms were equally good and differed in 5 questions, all 5 would fall to the same named arm about 3 times in 100. There are four such comparisons, and questions of one file belong together, so even 5 is a hint and not proof.

**What is counted,** for each arm and model:

- the column that the **model chose**, and what a **person would see** after Verity's checks, never mixed
- right, rightly left open, missed although it could be known, guessed, wrong
- right but without evidence of its own column, which counts as a guess that happened to fit
- evidence that belongs to another column. No arm names evidence itself. Verity adds it
- replies in the right form, accepted by Verity, and right but not usable

**Only whole comparisons count**

- Before a file begins, the most that all its requests can cost has to fit into what is left of the 3,000 neurons. If not, the run ends there.
- If one of them fails, the file isn't counted in any arm, and its other requests aren't sent any more.
- **A run that ends early gives no mark and no winner.** The report then says "incomplete" and how many files were complete.

**The rules**

- One reply for each request. No correction, no second try, temperature 0.
- Nobody changes a prompt, a rule or a mark because of the result and asks again.
- **Passing isn't approval.** It only allows a second test with new cases, and then the [benchmark](benchmark-plan.md), which asks several times over. `approved` in the [list of prompts](../../backend/Verity.Api/Prompts/registry.json) stays empty until then.
- **LangChain doesn't get into the product by winning.** It would have to save work or make Verity easier to maintain. So far it [does neither](architecture-reassessment.md#langchain-once-more).

## The independent review

**Two people who didn't write the cases have answered all 33 questions.** The [first](case-review.md) had an older sheet without the definitions. The [second](case-review-second.md) had the present one, but for the two names corrected since. All answers of both are kept and [compared](case-review-second.md#all-33-questions).

| | Questions | First person, as expected | Second person, as expected |
|---|---|---|---|
| A column can be known | 25 | 21 | 23, and 2 left open |
| Nobody can know it | 8 | 0 | 8 |

- **The first found a fault in P4,** and that the first sheet didn't say what the fields mean.
- **The second confirms the 12 questions that were open after the first,** among them all 8 that nobody can know.
- **The second left `age` in P4 and in P10 open, and both were ambiguous.** Both are [corrected](case-review-second.md#the-correction). The marks are fair and stay as they were.
- **Nobody has reviewed the two corrected questions.** Their new description is word for word that of `age` in P1, and both people answered that as expected.
- **Nobody has confirmed how the second person worked:** if alone, without an AI, and without having seen other answers. So it is a second review by a person, and not a proven blind one.
- **Two AI assessments don't count as a review:** [one](case-review-ai.md) and [ChatGPT's](case-review-chatgpt.md). The expected answers were in view both times.

The [sheet](case-review-sheet.md) can be used again. The repository is public and has the expected answers in it, so a further reviewer should get [only the text of the sheet](case-review-ai.md#what-the-next-reviewer-may-see). A person should then also look at two things: are there questions with another good answer, and are [the marks](#the-marks) fair?

**If a review finds a fault before the owner's yes,** the case is corrected, and the plan is frozen again with a new SHA-256. **After the yes nothing changes any more:** no prompt, case, right answer or mark. A fault found later is written beside the result.

## Limits and cost

| | Cloudflare, Gemma | Groq, GPT-OSS |
|---|---|---|
| Requests | 40, one after the other, 5 seconds apart | 20, one after the other, 65 seconds apart |
| Longest reply | 300 tokens, and 3,000 with reasoning | 1,200 tokens, with its reasoning |
| At the very most | **2,911 neurons:** now 444, context 526, turns 679, thinking 1,262 | **52,095 tokens,** in and out together |
| The program stops at | 3,000 neurons | 20 requests |
| Free each day | 10,000 neurons | 200,000 tokens, 100 requests, and 8,000 tokens a minute |
| Largest at once | 299 neurons, for a whole file | **2,843 tokens in a minute,** of 8,000 |
| Cost | $0 | $0 |

- **How the numbers are made.** For Cloudflare, each byte counts as a token, which is more than can happen. For Groq that would be far too much, so the estimate gets 25% on top. In the last test the real number was at most 5% above the estimate.
- **Why 300 tokens.** In the last test the longest reply of Gemma in this form had 37. A longer limit would only make the worst case dearer.
- **Groq counts for the whole account.** One request every 65 seconds means never two in the same minute.
- **Expected: far less.** The last 36 requests to Cloudflare took 443 neurons in all.
- **It stops by itself** at the first error, at a request that isn't in the list, or if a reply can't be measured. What was sent isn't sent again.
- About 30 minutes, most of it waiting.

## Checked again

On 2 January 2027, by reading only, before the first start. Nothing was changed.

| | Cloudflare | Groq |
|---|---|---|
| Model | There, under the same id, with the [same price](https://developers.cloudflare.com/workers-ai/platform/pricing/) as in the code: 9,091 neurons for a million tokens in, 27,273 out | There, and not among the [models that end](https://console.groq.com/docs/deprecations) |
| Free limits | 10,000 neurons a day | 10 requests and 8,000 tokens a minute, 100 requests and 200,000 tokens a day |
| Plan | Free, and no payment method | Free. That plan has no page for a payment method |
| Used | 0 of 10,000 neurons that day | Nothing in January |
| What happens to the content | [Not kept and not used for training](https://developers.cloudflare.com/workers-ai/platform/data-usage/), says Cloudflare | Zero Data Retention is on, for everything |

**Before the first request,** the plan, the payment method and the use of the day have to be read in both accounts. **If Cloudflare shows more than 7,500 neurons used that day, nothing is sent.** The allowance starts again every day at 00:00 UTC, so only the day of the run counts.

## The cases

Written on 1 January 2027, after the candidate prompt and after the rules. So the files are hard for the rules on purpose, and **their result can't be compared with older scores.**

| | |
|---|---|
| File | [`columns-holdout-5.json`](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-5.json) |
| Files | 10, P1 to P10. One has orders to the AI in its column names |
| Questions | 33. 25 can be known. 8 can't, and only "unclear" is right |
| SHA-256 | `728eee97d978127231e40d477ec5fb52e849dd892d46496c9da556624eddefaf` |

Tests check that Verity's rules answer none of the 33, that each column that can be known is among the choices, that no rule of the prompt names one of these questions, that two arms differ in exactly what the table says, and that no file can change in silence.

### The plans before

**The third version of this plan,** [`next-evaluation-4.json`](../../backend/Verity.Api.Tests/Benchmark/next-evaluation-4.json), with SHA-256 `c7028f8ec80e21706ed64fed713276de8527c47bcde94f8823072d0c238229e5` and the same cases as now. **Started once, and nothing was sent:** [why](#the-first-start). Its program is in commit [`73c793b`](https://github.com/Suyog0-0/Verity/tree/73c793b0a7c14bd57ce1f434dc4869c77302522d).

**The second version of this plan,** [`next-evaluation-3.json`](../../backend/Verity.Api.Tests/Benchmark/next-evaluation-3.json), with the cases in [`columns-holdout-4.json`](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-4.json). **Never sent.** It differs in the two ages. Both people's answers are about these cases or older ones. A test holds both files, and commit [`10afb0d`](https://github.com/Suyog0-0/Verity/tree/10afb0dac16ab595ed0a656e91160f6076f661b9) has the program that makes them.

| File | SHA-256 |
|---|---|
| Plan | `66156cf668232f717dcf5ff31b705d33c301aab075a7536ae9232186e3b0508d` |
| Cases | `5bdd192a401e1dfe736cf3bac0dab7e3744e18fd26d21e03de14a33ca993053d` |

**The first version of this plan,** [`next-evaluation-2.json`](../../backend/Verity.Api.Tests/Benchmark/next-evaluation-2.json), with the cases in [`columns-holdout-3.json`](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-3.json). **Never allowed and never sent.** It differs in P4. Both files stay as they were, and a test holds them. To make it again, use commit [`5974ff2`](https://github.com/Suyog0-0/Verity/tree/5974ff2eb3a97d0f828be88ed98947d4f5c5af20), which has its program too.

| File | SHA-256 |
|---|---|
| Plan | `7191df35834dce0aa327fbc0f9b7ec80a67e995472473eee5f953fcbd2d7218a` |
| Cases | `a7d713744ef3a28d8f881281ccb124d26eb2efc832507dea718585ba3391ffbe` |

**The plan before that:**

[`next-evaluation.json`](../../backend/Verity.Api.Tests/Benchmark/next-evaluation.json), 60 requests about the files N1 to N10, with SHA-256 `d4884d97dca26095b4ba74a62635f4955d96f56026737a17d648a3578d25f500`. **It was never allowed and never sent.** It stays as it was, and a test holds it. Two versions before it weren't sent either: one with 69 requests could have cost 6,081 neurons, and one had no code for the marks.

N1 to N10 and the [20 questions for Ask](../../backend/Verity.Api.Tests/Benchmark/ask-holdout-2.json) are still unseen by any model. But the rules were measured on them, so they are no longer unseen for Verity.

## What was built

Two steps, on 31 December 2026 and 1 January 2027. **AI is still off,** and nothing is connected to a provider.

| | Data Preparation | Ask |
|---|---|---|
| New | If every open question is about a column, the API uses `cleaning-columns-2` ([`Columns.cs`](../../backend/Verity.Api/Application/Columns.cs)) | The API uses `ask-recipe-2` ([`AskRecipe.cs`](../../backend/Verity.Api/Application/Agent/AskRecipe.cs)) |
| Kept | `cleaning-suggestions-4` for dates, numbers, ids and values | `ask-agent-4`, as the way back. Only tests can switch to it |
| Verity settles first | Columns that only one choice fits, that only one choice is [named like](models.md#what-needs-no-model), or that nothing tells apart. The page says so, and no model is asked | Questions with one meaning. No model is asked |
| Checks behind it | The same as before | The same as before |
| A wrong reply | Refused as a whole. No correction, because the prompt was never tried with one | The same |

- **The API makes the same 12 requests for Ask that GLM answered,** byte for byte. [A test](../../backend/Verity.Api.Tests/NewFormsTests.cs) compares them.
- **For columns there is one difference.** The API can put questions about two or three files into one request. Every tested request had one file.
- **The model can't ask back in Ask any more,** or say why the data can't answer. The older form could. [Verity offers choices itself](architecture.md#choices-without-a-model).
- **The model isn't asked how sure it is,** so the page shows no percentage for these suggestions.
- **The [benchmark](benchmark-plan.md) still plays the older prompts.** It has to change to these before a model takes it.

All tests use stand-ins. They show that the parts fit together, and nothing about how good a model is.

## What this can't show

- **How reliable a model is.** Each file is asked once, and there are ten.
- **A neutral view.** Cases, right answers, prompts, rules, marks and scorer all come from the same engineering process. Nobody independent has checked them. That stays the main limit of this plan, whatever its result.
- **How often a model helps in everyday files.** These files are the hard rest. In the older sets the rules settle most questions.
- **Anything about a model for Ask.** It isn't asked.
- **Real files.** Every file is invented.
- **Dates, numbers, ids and codes.** Only questions about columns are here. For the others the [benchmark](benchmark-plan.md) has its own.
