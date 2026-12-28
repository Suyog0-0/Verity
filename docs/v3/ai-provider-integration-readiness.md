# V3: ready for a provider's adapter?

> [!IMPORTANT]
> **Nothing is connected, and nothing here allows a call.** No provider, account or key exists, and AI is off. This page is the handoff for whoever writes the first adapter: what may reach a model, what must stay here, and what has to be true before each next step. It describes `v3-dev` on 28 December 2026.

[Where we are](#where-we-are) · [How each agent works](#how-each-agent-works) · [What leaves](#what-leaves) · [What stays](#what-stays) · [The gateway](#the-gateway) · [What an adapter must do](#what-an-adapter-must-do) · [Test with invented data](#test-with-invented-data) · [Decisions](#decisions) · [Before a release](#before-a-release) · [Known limits](#known-limits)

## Where we are

A later level always needs a yes of its own. Reaching A or B never allows C or D.

| Level | Means | State |
|---|---|---|
| **A** Privacy work done | What leaves is a closed list, checked twice and tested | Built and tested |
| **B** Ready for an adapter | The contracts below are fixed, so that a class for a provider can be written and tested without calling one | Ready. No adapter is written |
| **C** Calls with invented data | A real model may be asked, with invented data only | **Not allowed.** The owner decides, separately for each provider |
| **D** Real data | A summary of real files, or a real question, may go to a provider | **Not allowed.** More decisions, and everything in [Before a release](#before-a-release) |

Passing tests don't make data anonymous, and say nothing about how good a model is. No real model was ever asked. So [M2, M5 and M6](roadmap.md#milestones) stay open.

## How each agent works

**Both share one gateway and nothing else.** No file reaches Ask, and no result of Ask reaches the cleaning. Each has its own prompt, its own input and its own check.

| | Data preparation | Ask |
|---|---|---|
| Starts | A person presses a button on their own batch | A person presses "Ask AI" on their own question |
| What is read | Measurements, questions and saved results, only of this batch | The question. No database at all |
| What is made of it | Sentences that Verity writes | Terms from a closed list |
| The model returns | Suggested answers, or the same facts in other words | A plan of typed queries |
| Verity checks | Every id, choice, meaning, word and piece of evidence | Every query, name and conclusion |
| If it is wrong | One correction, then V2's way without AI | One correction, then no answer |
| Then | A person uses a suggestion or doesn't. The [three human decisions](../versions.md#v2-deterministic-platform) follow as in V2 | Verity adds the limits, runs the queries as this person, and writes the answer |
| Code | [`DataSummary.cs`](../../backend/Verity.Api/Application/DataSummary.cs), [`Explanations.cs`](../../backend/Verity.Api/Application/Explanations.cs) | [`AskOutline.cs`](../../backend/Verity.Api/Application/Agent/AskOutline.cs), [`AskFilters.cs`](../../backend/Verity.Api/Application/Agent/AskFilters.cs), [`AskRunner.cs`](../../backend/Verity.Api/Application/Agent/AskRunner.cs) |

More: [architecture](architecture.md) and [what a model may see](privacy.md).

## What leaves

A provider gets three things and nothing else: **instructions**, **input** and the **form of the reply** ([`AiPrompt`](../../backend/Verity.Api/Infrastructure/IAiProvider.cs)). Instructions and form are the same for everybody. The gateway takes them by purpose, so no caller can add anything.

**The input has only these fields.** [A test](../../backend/Verity.Api.Tests/AuditTests.cs) compares the tables with the real text. A new field fails it until it stands here with a reason, and the last check before sending refuses it as well.

#### Cleaning suggestions

Prompt [`cleaning-suggestions-2`](../../backend/Verity.Api/Prompts/cleaning-suggestions-2.md)

| Field | Why it is needed | Can only be |
|---|---|---|
| `questions[].id` | So that a reply can name the question | `q1`, `q2` … in Verity's order |
| `questions[].dataset` | Which of the three kinds of files | `customers`, `policies`, `claims` |
| `questions[].field` | Which of Verity's own fields | A field of Verity |
| `questions[].kind` | What is asked | `column`, `value`, `date`, `number`, `id` and the like: a closed list |
| `questions[].several` | If more than one choice is allowed | `true`, or missing |
| `questions[].choices[].choice` | What may be chosen | A place such as `c3`, or one of Verity's formats |
| `questions[].choices[].operation` | What Verity would do then | One of 8 operations |
| `questions[].values[]` | What needs a meaning | What Verity reads: "north west", never the value itself |
| `questions[].means[]` | The allowed meanings | Verity's own categories |
| `facts[].id` | So that a reply can name its evidence | `f1`, `f2` … |
| `facts[].about[]` | What the fact describes | A field, or a place such as `customers.c3` |
| `facts[].says` | The evidence | One of Verity's sentences, without a number of rows |
| `problems[]` | What was wrong with the first reply | One of Verity's fixed sentences |

#### Explanations

Prompt [`explanations-2`](../../backend/Verity.Api/Prompts/explanations-2.md)

| Field | Why it is needed | Can only be |
|---|---|---|
| `facts[].id` | So that a reply can name its facts | `f1`, `f2` … |
| `facts[].kind` | Set aside, changed, failed check or passed | A closed list |
| `facts[].says` | The sentence to reword | Verity's own words, without a number |
| `problems[]` | What was wrong with the first reply | One of Verity's fixed sentences |

#### Ask

Prompt [`ask-agent-3`](../../backend/Verity.Api/Prompts/ask-agent-3.md)

| Field | Why it is needed | Can only be |
|---|---|---|
| `question[].kind` | What sort of term it is | `measure`, `record`, `field`, `group`, `filter`, `rank`, `compare`, `link` |
| `question[].is` | The term | A word from the list for its kind. A limit is only a name such as `a1` or `t2` |
| `replies_left` | So that the model knows if it can still correct | 1 or 2 |
| `problems[]` | Which rule the first plan broke | One of Verity's fixed sentences |

**Every way to a model**

| Way | What is sent | Test |
|---|---|---|
| First request | The fields above | `AuditTests`, `PrivacyTests`, `AskBoundaryTests` |
| Correction, one at most | The same, and `problems`. Never the wrong reply | `Uploads_that_differ_in_a_few_rows_ask_the_same_thing_twice` |
| Asked again by a person | Made anew. Four times for one preparation, 50 for a person and day | `SuggestionTests`, `AiGatewayTests` |
| After a failure, a timeout, or when the person leaves | Nothing | `AiGatewayTests` |
| Saved suggestions, earlier questions, a conversation | Nothing. They are never read for a request | `AskBoundaryTests` |
| The website, the workers, a background job | Nothing. None of them has a way to a model | `AiGatewayTests`, `test_prepare_engine.py` |

One old way isn't in the product: [`check_setup.py`](../../scripts/check_setup.py) can send one fixed sentence to Gemini or Ollama, if somebody sets a key and starts it by hand. The API, the website and the workers don't use it.

## What stays

**These must never be in a request, a log, an error or the record of a call:**

- rows, values, column names and file names of an upload
- counts, also rounded, as a share or as an order
- codes, ids, names, contact details, dates and amounts
- the words of a question, and its limits: region, gender, age, type, status, period, amount, number of groups
- results of any query, and anything worked out from them
- a model's earlier reply, a person's answers, comments and decisions
- the id of a person, a batch or a file, and every key

An adapter gets none of them, so it can't leak them. It must not ask for more either.

## The gateway

**These hold today and must still hold with a provider:**

1. **One door.** Only [`AiGateway`](../../backend/Verity.Api/Application/AiGateway.cs) may use an `IAiProvider`.
2. **Off by default.** Anything but `AI_ENABLED=true` means off. If it is on without a provider, the page says that AI isn't available.
3. **Only checked input.** It can't be made from a text. The exact finished text is checked again, and for Ask also whose question it is.
4. **No record, no call.** Person, purpose, provider, model, prompt version, times and outcome. Never contents.
5. **Limits:** 20,000 characters, 20 seconds, one correction, 50 calls for each person and day. The database counts, one at a time.
6. **Strict replies.** Unknown, missing, repeated or null fields are refused.
7. **Errors** are logged as a kind, never with their text.
8. **No model decides.** It can't approve, reject, load, send or change anything. The workers check a suggestion again and run only their 14 operations.

## What an adapter must do

**Not built.** Nothing in this section exists yet.

### The two providers

The models are candidates, not choices. The [benchmark plan](benchmark-plan.md#candidates) has the reasons.

| Task | First | If it fails | Always there |
|---|---|---|---|
| Data preparation | Gemma 4 26B A4B, Cloudflare Workers AI | GPT-OSS 120B, Groq | V2's rules and questions |
| Ask | GLM-4.7-Flash, Cloudflare Workers AI | GPT-OSS 120B, Groq | V2's Ask |

Qwen 3.8 27B on Groq is only for experiments, and takes no part in this.

### The class

- Implements `IAiProvider`: a name, the provider's exact model name, and one call.
- Sends the three parts as they are. It adds no user id, batch id, file name, tracking field or note.
- Uses one fixed address, over HTTPS, and follows no redirect. No streaming, no tools, no search, no stored conversation.
- Asks for JSON in the given form, but doesn't rely on it. Verity's own check decides.
- **Repeats nothing by itself.** The library's retries are switched off.
- Doesn't log a body, a header or an address. `HttpClient` logs addresses unless that is switched off, and an account number can be part of one.
- Turns every failure into a kind: refused key, busy, used up, timeout, not reachable, refused for safety, cut off.

### Settings for each model

Temperature, output limit (3,000 tokens for cleaning, 1,500 for Ask, reasoning included), level of reasoning and time limit. They stand in one place in the code, and each is part of what gets tested. A changed setting is a changed model.

### First and second model

- The gateway takes one provider for everything today. It has to choose by purpose, and still be the only door.
- The second model gets **the same checked input** and passes the same checks. One change, never back.
- **No second model** after a refusal for privacy, permission, a limit, the size, a refused key or safety. The full list is in [failure tests F1 to F24](benchmark-plan.md#failure-tests).
- A page never hides which model answered, and a switch is visible in the record.

### Time, repeats and pauses

- At most 3 calls for a cleaning request and 3 for a question.
- 20 seconds for a call today. The simulation uses 50 seconds for a cleaning request with two providers. That is a proposal.
- After three failures in 5 minutes a provider is skipped for 10 minutes. Then one call tries it again.

### One allowance for everybody

- **Cloudflare and Groq each count a whole account,** not a person. On Groq, both agents take from the same one.
- So one count for each provider and day is needed, for all people together, checked in the database before a call. This probably needs a database change.
- It counts requests and reserves tokens before a call. When it is used up, V2's way takes over, and no plan with costs may ever start.
- The daily limit for each person stays.

### Keys

- Only in the host's settings, read by the API at its start. Never in the website, the workers, `.env` of the repository, a log, a chat or Git.
- One key for each provider and place, with as few rights as possible, and a way to replace it.
- The [secret scan](../../scripts/secret_scan.sh) has to learn the new names.

### It is done when

1. All present tests pass unchanged, with the adapter registered and AI off.
2. A stand-in server on the same computer shows that the request has exactly the three parts, and nothing else in body, headers or address.
3. No log has the input, the reply, the key or the address, also after an error and with detailed logging.
4. A timeout, a cut-off reply, 401, 403, 429, 500, a redirect and wrong JSON each end as planned, without a hidden repeat.
5. Every failure test F1 to F24 passes against the real gateway, not only in the simulation.
6. Many people at once can't pass the shared allowance.
7. Without a key, or with AI off, no connection is opened.
8. It can be removed again without a change to V2's way.

## Test with invented data

**Needs level C.** The [benchmark plan](benchmark-plan.md) is approved, and its harness exists.

1. Freeze prompts, cases and settings, with their SHA-256.
2. A few trial calls, to see the true limits of each account.
3. Every case in all its runs: 60 planned replies for cleaning and 90 for Ask, for each model.
4. The [pass marks](benchmark-plan.md#pass-marks) as they are. Security has no margin.
5. New cases from somebody who didn't write the rules.
6. The owner reads what code can't judge, and chooses or refuses.

What fake replies show is about Verity. It says nothing about a real model.

## Decisions

**Only the owner can make these.** The [review](provider-data-boundary-review.md#11-what-only-the-owner-can-decide) has the options and sources.

| Decision | Until then |
|---|---|
| May Verity's sentences about a file go to a provider? May the terms of a question? Each apart | Nothing leaves |
| Which providers, after their terms are read again on that day | None |
| How are people told, and when are they asked for a yes | They aren't asked, so AI stays off |
| Is it acceptable that a free account can't choose the country | No |
| How long are records and saved replies kept | No rule |
| Is $0 still the limit | Yes |

The page already says before each request what leaves. It doesn't name a company yet, because there is none, and it doesn't save a yes.

## Before a release

- Levels C and D were each allowed, and the models passed.
- The five database changes of V3 were rehearsed on a copy, and a backup exists. They refuse every database without the mark for throwaway ones. `supabase db push` is never run from `v3-dev`.
- `VERITY_ALLOW_HOSTED=yes` is set only in the host, only at the release. Never on a developer's computer.
- The API goes first, then the website. AI stays off until V2's features were checked.
- The owner can see calls, failures and what is left of each allowance.
- The batches on hold, the test batch and the waiting emails stay as they are.

The whole list: [Is V3 ready?](release-readiness.md)

## Known limits

- **A personal column with a harmless name can still give something away:** initials such as `SW` under `Region` are read as "south west".
- **No complete detection** of names, medical codes or anything else. What isn't recognised is kept back, but something can be recognised wrongly.
- **What is open still says something:** which questions a file raises, and whether at least half of a column fits. Between two uploads such a sentence can appear or disappear.
- **The shape of a question leaves,** and so do its time and length.
- **Exact numbers about small groups stay visible to the person** whose data it is. That was decided so.
- **It costs some help.** Codes with digits, unlisted places, other languages and uncertain limits get no AI. The [counts](privacy.md#results) are on the privacy page.
- **An unexpected error in the API is logged in full,** as in V2, except in Ask and around AI. A database error can repeat a value there. It stays in the host's log and never goes to a model.
- **The rules and nearly all tests have the same author.**
