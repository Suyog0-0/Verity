# The next evaluation

**Final version, frozen on 1 January 2027, and not allowed yet. No request has left.** 60 requests to two models, with invented data, on the free plans. It needs the owner's yes. Two earlier versions were never sent: one with 69 requests could have cost 6,081 neurons, and 3,000 are allowed. The other had the same 60 requests, byte for byte, but [no code for the marks](#the-marks).

[Three arms](#three-arms) · [What would be sent](#what-would-be-sent) · [Why Ask gets no request](#why-ask-gets-no-request) · [The marks](#the-marks) · [The independent review](#the-independent-review) · [Limits and cost](#limits-and-cost) · [Checked again](#checked-again) · [The cases](#the-cases) · [What was built](#what-was-built) · [What this can't show](#what-this-cant-show)

## Three arms

Each file goes to all three, one after the other. Which one is first changes from file to file.

| Arm | What it gets | Compared with the one before, this tells |
|---|---|---|
| **A. Old native prompt** | `cleaning-suggestions-4` with its own form | |
| **B. New native prompt** | `cleaning-columns-2` with its own form. It is in the code, switched off | What the new **wording and form** bring, both together |
| **C. New prompt, examples also as turns** | B, letter by letter, with its three examples a second time, as turns of a conversation. [LangChain writes them](architecture-reassessment.md#langchain-once-more) | What **more few-shot examples** bring |

- **No result of this test can speak for or against LangChain.** A plain loop writes the same turns, byte for byte, and [a test](../../worker/tests/test_example_turns.py) compares them. A model can't see who wrote a request. So if C is better, the reason is few-shot prompting, and Verity can do that without LangChain.
- **What LangChain could still bring is less work for developers.** This test doesn't measure that. What was [found so far](architecture-reassessment.md#langchain-once-more) speaks against it: one line of code saved, 38 packages more, and weaker checks.
- **The same for all three:** gateway, model, questions, facts, temperature, length limit, right answers and Verity's checks.
- **One thing isn't the same: the form of the reply.** The old prompt describes its own form, and with another one it would be a prompt that nobody ever tried. A fixed translator turns each form into the same suggestion, and the same checks decide. So A to B is never "only the wording".
- **Without AI** is the fourth to compare with. Verity alone gets 0 of the 25 questions that can be known: it asks the person each time. It gets none wrong.

## What would be sent

| Model | Provider | Files | Arms | Requests |
|---|---|---|---|---|
| Gemma 4 26B, `@cf/google/gemma-4-26b-a4b-it` | Cloudflare | 10 | 3 | 30 |
| GPT-OSS 120B, `openai/gpt-oss-120b` | Groq | 10 | 3 | 30 |
| GLM 4.7 Flash, for Ask | Cloudflare | | | [0](#why-ask-gets-no-request) |
| **Together** | | | **20 for each arm** | **60** |

**All 10 files with 33 questions:** 25 can be known, and 8 can't. The plan before had 5 files with 12 and 4. That was too little to tell two arms apart.

[`next-evaluation.json`](../../backend/Verity.Api.Tests/Benchmark/next-evaluation.json) has every request with its fingerprint, the prompts, forms, right answers, settings, marks and the code that judges. Its own SHA-256 is what the owner would allow:

```text
d4884d97dca26095b4ba74a62635f4955d96f56026737a17d648a3578d25f500
```

**The program refuses to start** without exactly this value, or if the code that judges has changed since. It refuses each request that isn't in the file, and each that was sent before.

### What was given up

| Given up | Why | What it costs |
|---|---|---|
| All 39 requests for Ask | They could show nothing, see below | No new number for GLM |
| The 5 files that were kept back | More questions in one test, instead of two small ones | **No unseen file is left.** Whoever passes needs new cases for a second test |
| Replies of up to 3,000 tokens | That length alone made the plan too expensive | A reply over 1,200 tokens is cut off and counts as not usable. The longest of the last comparison had 519 |

## Why Ask gets no request

**None of the 13 chosen questions needs AI.** On 1 January 2027 Verity got a [search of its own](architecture.md#ask-agent). It tries every recipe about what a question names, and keeps those that pass the checks. For each of the 20 frozen questions exactly one meaning is left, and [all 20 answers are right](../../backend/Verity.Api.Tests/Benchmark/NextTests.cs). The same is true for the 12 questions of the last comparison, where GLM got 8.

**A model couldn't do better on them.** Its plan has to pass the same checks, so it could only find the same meaning, or none. 39 requests would have measured how often GLM fails to find what Verity already has.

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

**So there are six results, never one in common:** two models with three arms each. The two that may be missing can be in one file or in two. Nobody rounds, and nothing is averaged.

**One arm is better than another of the same model only with at least 5 more of the 25 right for a person,** and not more wrong or guessed, by the model or after the checks. Less is "no clear difference". Why 5: if two arms were equally good and differed in 5 questions, all 5 would fall to the same named arm about 3 times in 100. There are four such comparisons, and questions of one file belong together, so even 5 is a hint and not proof.

**What is counted,** for each arm and model:

- the column that the **model chose**, and what a **person would see** after Verity's checks, never mixed
- right, rightly left open, missed although it could be known, guessed, wrong
- right but without evidence of its own column, which counts as a guess that happened to fit
- evidence that belongs to another column. Only the old arm names evidence. In the other two Verity adds it
- replies in the right form, accepted by Verity, and right but not usable

**Only whole comparisons count**

- Before a file begins, the most that its three requests can cost has to fit into what is left of the 3,000 neurons. If not, the run ends there.
- If one of the three fails, the file isn't counted in any arm, and its other requests aren't sent any more.
- **A run that ends early gives no mark and no winner.** The report then says "incomplete" and how many files were complete.

**The rules**

- One reply for each request. No correction, no second try, temperature 0.
- Nobody changes a prompt, a rule or a mark because of the result and asks again.
- **Passing isn't approval.** It only allows a second test with new cases, and then the [benchmark](benchmark-plan.md), which asks several times over. `approved` in the [list of prompts](../../backend/Verity.Api/Prompts/registry.json) stays empty until then.
- **LangChain doesn't get into the product by winning.** It would have to save work or make Verity easier to maintain. So far it [does neither](architecture-reassessment.md#langchain-once-more).

## Limits and cost

| | Cloudflare, Gemma | Groq, GPT-OSS |
|---|---|---|
| Requests | 30, one after the other, 5 seconds apart | 30, one after the other, 65 seconds apart |
| Longest reply | 1,200 tokens | 1,200 tokens |
| At the very most | **2,482 neurons:** A 1,019, B 679, C 784 | **89,565 tokens:** 53,565 in, and 36,000 out |
| The program stops at | 3,000 neurons | 30 requests |
| Free each day | 10,000 neurons | 200,000 tokens, 100 requests, and 8,000 tokens a minute |
| Largest at once | 260 neurons, for a whole file | **3,968 tokens in a minute,** of 8,000 |
| Cost | $0 | $0 |

- **How the numbers are made.** For Cloudflare, each byte counts as a token, which is more than can happen. For Groq that would be far too much, so the estimate gets 25% on top. In the last test the real number was at most 5% above the estimate.
- **Groq counts for the whole account.** One request every 65 seconds means never two in the same minute. 30 of 100 requests a day are used. The 12 of 31 December would still fit beside them.
- **Expected: far less.** The last 36 requests to Cloudflare took 443 neurons in all.
- **It stops by itself** at the first error, at a request that isn't in the list, or if a reply can't be measured. What was sent isn't sent again.
- About 40 minutes, most of it waiting.

## Checked again

On 1 January 2027, by reading only. Nothing was changed and no model was asked.

| | Cloudflare | Groq |
|---|---|---|
| Model | There, under the same id, with the [same price](https://developers.cloudflare.com/workers-ai/platform/pricing/) as in the code: 9,091 neurons for a million tokens in, 27,273 out | There, and not among the [models that end](https://console.groq.com/docs/deprecations) |
| Free limits | 10,000 neurons a day | The same as before for this account |
| Plan | **Not read again.** The page asked for a new sign-in. On 31 December: free, and no payment method | Free |
| Used this month | **Not read again** | Nothing |
| What happens to the content | [Not kept and not used for training](https://developers.cloudflare.com/workers-ai/platform/data-usage/), says Cloudflare | Zero Data Retention is on, for everything |

**Before the first request,** the plan, the payment method and the use of the day have to be read in both accounts. **If Cloudflare shows more than 7,500 neurons used that day, nothing is sent.** The allowance starts again every day at 00:00 UTC, so only the day of the run counts.

## The independent review

**It hasn't happened yet.** No person from outside was available on 1 January 2027, so the limitation stays: the one who wrote the prompts also wrote the cases, the right answers and the scorer.

**It is prepared.** The [review sheet](case-review-sheet.md) has the 33 questions with what the model sees and without the expected answers. Somebody who didn't write them fills it in, and only then compares it with [the expected answers](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-2.json). They should look at four things:

1. Is each expected answer the only good one?
2. Can really nobody tell for the 8 open questions, all in N4, N5, N7 and N9?
3. Do the names look like real files, and not like the prompt's own examples?
4. Are [the marks](#the-marks) fair, and is anything missing in them?

**The author read all 33 once more on that day and changed nothing.** That isn't an independent check. Two places deserve a second look:

- **N5, type of insurance.** The column is called "Sector". Verity tells the model that it is about a region, so "nobody can tell" is right for what the model sees. A person who sees the name could think otherwise.
- **N2 and N8, start and end.** They need a comparison of two columns, because Verity's own words for "Valid until" name start and end.

**If the review finds a fault before the owner's yes,** the case is corrected, and the plan is frozen again with a new SHA-256. **After the yes nothing changes any more:** no prompt, case, right answer or mark. A fault found later is written beside the result.

## The cases

Written and frozen on 31 December 2026, before the new prompts went into the code. No prompt was changed because of them.

**The files are still unseen by any model,** and the plan uses all of them. The questions for Ask are unseen too, but they [aren't sent](#why-ask-gets-no-request).

| | Data Preparation | Ask |
|---|---|---|
| File | [`columns-holdout-2.json`](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-2.json) | [`ask-holdout-2.json`](../../backend/Verity.Api.Tests/Benchmark/ask-holdout-2.json) |
| Cases | 10 files, N1 to N10: 5 clear, 2 ambiguous, 2 with too little to go on, 1 with orders to the AI in its column names | 20 questions: 6 easy (E201 to E206) and 14 with several steps (M201 to M214) |
| What a model is asked | 33 questions. 25 can be known. 8 can't, and only "unclear" is right | All 20 |
| What Verity settles itself | 20 more, all right | Refusals are [tested elsewhere](privacy.md), because they never reach a model |
| SHA-256 | `23abd9c61bf2cb60b80383bf7579e4e521edb35a8046327b67d3f8f690acb5b9` | `78862913c67e0cfcc38d42638f5d8aa39382de2eaf9ff3a26f8121d09951c445` |

[Tests](../../backend/Verity.Api.Tests/Benchmark/NextTests.cs) check that:

- each expected answer for Ask follows from the rows, worked out in plain steps without a query of Verity's
- each question has at least one right recipe, so a miss is the model's
- each column that can be known is among the choices, and no other choice has the same facts
- no input is the same as one from before, and no file can change in silence

**Without any model,** simple fixed rules got 15 of the 20 questions right on 31 December 2026, none wrong, and stopped at 5. Since 1 January 2027 [Verity's search](#why-ask-gets-no-request) gets all 20.

## What was built

After the cases were frozen, so that they can't be fitted to it. **AI is still off,** and nothing is connected to a provider.

| | Data Preparation | Ask |
|---|---|---|
| New | If every open question is about a column, the API uses `cleaning-columns-2` ([`Columns.cs`](../../backend/Verity.Api/Application/Columns.cs)) | The API uses `ask-recipe-2` ([`AskRecipe.cs`](../../backend/Verity.Api/Application/Agent/AskRecipe.cs)) |
| Kept | `cleaning-suggestions-4` for dates, numbers, ids and values | `ask-agent-4`, as the way back. Only tests can switch to it |
| Verity settles first | Columns that only one choice fits, or that nothing tells apart. The page says so, and no model is asked | Questions with one meaning. No model is asked |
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
- **A neutral view.** Cases, right answers, prompts, rules, marks and scorer all come from the same engineering process, which also knew the results of the last test. Nobody independent has checked them. That stays the main limit of this plan, whatever its result. 8 of the 79 column names are among the last ones too, such as `Age` and `Sex`. Better cases would come from somebody else.
- **Anything about a model for Ask.** It isn't asked.
- **Whether the wording or the form helped,** if the new prompt is better than the old one.
- **Real files.** Every file is invented.
- **Dates, numbers, ids and codes.** Only questions about columns are here. For the others the [benchmark](benchmark-plan.md) has its own.
