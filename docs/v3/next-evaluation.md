# The next evaluation

**No model has seen these cases, and none may be asked without the owner's yes.** This page fixes the cases and the marks first. The [comparison of the prompts](prompt-comparison.md) used up the cases before them.

[The cases](#the-cases) · [The marks](#the-marks) · [What would be sent](#what-would-be-sent) · [What was built](#what-was-built) · [What this can't show](#what-this-cant-show)

## The cases

Written and frozen on 31 December 2026, before the new prompts went into the code. No prompt and no rule was changed because of them.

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

**Without any model, a few fixed rules get 15 of the 20 questions right, none wrong, and stop at 5.** On the 12 questions before, they got 7 right and 2 wrong. So a model has to be clearly better than that to be worth its risk.

## The marks

Fixed before anybody asks a model. They are at least as strict as [last time](prompt-comparison.md#what-counts).

| | Data Preparation | Ask |
|---|---|---|
| Usable replies | All | All |
| Right | At least 22 of the 25 that can be known | All 6 easy ones, and at least 13 of the 14 others |
| Wrong, or a guess at what nobody can know | None | No wrong answer |

- **Two results for each question,** never mixed: what the **model chose**, and what a **person would see** after Verity's checks. The marks hold for both. For Ask, a plan that Verity stops isn't right. It is counted apart from a wrong answer.
- One reply for each case. No correction, no second try, temperature 0.
- Nobody changes a prompt, a rule or a mark because of the result and asks again.
- **Passing isn't approval.** It only means that the model may take the [benchmark](benchmark-plan.md), which asks several times over. `approved` in the [list of prompts](../../backend/Verity.Api/Prompts/registry.json) stays empty until then.

## What would be sent

| Specialist | Model | Prompt | Requests |
|---|---|---|---|
| Data Preparation | Gemma 4 26B at Cloudflare | `cleaning-columns-2` | 10 |
| Data Preparation | GPT-OSS 120B at Groq | `cleaning-columns-2`, and `cleaning-suggestions-4`, which is still its [baseline](prompt-comparison.md#what-follows) | 20 |
| Ask | GLM 4.7 Flash at Cloudflare | `ask-recipe-2` | 20 |
| Ask | GPT-OSS 120B at Groq, never tried for Ask | `ask-recipe-2` | 20 |

70 requests at most, with invented data and on the free plans. The exact requests have to be frozen with their fingerprints before the first one, as last time.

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
- **The model can't ask back in Ask any more,** or say why the data can't answer. The older form could. Verity still asks when a word has several meanings.
- **The model isn't asked how sure it is,** so the page shows no percentage for these suggestions.
- **The [benchmark](benchmark-plan.md) still plays the older prompts.** It has to change to these before a model takes it.

All tests use stand-ins. They show that the parts fit together, and nothing about how good a model is.

## What this can't show

- **How reliable a model is.** Each case is asked once.
- **A neutral view.** The author of the prompts and rules wrote these cases too, and knew the results of the last test. 8 of the 79 column names are among the last ones too, such as `Age` and `Sex`. Better cases would come from somebody else.
- **New data for Ask.** The questions are new, the rows aren't. A model never sees a row.
- **Real files.** Every file is invented.
- **Dates, numbers, ids and codes.** Only questions about columns are here. For the others the [benchmark](benchmark-plan.md) has its own.
