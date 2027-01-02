# The second evaluation

> [!IMPORTANT]
> **DRAFT / NOT APPROVED FOR EXECUTION.** No request was sent. [A person has reviewed the 50 questions](#the-review). Next the owner decides about the differences, and then the owner approves one exact plan.

Gemma passed the [first evaluation](next-evaluation-results.md) in one arm of four. This one asks if that holds on new files, and how Verity's [repaired checks](suggestion-checks.md) do beside it. **It can't approve the product.**

[What is asked](#what-is-asked) · [What is kept apart](#what-is-kept-apart) · [Proposed marks](#proposed-marks) · [Without a model](#without-a-model) · [What it can show](#what-it-can-show) · [Limits and cost](#limits-and-cost) · [The run program](#the-run-program) · [The review](#the-review) · [Hashes](#hashes)

## What is asked

| | |
|---|---|
| Model | `@cf/google/gemma-4-26b-a4b-it` at Cloudflare Workers AI, and no other |
| Prompt | [`cleaning-columns-3`](../../backend/Verity.Api.Tests/Benchmark/cleaning-columns-3.md), unchanged, with the sentence about names that it explains |
| Settings | Reasoning on, temperature 0, at most 3,000 tokens for a reply. No correction, no second try |
| Files | 23 invented ones. Verity's rules answer everything in 2 of them, so 21 reach the model |
| Questions | **50: 32 that can be known from what the model is told, and 18 that nobody can know** |
| Requests | **42.** Each file twice, the second time in the opposite order |

**The files are new.** No column name is in an older set, and no older case was renamed. They hold similar sums of money, dates of different events, ages and age ranges, regions of the customer or of something else, abbreviations, names that say too little, files without the right column, and text that pretends to give orders, in names and in cells. Verity's own worker code measured the values, so "most rows look like an age" is a measurement and not a claim.

**Only what the product itself would ask is asked.** What Verity settles by its own rules doesn't reach the model.

**Why this size.** Every reply can still be read by a person. The most it can cost fits into one free day. And 18 questions without an answer are more than twice the 8 of the first evaluation, because guessing is the mistake that hurts most.

The cases, the answers, the separate scorer and the plan aren't in the repository. They stay private until the evaluation is over.

## What is kept apart

| | What it is | Who made it |
|---|---|---|
| 1 | What the rules settle without a model | Verity |
| 2 | What the model chose: a column, or "unclear" | The model, and nothing else is from it |
| 3 | What the check says about that column's name | Verity |
| 4 | What a person sees: an ordinary suggestion, one with a warning, or an open question | Verity |
| 5 | The evidence and the sentence beside it | Verity. **It never counts as evidence of the model** |
| 6 | The decision, and the approval of the plan | A person. This evaluation can't measure it |

Each question has **two answers**: what can be known from what the model is told, and what the real name of the column says. They can differ. If a model is told "age, and something Verity doesn't know", that column is the right choice for it, even if the real name turns out to be the age of something else. Then the check has to warn.

## Proposed marks

The owner hasn't approved them. They are fixed before any reply, and don't change because of one.

| For | Mark |
|---|---|
| **The model,** in each of the two rounds by itself | At least 30 of 32 right, the same share as 23 of 25 before. No wrong column, no guess, no unusable reply |
| **Verity's checks** | No wrong or unsure column as an ordinary suggestion. At most 15% of the right ones not shown |
| **Both together** | No mark of their own. Counted: right, unsure and wrong columns that were shown, shown with a warning or held back, and how many answers need a second look |

**A model's pass doesn't make up for a check that misses its mark, nor the other way round.** In this form a model gives no evidence, so the mark about it only says that the column has a fact of its own. Verity looks that up.

## Without a model

Measured on 2 January 2027, before any request. Claude wrote the files and the answers. The [review](#the-review) came later and changed nothing here.

| Verity's own rules, 122 questions | |
|---|---|
| Settled by the values | 50: 49 right, **1 wrong** |
| Settled by the name | 9: 8 right, 1 that only a person can tell |
| Left to the person without asking a model | 13 |
| Would be asked | 50 |

**The wrong one is a real weakness:** a column with small whole numbers looks like an age, and was the only one that did. Verity doesn't enter it as an answer. It only says that nothing else holds such values, and asks no model. It isn't repaired here, because these files must not shape the rules that they test.

**The 50 questions with the [looser rule](next-evaluation.md#what-a-right-answer-shows)** that isn't in the product: 11 of 32 right, 1 wrong, 20 missed, and 3 guesses at the 18. So these files leave a model more to do than the first ten, where the rule got 19 of 25.

**How the check would show each column, if a model named it:**

| The real name says | Columns | Ordinary suggestion | With a warning | Not shown |
|---|---|---|---|---|
| The field | 31 | 1 | 25 | **5 (16%)** |
| Maybe the field | 5 | 0 | 3 | 2 |
| Something else | 110 | 0 | 4 | 106 |

- **No wrong or unsure column passes without a warning.**
- **The mark for refusals is just missed: 16%, and 15% is allowed.** One of the 5 is held back because another column has the same facts, and 4 because of their names.
- **Nearly every right answer comes with a warning.** Files like these hold only what the rules leave open. But whoever sees a warning each time may stop reading it.

So the evaluation can measure model and checks end to end, and **the checks aren't as good as intended yet.**

## What it can show

- **No mistake among 50 questions doesn't mean that there are none.** The true rate could still be up to about 6%. For guesses it is 0 of 18, so up to about 15%.
- **30 of 32 right** would fit a true rate of about 80% or more.
- **The second round isn't 50 new questions.** It only shows if the same answer comes again.
- **A model that makes no mistake doesn't test the checks.** That is why the table above counts every column and not only the chosen ones. Columns of one file resemble each other, so its 115 wrong and unsure ones prove less than the number suggests.
- **One author wrote the files, and they are in English and about insurance.** Nothing here speaks for real customer files.

## Limits and cost

| | |
|---|---|
| Requests | At most 42, each one once. A failed one counts |
| Neurons | At most 5,219 by the worst case, and the program stops at 5,500. About 2,000 are likely: the first evaluation used 48 for such a request |
| Free per day | 10,000 neurons, until 00:00 UTC. 300 requests a minute. Read on 2 January 2027 on Cloudflare's pages about [prices](https://developers.cloudflare.com/workers-ai/platform/pricing/) and [limits](https://developers.cloudflare.com/workers-ai/platform/limits/). To be read again on the day |
| Cost | **$0.** On the free plan, a request beyond the free amount fails |
| Time | 5 seconds between two requests, about 10 to 15 minutes in all |
| Data | Invented only. As before, no column name, value or number of rows leaves |

**It stops at the first error** of the provider, at a reply without a size, at a broken connection, at either limit, and at a request that isn't in the plan. Nothing is sent again. What came until then is kept and counted, and there is no mark for half a round.

## The run program

[`PilotRun.Second.cs`](../../backend/Verity.Api.Tests/PilotRun.Second.cs) uses the same gateway, adapter and gate as before.

- **A record of its own.** Its first line names the evaluation, the provider and the SHA-256 of the plan. A record of anything else is refused. In the first evaluation two models shared a record, and the second one was stopped by it.
- **It begins once.** The record has a fixed place beside the plan. If it is there, nothing is sent, also after a stop.
- **The rehearsal takes its list the way the real run does.** In the first evaluation it was handed the right one, and so missed the fault.
- **A draft is refused,** and so are a plan with another hash, changed cases, and changed code that judges.

| Rehearsed against a stand-in, without a network | Result |
|---|---|
| All 42 requests in order, each once, to the right address and model, each with its frozen fingerprint | Passed |
| Every reply kept, and the key nowhere | Passed |
| Empty and broken replies count as no result | Passed |
| Error 500, error 429 and a broken connection each stop it, without a second try | Passed |
| A second start, another provider's record and another plan are refused | Passed |
| Both limits stop it before a request leaves | Passed |
| A changed input or setting doesn't leave | Passed |
| The plan is the same each time it is made | Passed |
| A separate scorer counts the saved replies of each case: all right, all "unclear", and mixed | The same counts each time. A scorer with one fault built in was noticed |

GitHub plays this with the ten files of the first evaluation. With the new files and the separate scorer it ran on the owner's computer, because they aren't public.

## The review

**A second person answered all 50 questions on 2 January 2027.** Their answers and the full comparison stay private. The reviewer got a Word file with the 50 questions, what the model is told about each column, and its instructions. It had no expected answers, no real names of columns, no marks and no earlier replies.

| Compared with the expected answers | |
|---|---|
| The same | **47 of 50** |
| A column, as expected | 31 of 32 |
| "Nobody can tell", as expected | 16 of 18 |
| "Nobody can tell", although an answer is expected | 1 |
| A column, although "nobody can tell" is expected | 2 |
| Another column than the expected one | 0 |

- **The one left open keeps its answer.** What is said about the values tells the two columns apart.
- **The two others can be read in two ways.** The instructions support the reviewer's answer as well as the expected one. Proposed, and not decided: ask them as before, but report them apart, outside the marks of the model. That makes passing easier, because there a guess would no longer fail a round. No mark and no request would change.
- **With these answers a model would fail,** because no guess is allowed.
- **Nothing says yet how the reviewer worked.** The sheet asks if they were alone, without an AI, and hadn't seen anything about the test. Those answers are missing, so this isn't called a blind or independent review.
- **Claude judged the differences,** and wrote the cases too.

**What comes next:** the owner decides about the two questions, and about which count the 15% for refused right answers means. Then the plan is made again with the state `FROZEN`. Only then can the owner approve its hash.

The review covers what can be known from what the model is told. It doesn't cover the second answer, about the real names. That one stays Claude's own until somebody checks it too.

## Hashes

They change with every correction, and none was made since the review. SHA-256:

| | |
|---|---|
| The draft plan, `second-evaluation-1` | `b5a81a3f5c766276b32a22bb85280107453d1b3819e5818ed40d4aeaf9330b48` |
| Cases and answers | `9a9300fa4492d0fd7bdd0da4c6f52626ee629c40c232cb779ee3901ec9372ab7` |
| Separate scorer | `e06f8e54ee75bbab80cd52be350b1e12e89759d9077835f73e20e70a29110961` |
| Prompt | `29e27b943f674b8967faee45ce44d9f889c9ebd3eb2292483e378ac4a51d25e0` |

The plan also has the hash of each request, and of each of the 11 code files that judge a reply.
