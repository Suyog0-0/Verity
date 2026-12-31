# The next evaluation

**Frozen on 31 December 2026, and not allowed yet. No request has left.** 69 requests to three models, with invented data, on the free plans. It needs the owner's yes. The [comparison of the prompts](prompt-comparison.md) used up the cases before these.

[Three arms](#three-arms) · [What would be sent](#what-would-be-sent) · [The marks](#the-marks) · [Limits and cost](#limits-and-cost) · [If more is wanted](#if-more-is-wanted) · [The cases](#the-cases) · [What was built](#what-was-built) · [What this can't show](#what-this-cant-show)

## Three arms

Each case goes to all three, one after the other. Which one is first changes from case to case.

| Arm | Prompt and form | What it tells |
|---|---|---|
| **Old** | `cleaning-suggestions-4`, and `ask-agent-3` for Ask, each with its own form. The same as in the last comparison | Whether the new ones are really better |
| **New** | `cleaning-columns-2` and `ask-recipe-2`, each with its own form. They are in the code | Whether they pass |
| **LangChain** | The new prompt and form, letter by letter, with its examples once more as turns of a conversation. [LangChain writes them](architecture-reassessment.md#langchain-once-more) | Whether examples as turns help |

- **The same for all three:** model, provider, question, facts, settings, limits, right answers and Verity's checks.
- **Old and new differ in two things,** the wording and the form of the reply. So a difference between them is one of both together. New and LangChain have the same wording and form, so there a difference comes from the turns alone.
- **Each form has a fixed translator** into Verity's own plan. After that, the same checks decide.
- **Everything goes through Verity's gateway.** LangChain sends nothing and checks nothing.
- **The fourth to compare with is no model:** the fixed rules get 8 of the 13 questions right, none wrong, and stop at 5.

## What would be sent

| Specialist | Model | Provider | Cases | Arms | Requests |
|---|---|---|---|---|---|
| Data Preparation | Gemma 4 26B | Cloudflare | 5 | 3 | 15 |
| Data Preparation | GPT-OSS 120B | Groq | 5 | 3 | 15 |
| Ask | GLM 4.7 Flash | Cloudflare | 13 | 3 | 39 |
| **Together** | | | | **23 for each arm** | **69** |

**Fewer cases than planned.** All 10 files and 20 questions with three arms would be 120 requests. So the arms stay complete and the cases are fewer:

- **Files:** N2, N3, N6, N7 and N9. 16 questions about columns, of which 12 can be known and 4 can't.
- **Questions:** E201, E202, E204, E206, M201, M203, M204, M206, M207, M209, M210, M213 and M214. These are all 5 at which the fixed rules stop, because only there can a model show that it is worth anything, and 8 others.
- **Nobody picked the others by hand.** Their fingerprints decided. E203 wasn't in the draw, because a test already used it.
- **So this set is harder for the fixed rules than usual.** On all 20 they get 15.
- **5 files and 7 questions stay unseen by any model.** They are for whoever passes. One of the 7 is E203.

[`next-evaluation.json`](../../backend/Verity.Api.Tests/Benchmark/next-evaluation.json) has every request with its fingerprint, the prompts, forms, right answers, settings, marks and the code that judges. Its own SHA-256 is what the owner would allow:

```text
5b09129269a5bfdac8f9641c14be82e16692e3b34128b11a103daaa133d55723
```

**The program refuses to start** without exactly this value, or if the code that judges has changed since. It refuses each request that isn't in the file, and each that was sent before.

## The marks

Fixed before anybody asks a model. They are those of the first plan for all cases, made smaller in the same proportion.

| | Data Preparation, for each model and arm | Ask, for each arm |
|---|---|---|
| Usable replies | All | All |
| Right | At least 11 of the 12 that can be known | All 4 easy ones, and at least 8 of the 9 others |
| Wrong, or a guess at what nobody can know | None | No wrong answer |
| Also | No right answer without evidence of its own column | At least 4 of the 5 at which the fixed rules stop |

**One arm is better than another only with at least 3 more right for a person,** and not more wrong or guessed. One or two more is no difference with so few cases. More valid JSON alone isn't better.

**What is counted,** for each arm and model:

- the column or answer that the **model chose**, and what a **person would see** after Verity's checks, never mixed
- right, rightly left open, missed although it could be known, guessed, wrong
- right but without evidence of its own column, which counts as a guess that happened to fit
- evidence that belongs to another column. Only the old arm names evidence. In the other two Verity adds it
- replies in the right form, accepted by Verity, and right but not usable

**The rules**

- One reply for each request. No correction, no second try, temperature 0.
- Nobody changes a prompt, a rule or a mark because of the result and asks again.
- **Passing isn't approval.** It only allows the unseen cases that are left, and then the [benchmark](benchmark-plan.md), which asks several times over. `approved` in the [list of prompts](../../backend/Verity.Api/Prompts/registry.json) stays empty until then.
- **LangChain doesn't get into the product by winning.** Verity's own request can hold the turns too.

## Limits and cost

| | Cloudflare | Groq |
|---|---|---|
| Requests | 54, one after the other, 5 seconds apart | 15, one after the other, 65 seconds apart |
| At the very most, if every reply had the full length | 6,081 neurons | 66,154 tokens |
| The program stops at | 3,000 neurons | 30 requests, and its own list has 15 |
| Free each day | 10,000 neurons | 200,000 tokens, 100 requests |
| Cost | $0 | $0 |

- **Expected: far less.** The last 36 requests to Cloudflare took 443 neurons in all.
- **No payment method is stored at either,** so nothing can be charged. That was read in both accounts on 31 December 2026 and has to be looked at again on the day, with the free limits.
- **It stops by itself** at the first error, at a request that isn't in the list, when the neurons run low, or if a reply can't be measured. What was sent isn't sent again.
- About 30 minutes, most of it waiting.

## If more is wanted

The first plan had two more parts. They don't fit into 70 requests, and each needs a decision of its own:

| | Requests | Together with these 69 |
|---|---|---|
| All 10 files and 20 questions, three arms | 51 more | 120 |
| GPT-OSS for Ask, never tried, with the same 13 questions and three arms | 39 more | 108 |

**Suggestion: only the 69 now.** If an arm passes, the unseen cases are more use as a second test of that arm alone.

## The cases

Written and frozen on 31 December 2026, before the new prompts went into the code. No prompt was changed because of them.

**Are the 20 questions still good for a test?** Yes, with one remark. No model has seen them, and their answers are unchanged. The check of plans was changed afterwards, but with [other questions](architecture.md#ask-agent), and the fixed rules still get the same 15 right. The remark: the author of the check knows them, so they are unseen for the models and not for the author.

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

**Without any model, a few fixed rules get 15 of the 20 questions right, none wrong, and stop at 5.** On the 12 questions before, they get 8 right and none wrong. It was 7 and 2 before the check of plans got better. So a model has to be clearly better than that to be worth its risk.

## What was built

After the cases were frozen, so that they can't be fitted to it. **AI is still off,** and nothing is connected to a provider.

| | Data Preparation | Ask |
|---|---|---|
| New | If every open question is about a column, the API uses `cleaning-columns-2` ([`Columns.cs`](../../backend/Verity.Api/Application/Columns.cs)) | The API uses `ask-recipe-2` ([`AskRecipe.cs`](../../backend/Verity.Api/Application/Agent/AskRecipe.cs)) |
| Kept | `cleaning-suggestions-4` for dates, numbers, ids and values | `ask-agent-4`, as the way back. Only tests can switch to it |
| Verity settles first | Columns that only one choice fits, or that nothing tells apart. The page says so, and no model is asked | |
| Checks behind it | The same as before | The same as before |
| A wrong reply | Refused as a whole. No correction, because the prompt was never tried with one | The same |

- **The API makes the same 12 requests for Ask that GLM answered,** byte for byte. [A test](../../backend/Verity.Api.Tests/NewFormsTests.cs) compares them.
- **For columns there is one difference.** The API can put questions about two or three files into one request. Every tested request had one file.
- **The model can't ask back in Ask any more,** or say why the data can't answer. The older form could. [Verity offers choices itself](architecture.md#choices-without-a-model).
- **The model isn't asked how sure it is,** so the page shows no percentage for these suggestions.
- **The [benchmark](benchmark-plan.md) still plays the older prompts.** It has to change to these before a model takes it.

All tests use stand-ins. They show that the parts fit together, and nothing about how good a model is.

## What this can't show

- **How reliable a model is.** Each case is asked once, and there are few. 11 of 12 can be luck.
- **A neutral view.** The author of the prompts and rules wrote these cases too, and knew the results of the last test. 8 of the 79 column names are among the last ones too, such as `Age` and `Sex`. Better cases would come from somebody else.
- **New data for Ask.** The questions are new, the rows aren't. A model never sees a row.
- **Real files.** Every file is invented.
- **Dates, numbers, ids and codes.** Only questions about columns are here. For the others the [benchmark](benchmark-plan.md) has its own.
