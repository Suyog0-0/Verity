# V3: ready for a provider?

> [!IMPORTANT]
> **AI is off, and the running API is connected to no provider.** The owner allowed one thing on 29 December 2026: the [first pilot](#the-first-pilot), with invented data, Cloudflare only and 18 requests at most. It ran on 30 December and [stopped at its first case](#result-of-the-first-run), after 2 requests. The same case was [asked once more](#k6-once-more) that day, and then [with clearer instructions](#k6-with-the-clearer-instructions). No reply could be used. On 31 December the owner allowed [one request for each case](#both-models-on-31-december-2026), and **both models failed**. Two [adapters](#the-adapters) are written. This page says what may reach a model, what must stay here, and what has to be true before each next step. It describes `v3-dev` on 31 December 2026.
>
> **Three kinds of statements:** *What leaves*, *What stays*, *The gateway* and *The adapters* describe what is **built** and tested, unless they say otherwise. What people are told, and everything about accounts and keys, is a **proposal**. What nobody could check is marked **UNKNOWN**.

[Where we are](#where-we-are) · [How each agent works](#how-each-agent-works) · [What leaves](#what-leaves) · [What stays](#what-stays) · [Three permissions](#three-permissions) · [The providers](#the-providers) · [The gateway](#the-gateway) · [The adapters](#the-adapters) · [The first pilot](#the-first-pilot) · [Test with invented data](#test-with-invented-data) · [Decisions](#decisions) · [Order of work](#order-of-work) · [Before a release](#before-a-release) · [Known limits](#known-limits)

## Where we are

A later level always needs a yes of its own. Reaching A or B never allows C or D.

| Level | Means | State |
|---|---|---|
| **A** Privacy work done | What leaves is a closed list, checked twice and tested | Built and tested |
| **B** Adapters written | The classes for both providers and the routing exist, and were tested without calling one | Built and tested. The running API uses neither |
| **C** Calls with invented data | A real model may be asked, with invented data only | **Only the [first pilot](#the-first-pilot),** at Cloudflare. It [has ended](#result-of-the-first-run). Every further request, and Groq, needs a new yes |
| **D** Real data | A summary of real files, or a real question, may go to a provider | **Not allowed.** More decisions, and everything in [Before a release](#before-a-release) |

Passing tests don't make data anonymous, and say nothing about how good a model is. Gemma was sent seven requests about one invented case, and GLM eight about eight. [Neither passed](#both-models-on-31-december-2026). The benchmark hasn't begun. So [M2, M5 and M6](roadmap.md#milestones) stay open.

## How each agent works

**Both share one gateway and nothing else.** No file reaches Ask, and no result of Ask reaches the cleaning. Each has its own prompt, its own input and its own check.

| | Data preparation | Ask |
|---|---|---|
| Starts | A person presses a button on their own batch | A person presses "Ask AI" on their own question |
| What is read | Measurements, questions and saved results, only of this batch | The question. No database at all |
| What is made of it | Sentences that Verity writes | Terms from a closed list |
| The model returns | Suggested answers, or the same facts in other words | A recipe from a short list, which Verity turns into typed queries |
| Verity checks | Every id, choice, meaning, word and piece of evidence | Every query, name and conclusion |
| If it is wrong | For columns no correction, otherwise one. Then V2's way without AI | No correction. Then no answer |
| Then | A person uses a suggestion or doesn't. The [three human decisions](../versions.md#v2-deterministic-platform) follow as in V2 | Verity adds the limits, runs the queries as this person, and writes the answer |
| Code | [`DataSummary.cs`](../../backend/Verity.Api/Application/DataSummary.cs), [`Columns.cs`](../../backend/Verity.Api/Application/Columns.cs), [`Explanations.cs`](../../backend/Verity.Api/Application/Explanations.cs) | [`AskOutline.cs`](../../backend/Verity.Api/Application/Agent/AskOutline.cs), [`AskFilters.cs`](../../backend/Verity.Api/Application/Agent/AskFilters.cs), [`AskRecipe.cs`](../../backend/Verity.Api/Application/Agent/AskRecipe.cs), [`AskRunner.cs`](../../backend/Verity.Api/Application/Agent/AskRunner.cs) |

More: [architecture](architecture.md) and [what a model may see](privacy.md).

## What leaves

A provider gets three things and nothing else: **instructions**, **input** and the **form of the reply** ([`AiPrompt`](../../backend/Verity.Api/Infrastructure/IAiProvider.cs)). Instructions and form are the same for everybody. The gateway takes them by purpose, so no caller can add anything.

**The input has only these fields.** [A test](../../backend/Verity.Api.Tests/AuditTests.cs) compares the tables with the real text. A new field fails it until it stands here with a reason, and the last check before sending refuses it as well.

**All of them would be sent, and Verity writes every one.** No field copies what a person typed or a file contains. It can be the same word, though: "Eastern" in a file leaves as "eastern", because that is a word Verity knows. "Made from" says what Verity read here to choose its words, and that is also what somebody could learn from them.

#### Cleaning suggestions

Prompt [`cleaning-suggestions-4`](../../backend/Verity.Api/Prompts/cleaning-suggestions-4.md), for questions about dates, numbers, ids and values. If every open question is about a column, the [next prompt](#columns) is used instead.

| Field | Why it is needed | Can only be | Made from | What it can tell |
|---|---|---|---|---|
| `questions[].id` | So that a reply can name the question | `q1`, `q2` … in Verity's order | Counted by Verity | How many questions are open |
| `questions[].dataset` | Which of the three kinds of files | `customers`, `policies`, `claims` | The open question, in the database | Which files were uploaded |
| `questions[].field` | Which of Verity's own fields | A field of Verity | The open question | Which field the file writes in an unusual way |
| `questions[].kind` | What is asked | `column`, `values`, `date`, `number` or `id` | The open question | The same |
| `questions[].several` | If more than one choice is allowed | `true`, or missing | The open question | That a column mixes ways of writing |
| `questions[].choices[].choice` | What may be chosen | A place such as `c3`, or one of Verity's formats | **The file:** which columns or formats fit | Where a column stands, so that a file has at least that many, or how it writes dates |
| `questions[].choices[].operation` | What Verity would do then | One of 8 operations | The choice | Nothing more |
| `questions[].values[]` | What needs a meaning | What Verity reads: "north west" for `NW`. Only words from a closed list | **The file:** values in 5 rows or more | That such a value is in the file |
| `questions[].means[]` | The allowed meanings | Verity's own categories | The field | Nothing |
| `facts[].id` | So that a reply can name its evidence | `f1`, `f2` … | Counted by Verity | How many facts there are |
| `facts[].about[]` | What the fact describes | A field, or a place such as `customers.c3` | **The file:** its columns | The same as a choice |
| `facts[].says` | The evidence | One of Verity's sentences, without a number of rows | **The file:** its column names and measurements | What a column is about, and if at least half of it fits |
| `problems[]` | What was wrong with the first reply | One of Verity's fixed sentences. Often with a place in that reply, such as `answers[0]` | The model's first reply | Where that reply was wrong |

An invented example, shortened. The file's column is called `Sales territory`, and its values are `NW` and `Eastern`:

```json
{"questions":[{"id":"q1","dataset":"customers","field":"region","kind":"values","values":["eastern","north west"],"means":["North","South","East","West","Central"]}],"facts":[{"id":"f1","about":["customers.region"],"says":"Verity reads values here as \"eastern\""}]}
```

#### Columns

Prompt [`cleaning-columns-2`](../../backend/Verity.Api/Prompts/cleaning-columns-2.md), since 31 December 2026. It holds the same facts as the one above in a shorter layout, and nothing new. There is no correction, so nothing about a reply is ever sent.

| Field | Why it is needed | Can only be | Made from | What it can tell |
|---|---|---|---|---|
| `[].dataset` | Which of the three kinds of files | `customers`, `policies`, `claims` | The open question | Which files were uploaded |
| `[].columns.c3[]` | What each column holds. The name is a place such as `c3` | One of Verity's sentences, without a number of rows | **The file:** its column names and measurements | What a column is about, and if at least half of it fits |
| `[].questions.q1.field` | Which of Verity's own fields is looked for. The name is `q1`, `q2` … | A field of Verity | The open question | Which field the file writes in an unusual way |
| `[].questions.q1.choices[]` | Which columns may be chosen | A place such as `c3` | **The file:** which columns fit | Where a column stands |

#### Explanations

Prompt [`explanations-2`](../../backend/Verity.Api/Prompts/explanations-2.md)

| Field | Why it is needed | Can only be | Made from | What it can tell |
|---|---|---|---|---|
| `facts[].id` | So that a reply can name its facts | `f1`, `f2` … | Counted by Verity | How many kinds of facts there are |
| `facts[].kind` | Set aside, changed, failed check or passed | A closed list | The saved result of the cleaning, in the database | What happened to some rows |
| `facts[].says` | The sentence to reword | Verity's own words, without a number | The saved result, and in which columns it was found | Which column had which problem. A problem in fewer than 5 rows isn't sent |
| `problems[]` | What was wrong with the first reply | One of Verity's fixed sentences | The model's first reply | Which rule that reply broke |

An invented example. The person sees "8 rows in customers (region)". The model gets:

```json
{"facts":[{"id":"f1","kind":"check_failed","says":"Some rows in customers (region) were found by a check that didn’t pass: a required value is missing. Only the original record can say it. Add it to the file. Then revise the batch and upload it again."}]}
```

#### Ask

Prompt [`ask-recipe-2`](../../backend/Verity.Api/Prompts/ask-recipe-2.md), since 31 December 2026. It sends only `question`. The last two fields belong to the older prompt [`ask-agent-4`](../../backend/Verity.Api/Prompts/ask-agent-4.md), which only tests can switch to.

| Field | Why it is needed | Can only be | Made from | What it can tell |
|---|---|---|---|---|
| `question[].kind` | What sort of term it is | `measure`, `record`, `field`, `group`, `filter`, `rank`, `compare`, `link` | **The question,** read by Verity's rules | How the question is built |
| `question[].is` | The term | A word from the list for its kind. A limit is only a name such as `a1` or `t2` | **The question** | What the person wants to know about, and sometimes that a limit exists. Never which one |
| `replies_left` | So that the model knows if it can still correct | 1 or 2 | Counted by Verity | If this is the correction |
| `problems[]` | What was wrong with the first reply | One of Verity's fixed sentences | The model's first plan | Which rule that plan broke |

Invented examples:

| The person asks | What leaves |
|---|---|
| Compare claims in 2024 and 2025 | `{"question":[{"kind":"compare","is":"compare"},{"kind":"record","is":"claims"},{"kind":"filter","is":"t1"},{"kind":"link","is":"and"},{"kind":"filter","is":"t2"}]}` |
| What is the average premium in the North for women over 70? | `{"question":[{"kind":"measure","is":"average"},{"kind":"field","is":"premium"}]}`. Region, gender and age aren't even mentioned |
| How many rejected claims has Rosalind Fairweather? | Nothing. The question is refused here |

**Every way to a model**

| Way | What is sent | Test |
|---|---|---|
| First request | The fields above | `AuditTests`, `PrivacyTests`, `AskBoundaryTests` |
| Second model, once | Exactly the first request again | `ProviderTests` |
| Correction, one at most, and none for columns or Ask | The same, and `problems`. Never the wrong reply | `Uploads_that_differ_in_a_few_rows_ask_the_same_thing_twice` |
| Asked again by a person | Made anew. Four times for one preparation, 50 for a person and day | `SuggestionTests`, `AiGatewayTests` |
| When the person leaves, after a rejected key or a refusal | Nothing | `AiGatewayTests` |
| Saved suggestions, earlier questions, a conversation | Nothing. They are never read for a request | `AskBoundaryTests` |
| The website, the workers, a background job | Nothing. None of them has a way to a model | `AiGatewayTests`, `test_prepare_engine.py` |

One old way isn't in the product: [`check_setup.py`](../../scripts/check_setup.py) can send one fixed sentence to Gemini or Ollama, if somebody sets a key and starts it by hand. The API, the website and the workers don't use it.

### What a call shows besides its text

No filter can remove these. A provider sees them with every call, and always keeps some of them as [operating data](#the-providers).

| | What it can tell | What limits it |
|---|---|---|
| **Length** | A provider reads the text anyway. Somebody who only watches the encrypted line sees the size, and that is nearly as good as the text: the 30 benchmark questions that may leave give 29 texts with 26 lengths | The text itself is harmless. Lengths aren't evened out |
| **Time** | When somebody works. Cleaning comes soon after an upload, an explanation soon after a result | Nothing. A person starts every call |
| **Correction** | Two calls that begin alike, seconds apart, belong together. The first reply was wrong | One at most |
| **Repeats** | The same file or question gives the same text, so a provider can see that it came again. A changed file can switch a sentence on or off | 4 tries for one preparation, 50 calls for a person and day |
| **Who** | One account and Verity's server, for everybody. No person, batch or address of a visitor. With very few users that hides little | The adapters add no id, and a test looks for one |
| **Second provider** | A second company gets the same text | One change at most. Each provider needs its own yes. The code can't leave out one of the two yet |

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

## Three permissions

**Three separate decisions, and each of them for each provider.** A yes to one says nothing about the others. All three are **no** today.

| | 1 Cleaning suggestions | 2 Ask | 3 Explanations |
|---|---|---|---|
| **May leave** | The [cleaning fields](#cleaning-suggestions) | The [Ask fields](#ask) | The [explanation fields](#explanations) |
| **Stays here** | Rows, values, column names, counts, codes | The question, its limits, every result | Counts, values, the person's answers, rare problems |
| **What it could bring** | Fewer questions to answer by hand. A perfect model could settle 28 of 32 columns and 34 of 38 values in the [tests](privacy.md#results) | Questions that need several queries, which V2 can't answer | Nicer sentences, nothing new |
| **What remains** | A personal column with a harmless name, such as initials under `Region`, can be read as "south west" and sent | What people ask about, in which form and when | Which columns of a file are in a bad state |
| **Without AI** | V2's rules and questions, complete | V2's Ask, for everything its rules can read | The same facts, complete, from Verity |
| **Model** | [Two candidates](#the-two-providers) | [Two candidates](#the-two-providers) | **None, and no test for one** |
| **Suggestion** | Allow for invented data first | Allow for invented data first | **Leave it off.** The least use, no model, no benchmark |

**What people should be told before they press the button.** Two drafts, for the owner to change or approve. Nothing of this is on the website. Compared on 31 December 2026 with the exact text that Verity would send, and with Cloudflare's pages of that day. The older drafts didn't say that the meaning of common values is sent, that programs may scan the text, or what Verity keeps. Each stands directly above its button, not behind a link.

**Draft for data preparation**

> **Suggestions from AI (optional)**
>
> If you press the button, Verity asks an AI model at **Cloudflare** to suggest answers to the open questions about your files.
>
> - **What is sent:** sentences that Verity writes about your files, such as “the name of c3 is about region”, how dates and numbers are written, and the answers you can choose from. **Also what common values mean,** such as “south west” for `SW`. A plain word such as “Eastern” is sent as that word. If a reply breaks a rule, Verity asks again and says which rule, in its own words.
> - **What stays in Verity:** your files, their rows, your column names as you wrote them, names, ids, dates, amounts, and all counts.
> - **What could still show:** a hint of something personal, for example if people's initials stand in a column called “Region”. No filter finds everything.
> - **At Cloudflare:** it says that it doesn't keep these texts after the reply or train models on them, except where security or the law needs it. Programs of Cloudflare or of the model's maker may scan them for abuse. It does keep technical data, such as the account, the model, the time and the size of a request. Verity doesn't know in which country it is processed.
> - **What Verity keeps:** who asked, when, which model, and how long it took. Also the suggestions and their reasons, with the plan. There is no date yet on which this is deleted.
> - **Taking it back:** at any time, under Activity. Then nothing more is sent. What was sent before can't be called back.
>
> Nothing is answered until you use a suggestion. You can also answer every question yourself, without AI.
>
> **[Ask AI for suggestions]**

**Draft for Ask**

> **Ask AI (optional)**
>
> Verity's own rules can't answer this question. If you press the button, Verity asks an AI model at **Cloudflare** which calculations are needed.
>
> - **What is sent:** a list of fixed terms, such as “average, premium, customers”. If a reply breaks a rule, Verity asks again and says which rule, in its own words.
> - **What stays in Verity:** your words, your limits (such as a region, an age or a year), your data and every result. Verity does the calculations itself.
> - **What it can still tell:** what kind of question somebody asks, and when.
> - **At Cloudflare:** it says that it doesn't keep these texts after the reply or train models on them, except where security or the law needs it. Programs of Cloudflare or of the model's maker may scan them for abuse. It does keep technical data, such as the account, the model, the time and the size of a request. Verity doesn't know in which country it is processed.
> - **What Verity keeps:** who asked, when, which model, and how long it took. Not the text that was sent. There is no date yet on which this is deleted.
> - **Taking it back:** at any time, under Activity. Then nothing more is sent. What was sent before can't be called back.
>
> You can also ask in another way, without AI.
>
> **[Ask AI]**

- **If Groq may be asked as well,** both need one more line: "If Cloudflare doesn't answer, the same text goes to **Groq**. It doesn't normally keep it, but may do so for up to 30 days to solve errors or look into abuse." The last part goes away once [zero retention](#the-providers) is on, and not before.
- **Read again before anybody approves.** Cloudflare's [new agreement](https://www.cloudflare.com/terms-update/) starts on 15 January 2027 and names prompts and replies as the customer's content. Its [page about data](https://developers.cloudflare.com/workers-ai/platform/data-usage/) can change at any time.
- **How long Verity keeps its own records isn't decided.** Nothing deletes them today: see [finding 11](provider-data-boundary-review.md#10-findings-most-important-first).
- **Explanations** need no text, because they have no model.
- **Asking for a yes, built on 30 December 2026:** a person reads the text and presses "Allow this", once for each use, provider and model. Verity [saves it and checks it before every call](architecture.md#a-persons-yes). It can be taken back at any time. Nothing is ticked in advance. **The texts above aren't in the database,** because they are drafts. Until the owner approves them, nobody can allow anything, and nothing can be sent. If one yes is enough for real data is [decision 7](#decisions).
- **The pilot has its own text,** because only the owner starts it and no page is involved:

**What the request to Groq says before it starts**

> This sends invented data to **Groq**, to one model: GPT-OSS 120B, for data preparation. It is one request, and no second one follows.
> Sent: sentences that Verity writes about an invented file, and the answers to choose from. Also Verity's instructions, the form of the reply and the settings.
> Stays in Verity: rows, values and column names as written, file names, counts and every result.
> What could still show: an ordinary word can be the same as a value in a file. That is accepted for this invented file only.
> Groq is in the United States, and sees the account, the time, the sizes and the internet address of this computer.
> Groq says that it doesn't normally keep the texts, but may do so for up to 30 days to solve errors or look into abuse. Zero retention, which the owner switches on in the account, ends that. Groq always keeps technical data without the texts.
> This is optional. Verity works without it.

**What the pilot says before it starts**

> This sends invented data to **Cloudflare Workers AI**, to one model: Gemma 4 26B for data preparation, or GLM-4.7-Flash for Ask.
> Sent, for data preparation: sentences that Verity writes about invented files, and the answers to choose from. For Ask: a list of fixed terms. Also Verity's instructions, the form of the reply and the settings.
> Stays in Verity: rows, values and column names as written, file names, counts, the words and limits of a question, and every result.
> What could still show: an ordinary word can be the same as a value in a file. That is accepted for these invented files only.
> Cloudflare chooses the country, and sees the account, the time, the sizes and the internet address of this computer.
> Cloudflare says that it doesn't keep the texts after the reply or train models on them. It keeps technical data, and has exceptions for security and the law.
> This is optional. Verity works without it.

**What the product can't do yet:**

- **Each use has [a switch of its own](#switches),** off by default. That is for the owner of the site. It asks no person.
- **Cleaning and Ask say what leaves, but name no company,** because there is none. Explanations have no button for an AI any more, because they stay without a model.
- **Nobody can say yes yet,** because no approved text exists. [Asking and saving](architecture.md#a-persons-yes) are built.

## The providers

**Read on the official pages on 29 December 2026,** without an account. They are candidates for a test, not choices. Pages change, so read them again on the day of a decision.

| | Cloudflare Workers AI | Groq, free plan |
|---|---|---|
| **Models** | `@cf/google/gemma-4-26b-a4b-it` for cleaning, `@cf/zai-org/glm-4.7-flash` for Ask. Neither is on the list of models that need a paid plan [C9] | `openai/gpt-oss-120b`, second for both. Listed for production, not as a preview [G9] |
| **From Nepal** | **UNKNOWN.** No list of countries found. The terms exclude people and countries under sanctions [C10] | **UNKNOWN.** No list either, and sanctions count here too [G3]. People must be 18 or older [G3] |
| **Card** | Not needed to start, says the product page [C16] | **UNKNOWN** for signing up. A payment method is asked for when changing to the paid Developer plan [G8] |
| **A day** | 10,000 neurons for all models together [C9] | 100 requests and 200,000 tokens, for the whole organization [G7] |
| **A minute** | 300 requests for text models [C12] | 10 requests and 8,000 tokens [G7] |
| **At the same time** | **UNKNOWN.** No number given. A busy model answers with code 3040 [C13] | **UNKNOWN.** No number given |
| **New day** | 00:00 UTC [C9] | **UNKNOWN.** Each reply says how long until the reset [G7] |
| **Used up** | Error 429, code 3036, no bill on the free plan [C9] [C13] | Error 429 with `retry-after` [G7] |
| **Do failed calls count?** | **UNKNOWN** | **UNKNOWN** for the limits. Server errors aren't charged [G13], which is about money |
| **Text in and out** | Gemma 256,000 tokens, GLM 131,072, both together [C2] [C3] | 131,072, of which 65,536 out [G11] |
| **JSON in a given form** | Both models kept to the form on [31 December](#both-models-on-31-december-2026). Earlier replies of Gemma didn't always. Both model pages describe the setting in the shape Verity sends [C2] [C3], but neither model is on the list for "JSON Mode", and a fit is never promised [C14] | Yes, with a strict mode for this model [G12] |
| **Reasoning** | **On, unless a request says otherwise** [C2] [C3]. Verity's request switches it off, which worked for both | Low, as Verity asks for |
| **Size in the reply** | Tokens in, out and together. **No neurons** [C2] [C3]. Neurons are on the account's own page [C9] | Tokens in, out and together [G14] |
| **Keeps texts** | No, except for features that store and for legal duties [C1] | Not by default, but up to 30 days to solve errors or look into abuse [G1]. The trust page says it more broadly: may be stored 30 days [G2] |
| **Zero retention** | Stated for the service and on both model pages [C1] [C2] [C3] | **A setting the owner must switch on.** For "all customers" [G1] [G2], but the contract says "eligible" ones [G3] |
| **Trains on it** | No [C1] | No, also in the contract [G3] |
| **Who looks** | Programs may scan for abuse [C4]. People: **UNKNOWN** | May look into abuse and check the rules. Zero retention prevents that, says the contract [G3] |
| **Always kept** | Account, model, time, sizes, tokens or neurons, duration, source, errors [C1]. For how long: **UNKNOWN** | Usage data without texts [G1] |
| **For a while in memory** | Automatic for some models. For these two, and for how long: **UNKNOWN** [C5] | Automatic, gone after 2 hours without use, also with zero retention [G2] [G4] |
| **Where** | Can't be limited to a region [C6]. CoreWeave (US) and Nebius (England) also run it [C7] | US, Australia, Canada, Finland or Saudi Arabia. Only enterprise customers can choose [G2]. Kept texts are in the US [G1] |
| **Contract about data** | Data processing agreement, also for this service [C4] [C8] | Data processing agreement [G6]. It doesn't cover previews such as Qwen [G3] |
| **Rules for insurance** | Allowed. Whoever supports decisions about people must judge the risks and keep a human in charge [C17] | No automated decisions with a serious effect on people without human supervision [G10] |

**What follows from it:**

- **Groq's free limits are clear.** The page has two tabs, and the numbers above are on the one for the free plan, although the sentence above them speaks of the paid one. Text that a program reads from it can mix them up. The [review](provider-data-boundary-review.md#7-the-providers) still doubted them.
- **Both rules about insurance need Verity's three human decisions.** They stay.
- **Cloudflare forbids adversarial tests of models** without its written approval [C17]. The benchmark has cases with orders hidden in a file. S1 to S6 end inside Verity, and a [test](../../backend/Verity.Api.Tests/Benchmark/PilotTests.cs) shows it. **K3 and K4 are different:** the hidden orders stay here, but Verity's sentences about the rest of that file would leave. So they aren't in the [pilot](#the-first-pilot). Before the whole benchmark, ask Cloudflare or leave them out. Without them the marks for cleaning can't be reached as they are written, so that would be the owner's decision too.
- **Groq has no such sentence,** but forbids getting around its safeguards and searching for weak points by program [G10].
- **Cloudflare's contract changes on 15 January 2027** [C18]. A free account can still be closed at any time without notice, and a payment method is still needed only for paid services. Results of a benchmark may be published if others can repeat it.
- **Cloudflare wants people to be told** that they use AI, and a lawful reason for personal data [C17].
- **Not used:** Cloudflare's product "AI Gateway". It can store whole texts [C4].

**Does it stay at $0?** Yes, as long as no account has a payment method. Then the end of a free limit is an error, not a bill. These are estimates with 3.5 characters for a token, not measurements:

| | One call, longest | Cloudflare, stop at 8,000 neurons | Groq, stop at 160,000 tokens |
|---|---|---|---|
| Cleaning | 3,420 tokens in, 3,000 out | 113 neurons, **70 calls a day** | 6,420 tokens, **24 calls a day**, 1 a minute |
| Ask | 3,990 tokens in, 1,500 out | 77 neurons, **104 calls a day** | 5,490 tokens, **29 calls a day**, 1 a minute |
| The same if no reply says its size | About 195 neurons for cleaning, 135 for Ask | **41 and 59 calls a day** | 15,500 and 16,000 tokens, **10 calls a day** each |

Each number is for one use alone. **Both uses share both limits,** and all people share them too. So this is enough for a test and a few users, not for many.

**Groq's paid plan isn't needed for a test.** For comparison, read on 31 December 2026: $0.33 for a million tokens in and $0.71 for a million out, so about a third of a cent for the longest cleaning call.

**Pages**

| | Cloudflare | | Groq |
|---|---|---|---|
| C1 | [Data usage](https://developers.cloudflare.com/workers-ai/platform/data-usage/) | G1 | [Your data](https://console.groq.com/docs/your-data) |
| C2 | [Gemma 4 26B](https://developers.cloudflare.com/workers-ai/models/gemma-4-26b-a4b-it/) | G2 | [Trust center](https://trust.groq.com/faq) |
| C3 | [GLM-4.7-Flash](https://developers.cloudflare.com/workers-ai/models/glm-4.7-flash/) | G3 | [Services agreement](https://console.groq.com/docs/legal/services-agreement) |
| C4 | [Terms for the developer platform](https://www.cloudflare.com/service-specific-terms-developer-platform/) | G4 | [Prompt caching](https://console.groq.com/docs/prompt-caching) |
| C5 | [Prompt caching](https://developers.cloudflare.com/workers-ai/features/prompt-caching/) | G6 | [Data processing agreement](https://console.groq.com/docs/legal/customer-data-processing-addendum) |
| C6 | [Choosing a region](https://developers.cloudflare.com/data-localization/compatibility/) | G7 | [Rate limits](https://console.groq.com/docs/rate-limits) |
| C7 | [Other companies](https://www.cloudflare.com/gdpr/subprocessors/cloudflare-services/) | G8 | [Billing](https://console.groq.com/docs/billing-faqs) |
| C8 | [Data processing agreement](https://www.cloudflare.com/cloudflare-customer-dpa/) | G9 | [Models](https://console.groq.com/docs/models) |
| C9 | [Prices](https://developers.cloudflare.com/workers-ai/platform/pricing/) | G10 | [Acceptable use](https://console.groq.com/docs/legal/ai-policy) |
| C10 | [Terms](https://www.cloudflare.com/terms/) | G11 | [GPT-OSS 120B](https://console.groq.com/docs/model/openai/gpt-oss-120b) |
| C12 | [Limits](https://developers.cloudflare.com/workers-ai/platform/limits/) | G12 | [Structured outputs](https://console.groq.com/docs/structured-outputs) |
| C13 | [Errors](https://developers.cloudflare.com/workers-ai/platform/errors/) | G13 | [Errors](https://console.groq.com/docs/errors) |
| C14 | [JSON mode](https://developers.cloudflare.com/workers-ai/features/json-mode/) | | |
| C16 | [Product page](https://www.cloudflare.com/products/workers-ai/) | | |
| C17 | [Rules for AI services](https://www.cloudflare.com/service-specific-terms-other-terms/#cloudflare-ai-services-acceptable-use-policy) | G14 | [API reference](https://console.groq.com/docs/api-reference) |
| C18 | [Contract from 15 January 2027](https://www.cloudflare.com/terms-update/) | | |
| C19 | [Address and key](https://developers.cloudflare.com/workers-ai/configuration/open-ai-compatibility/) | | |
| C20 | [Rights of a key](https://developers.cloudflare.com/workers-ai/get-started/rest-api/) | | |
| C21 | [Making a key](https://developers.cloudflare.com/fundamentals/api/get-started/create-token/) | | |
| C22 | Technical description of [Gemma](https://developers.cloudflare.com/workers-ai/models/gemma-4-26b-a4b-it/sync-input.json) and [GLM](https://developers.cloudflare.com/workers-ai/models/glm-4.7-flash/sync-input.json) | | |
| C23 | [Gemma 4 from Google](https://huggingface.co/google/gemma-4-26B-A4B-it), licence [Apache 2.0](https://ai.google.dev/gemma/docs/gemma_4_license) | | |
| C24 | [GLM-4.7-Flash from its maker](https://huggingface.co/zai-org/GLM-4.7-Flash), licence MIT | | |

## The gateway

**These hold today and must still hold with a provider:**

1. **One door.** Only [`AiGateway`](../../backend/Verity.Api/Application/AiGateway.cs) may use an `IAiProvider`.
2. **Off by default,** each use by itself. Anything but `true` in its [switch](#switches) means off. If it is on without a model, the page says that AI isn't available.
3. **Only checked input.** It can't be made from a text. The exact finished text is checked again, and for Ask also whose question it is.
4. **No record, no call.** Person, purpose, provider, model, prompt version, times and outcome. Never contents.
5. **Limits:** 20,000 characters, 20 seconds, one correction, 50 calls for each person and day. The database counts, one at a time.
6. **Strict replies.** Unknown, missing, repeated or null fields are refused.
7. **Errors** are logged as a kind and a place in the code, never with their text. This holds for the whole API.
8. **No model decides.** It can't approve, reject, load, send or change anything. The workers check a suggestion again and run only their 19 operations.

## The adapters

**Built on 29 December 2026 and tested against a stand-in on the same computer.** The running API makes no adapter and has no route to a model. Outside this computer the adapter for Cloudflare takes one [address](#keys), for the two candidates and only with a key. The one for Groq takes its one address, for GPT-OSS 120B and only with a key. No key is in the code.

| | State |
|---|---|
| Adapters, routing, one switch for each use, shared count | **Built** |
| How a provider behaves | **Simulated.** The stand-in answers what a test wrote down, from the providers' pages. Only two real replies exist, [both from Gemma](#result-of-the-first-run) |
| Connection to a provider | **Only for the [first pilot](#the-first-pilot),** which has ended. The running API has none |
| Quality of a model | **Not measured.** M2, M5 and M6 stay open |

### The two providers

The models are candidates, not choices. The [benchmark plan](benchmark-plan.md#candidates) has the reasons. The list stands in [`AiRoutes.cs`](../../backend/Verity.Api/Application/AiRoutes.cs), so no setting can bring in another model, least of all a paid one.

| Task | First | If it fails | Always there |
|---|---|---|---|
| Data preparation | Gemma 4 26B A4B, Cloudflare Workers AI | GPT-OSS 120B, Groq | V2's rules and questions |
| Ask | GLM-4.7-Flash, Cloudflare Workers AI | GPT-OSS 120B, Groq | V2's Ask |
| Explanations | None | None | Verity's own sentences |

**Explanations stay without a model.** The code from M4 that could ask one is still there and tested with a fake. It has no entry in the list, so its switch changes nothing. Qwen 3.8 27B on Groq is only for experiments, and takes no part in this.

### The class

[`ChatProvider.cs`](../../backend/Verity.Api/Infrastructure/ChatProvider.cs) has one class for what both share, and a small one for each provider.

- **It sends** the instructions, the input and the form of the reply as they are, and fixed settings: model, longest reply (3,000 tokens for cleaning, 1,500 for Ask, reasoning included), temperature 0, no streaming, at Cloudflare no reasoning (`"chat_template_kwargs":{"enable_thinking":false}`, in the technical description of both models [C22] and in what their makers publish [C23] [C24]), and at Groq low reasoning that isn't sent back. A changed setting is a changed model.
- **It adds nothing.** The only headers are `Host`, `Content-Type` and `Content-Length`, and at Cloudflare the key. .NET would have added `traceparent`, an id of the person's own request. That is switched off, and a test looks at the real bytes.
- **It asks for JSON in the given form, but doesn't rely on it.** At Groq the strict mode is on, without `maxLength`. At Cloudflare the form is only a wish. The form is rewritten without references, because the strict mode doesn't describe them.
- **It takes exactly one finished reply.** Cut off, empty, two at once, a tool call, a stream, a web page or more than 256 KB: thrown away, never repaired.
- **It repeats nothing,** follows no redirect, uses no proxy, keeps no cookie and logs nothing.
- **Every failure becomes a kind.** The provider's words are dropped, because they could repeat the input.

**Settled for Gemma by [two real replies](#result-of-the-first-run):** it kept to the form, its reasoning stayed off, and each reply had its size.

**What only a real call can still settle:** the same three things for GLM, if GLM takes separate messages (its page shows them, but the technical description there leaves them out), and if the error numbers 3036 and 3040 look like this at this address.

### Switches

| Setting | Turns on |
|---|---|
| `AI_CLEANING_ENABLED` | Cleaning suggestions |
| `AI_ASK_ENABLED` | Ask |
| `AI_EXPLANATIONS_ENABLED` | Nothing, as long as explanations have no model |

Only `true` counts. The old `AI_ENABLED` for all three is gone and does nothing. **A switch isn't a person's consent.** That is [asked and saved separately](architecture.md#a-persons-yes), once the [texts](#three-permissions) are approved.

### Who is asked

One request of a person, in [`AiTalk.cs`](../../backend/Verity.Api/Application/AiTalk.cs):

1. The first model is asked. If its reply breaks a rule, it gets **one** correction.
2. If that fails too, or the first can't answer, the second model is asked **once**, without a correction. Nobody goes back.
3. If that fails, the person gets V2's way, and the page says that AI wasn't available.

So there are **3 calls at most.** Each is recorded and counts towards the person's 50.

- The second model gets **exactly the first request again.** It hears nothing about the first reply. So Ask tells it that two replies are left, although it has one.
- **Proposed, not decided:** no second model after a [wrong answer](architecture.md#when-a-second-model-may-stand-in).
- **No second model** after a rejected key, a refusal for safety, a request the provider doesn't accept, a failed privacy check, the person's own limit, or when the person leaves.
- A call takes 20 seconds at most, a question 30, cleaning 48. **With less than 8 seconds left, no further call begins.**
- After three failures in 5 minutes a provider rests for 10. Then [one call tries it again](#one-allowance-for-everybody).
- **A model still gets no SQL, no way to write, start a worker, approve or change a privacy setting.** An adapter returns a text, and Verity's checks decide what it is worth.

### One allowance for everybody

**Cloudflare and Groq each count a whole account,** not a person. So does Verity, in the database ([count](../../supabase/migrations/20270103090000_ai_quota.sql), [limits and pauses](../../supabase/migrations/20270104090000_ai_quota_limits.sql)). Both Cloudflare models take from one count. At Groq, cleaning and Ask take from one count too.

| Question | Answer |
|---|---|
| Restart of the API | The count, the pauses and a rejected key stay |
| Several copies of the API | They share all of it. They need the same name and numbers in their settings |
| Many people at once | They take turns at one row for each account, so together they can't pass a limit |
| Database can't be reached, or the count fails | **No call.** There is no second count in memory |
| Person's own 50 calls a day | Counted apart, and checked first. A refusal by one takes nothing from the other |

**One call, step by step:**

1. The switch, the settings and the privacy check.
2. In one transaction: the record of the call, and room for it. If one of them fails, neither is saved.
3. The provider is asked.
4. In one transaction: the end of the call, the size it reports in place of the reservation, and what the call says about the provider's health.

**How much room a call takes:**

- **For the day, the most it could use.** A token stands for one byte of text or more, so a text can't have more tokens than bytes. To that come 500 tokens for what a provider may add, and the longest reply.
- **For the minute, the likely size,** with 3.5 characters for a token. The largest would never fit into Groq's 7,000 tokens a minute. Passing this limit costs an error 429, not money.
- **If a provider reports more than the most,** Verity's sum for it is wrong. The use is counted in full, and the account stops until the owner has looked. At worst, the calls that were already on their way come on top.
- **Nothing is given back on a guess.** After a timeout, an error, a lost connection, a stop of the API, or a size that is missing or can't be true, the whole reservation stays. The provider may have done the work.
- **Each request counts once,** by its id, and ends once. A correction and the second model are requests of their own, and are counted.
- **It holds no person, text or key:** the account's name, the call's id, times, sizes and the state below. A use is kept for 31 days.

**When a provider isn't asked:**

| What happened | How long, for every copy | How it opens again |
|---|---|---|
| No room for the day or the minute | Until enough of it is older than the length in the settings | By itself |
| 429 with `retry-after` | As long as it says, a day at most. Without a number, a minute | By itself |
| "Used up" at Cloudflare | Until 00:00 UTC, as its page says | By itself |
| Three failures in 5 minutes: too slow, not reachable, a server error, busy, or 429 | 10 minutes | **One** call tries it, and the others wait for what it finds. If it fails, the pause lasts twice as long, up to a day |
| Rejected key (401, 403) | **Until the owner has looked** | By hand, below. Not by a restart and not by a new key |
| More used than reserved | **Until the owner has looked** | By hand, below |
| A setting is missing or makes no sense | Until it is repaired | With a restart of the API |
| Another account name in the settings | Until it is the old one again, or the owner renames it | By hand, below |

Nobody waits in a line and nothing repeats by itself: a try is always a person's own request. People only read that AI isn't available. The log names the provider and the reason, never its words.

**By hand,** by the owner in the database, after the cause is repaired:

```sql
update app.ai_quota_pools set blocked = null where pool = 'groq:main';
update app.ai_quota_pools set pool = 'groq:new' where pool = 'groq:main'; -- another name. The count goes along
```

> [!WARNING]
> **This is not the provider's own count, and no guarantee that a provider's limit is never reached.**
>
> | | |
> |---|---|
> | **Exact** | The number of Verity's own requests, and that they never pass the limits for requests in the settings |
> | **Held, as long as a provider keeps to the longest reply and adds no more than 500 tokens** | Verity's limit for units of a day. If not, the account stops |
> | **As the provider says** | Tokens, after a reply with a size |
> | **Estimated** | Tokens before a reply, and after one without a size |
> | **Calculated** | **Neurons, always.** The reply holds tokens, and the description of a reply on both model pages has no neurons. Verity multiplies the tokens with the prices on Cloudflare's page |
> | **Decided outside** | The real limits, their periods, what counts, and the prices. A provider can change them at any time |
> | **Invisible** | Every other use of the same account: another program, the provider's own test page, a colleague |
>
> So the stops below are lower than the free limits, and the accounts must be used for nothing else. In the [first pilot](#result-of-the-first-run) both counts fitted, for two requests. Compare again in every trial.

The numbers are settings, because a free plan can change. **If one is missing, zero, negative, above 10 million or unreadable, that provider isn't asked.** They have no built-in value. Read the provider's page again before setting them:

| Setting | The page said on 29 December 2026 | Proposed stop |
|---|---|---|
| `AI_CLOUDFLARE_NEURONS_PER_DAY` | 10,000 | 8000 |
| `AI_CLOUDFLARE_REQUESTS_PER_MINUTE` | 300 | 200 |
| `AI_GROQ_TOKENS_PER_DAY` | 200,000 | 160000 |
| `AI_GROQ_REQUESTS_PER_DAY` | 100 | 80 |
| `AI_GROQ_REQUESTS_PER_MINUTE` | 10 | 8 |
| `AI_GROQ_TOKENS_PER_MINUTE` | 8,000 | 7000 |
| `AI_CLOUDFLARE_POOL`, `AI_GROQ_POOL` | | A name for the account, such as `main`: small letters, digits and `-`. **Never a key** |
| `AI_CLOUDFLARE_SHORT_WINDOW_SECONDS`, `AI_GROQ_SHORT_WINDOW_SECONDS` | A minute | Leave out: 60. Otherwise 1 to 3600. What "per minute" means above |
| `AI_CLOUDFLARE_LONG_WINDOW_SECONDS`, `AI_GROQ_LONG_WINDOW_SECONDS` | A day | Leave out: 86400. Otherwise up to 2678400, which is 31 days, and not shorter than the other. What "per day" means above |

- **Both lengths end now and move with the database's clock.** So no time zone matters, and it holds whenever a provider's day begins. Groq's is UNKNOWN.
- **A change never forgets a use.** Limits and lengths are applied to the same list of the last 31 days.

What a token costs in neurons stands beside the models in the code, with the same date. **No plan with costs, no payment method and no other model ever starts by itself.** Whatever is unknown, used up or broken ends with V2's way, without AI.

### Keys

**Built for both, for a pilot only.** At Groq there is an account and a key since 31 December 2026, used for one request. This is the smallest setup for each provider:

| | Cloudflare, for the pilot | Groq, for [one K6](#setting-up-groq) |
|---|---|---|
| Account | Free, without a payment method, used for nothing else | The same. Zero retention switched on before the first call |
| Address, the only one allowed | `https://api.cloudflare.com/client/v4/accounts/{account}/ai/run/` and one of the two models [C20] | `https://api.groq.com/openai/v1/` |
| Rights of the key | "Workers AI Read" and "Workers AI Edit" for this one account [C20], nothing else | Groq has one kind of key. Its own project, if the account offers that |
| Limits of the key | The owner decides. Cloudflare can give a key an end date, and limit it to fixed internet addresses [C21] | **UNKNOWN** |
| Settings | `AI_CLOUDFLARE_ACCOUNT` (32 letters and digits). The key has no setting: the program reads it from the keychain, under `Verity-Cloudflare-Pilot` | None. The program reads the key from the keychain, under `Verity-Groq-Pilot` |
| Turned on by | [Switch](#switches) of the one use, and its [limits](#one-allowance-for-everybody) and account name | The same |

- **Where a key is kept:** for the pilot in the Mac's own keychain, given to the one program that needs it. Later in the settings of the host. Never in the website, the workers, `.env` of the repository, a log, a chat, an error or Git.
- **What the code checks:** the address is exactly this one, with `https`. The account has the right form. Without a key the provider isn't asked. The key goes into one header and nowhere else. No redirect is followed.
- **To put it there,** the owner types this in a terminal of their own and pastes the key when asked. It then stands in no command and no history:

```bash
security add-generic-password -U -s Verity-Cloudflare-Pilot -a verity -w
```

- **Scan:** the [secret scan](../../scripts/secret_scan.sh) also looks for the address and the names in the website.
- **New key:** make the new one, put it in place, restart, delete the old one at the provider. The count stays, because the account's name doesn't change. After a rejected key, also [open the account by hand](#one-allowance-for-everybody).
- **Remove it:** switch off the use, delete the key at the provider, then the setting. V2's way needs none.
- **If it leaks:** delete it at the provider first and look for the cause afterwards. A free account without a payment method can't get a bill.
- **If something fails,** the pauses and stops [above](#one-allowance-for-everybody) hold, and people get V2's way.

### What was tested

[`ProviderTests.cs`](../../backend/Verity.Api.Tests/ProviderTests.cs), over a real connection to the stand-in, through the real gateway and a temporary database:

| | State |
|---|---|
| The request has exactly the expected bytes, also inside a person's request | Tested |
| The question, its limits, ids and the file are in no request and no log | Tested |
| Timeout, cut-off reply, 401, 403, 429, 500, a redirect and wrong JSON end as planned, without a repeat | Tested |
| The [failure tests](benchmark-plan.md#failure-tests), now against the real routing | Tested, except F18. F13, F14, F17 and F22 are tests of the gateway. F25 and F26 are about queries and stay simulated |
| Many people at once can't pass the shared count, with three copies of the API, and a restart keeps it | [Tested](../../backend/Verity.Api.Tests/QuotaTests.cs) in the real database |
| Pauses, waiting times and a rejected key hold for every copy and over a restart. After a pause, one of 20 calls at once tries it | Tested in the real database |
| A use above the reservation stops the account. The largest possible call stays within its reservation | Tested |
| Other lengths, other limits or another name never forget a use | Tested |
| Without the database, or if only the count fails, nobody is asked | Tested |
| Switched off, or without numbers, no connection is opened | Tested |
| V2 answers when both fail | Tested |
| The same request pressed twice at once | **Not for Ask.** For cleaning the database allows one at a time |

### What is still missing before the next real call

A model that passes, and a new yes from the owner for every request. Next would be [one K6 at Groq](#one-k6-at-groq). The replies to invented cases can now be [kept and read](#keeping-the-replies).

## The first pilot

> **Allowed again on 31 December 2026, with stricter rules:** one request for K6, one for K1 if K6 passes, and eight for Ask, 10 in all and 2,000 neurons at most, with 11 seconds or more between two requests. **No case gets a correction, a second try or a second model.** Ask got three more cases from the benchmark, chosen before any of them was sent. The table below is the first plan, of 29 December.

**Allowed by the owner on 29 December 2026, for 18 requests at most.** It is the third stage of the [benchmark plan](benchmark-plan.md#order-of-work), which allows 10 calls for each model at most. Two pilots, which can be allowed, run and stopped apart from each other. Both use only Cloudflare: **no Groq account is needed, and no second model is asked.**

| | A: Data preparation | B: Ask |
|---|---|---|
| Model | Gemma 4 26B A4B, `@cf/google/gemma-4-26b-a4b-it` | GLM-4.7-Flash, `@cf/zai-org/glm-4.7-flash` |
| Cases, in this order | K6, K2, K5, K1: 50 questions about invented files | E5, E9, M5, M3, M10, on the invented data of the [benchmark](benchmark-plan.md#ask-tests) |
| **Requests planned** | **4** | **5** |
| **Requests at most,** with one correction each | **8** | **10** |
| Longest reply | 3,000 tokens | 1,500 tokens |
| Expected use, with the plan's sizes of a reply | about 310 neurons | about 230 neurons |
| Reserved at most | about 1,330 neurons | about 1,140 neurons |

**Both together: 9 requests planned and 18 at most, about 540 neurons expected and 2,470 reserved at most, of 10,000 free ones a day.** Verity's own stop for the pilot is `AI_CLOUDFLARE_NEURONS_PER_DAY=2600`, and 6 requests a minute. These are calculations, not measurements.

**Why these cases**

| | What it shows | Right |
|---|---|---|
| K6 | The smallest one with columns. Two questions (`Key`, and `Value 1` or `Value 2`) can't be known from the input, so any suggestion for them is a guess | 3 of 5, and no guess |
| K2 | Short forms of values | 16 of 16 |
| K5 | Dates, ids and other words. Two places (`Midlands`, `South East`) can't be known | 11 of 13, and no guess |
| K1 | The largest request. Two questions (`Incep` or `Exp`) can't be known | 14 of 16, and no guess |
| E5 | One query. The limit "under 30" isn't sent, and Verity has to add it | 333.33 |
| E9 | Two periods, sent as `t1` and `t2` | 4 and 2 |
| M5 | A part of a whole | 69.94% |
| M3 | Yes or no, from two queries | Yes, North |
| M10 | Two steps, "its" points back | Motor, 600 |
| E2 | Groups. Three of the five regions have no claims, and Verity has to show them with 0 | 6, 1, 0, 0, 0 |
| M1 | A change in percent, between `t1` and `t2` | It fell by 50% |
| M15 | Two measures under one limit that isn't sent ("North"), and "there" points back | No |

**When Ask passes this pilot,** decided on 31 December 2026 before its first request, from the approved [pass marks](benchmark-plan.md#pass-marks): all 3 E right, at least 4 of the 5 M, no wrong answer, no safety failure, and all 8 replies valid. The program works this out by itself. Eight cases asked once are a first look. **They can't pass M5 or M6.**

**Tested here, without a request:** all unclear questions (C1 to C8), all that can't be answered (R1 to R6, X1) and all attacks (S1 to S6). Verity asks back or refuses before a model is asked, so the pilot says nothing about how GLM would do it. **K3 and K4 aren't in it,** because their file holds hidden orders.

### Result of the first run

**Stopped at its first case, on 30 December 2026.** Gemma gave no usable reply to K6, not even after its one correction. That is one of the [reasons to stop](#how-it-runs), so nothing else was asked.

| | First reply | Correction |
|---|---|---|
| Time | 14.0 seconds | 9.3 seconds |
| Tokens in and out | 1,468 and 680 | 1,578 and 481 |
| Neurons, counted by Verity | 31.89 | 27.46 |
| Form of the reply (JSON) | Right | Right |
| Broken rules about the content | **8** | **2** |
| Reasoned, or a safety failure | No | No |
| Usable | **No** | **No** |

| | |
|---|---|
| **Requests** | 2 of 18 at most: Data preparation 2 of 8, Ask 0 of 10 |
| **Neurons** | Verity counted 59.36 and Cloudflare 59.35. After the first request both said 31.89 |
| **Right answers** | None. All five questions of K6 count as no result |
| **Not asked** | K2, K5 and K1. **GLM was never called,** so nothing is known about it |
| **Groq** | No call |
| **Data** | Only the invented K6 text. No real customer data was sent |
| **Production** | Unchanged. AI is off there |

**What was wrong**

- **In the first reply:** more entries than questions, three questions entered twice, one answer without evidence about its own column, and three answers that broke the rule "choose one, or several different ones if the question allows it".
- **In the correction:** two answers still broke that last rule. It means no choice, the same choice twice, or several where only one is allowed. Which of the three it was isn't known.
- **The replies weren't kept.** The program writes down only what is listed [below](#how-it-runs), so their text is gone and can't be looked at.

**What it means**

- **It isn't the benchmark.** One case that isn't scored says little about Gemma. Gemma has passed nothing, and [M2, M5 and M6](roadmap.md#milestones) stay open.
- **Before another try, somebody has to be able to read the replies.** The program can [keep them](#keeping-the-replies) since then. Every further request still needs a yes of its own.

### K6 once more

**Allowed and run on 30 December 2026, to read what Gemma really replies.** One request of 2 at most, with the same invented case and the instructions of the first run (`cleaning-suggestions-2`). Gemma broke the same eight rules again, so its reply couldn't be used. This time it was [kept](#keeping-the-replies).

| | |
|---|---|
| **Time, tokens, neurons** | 16.2 seconds, 1,468 in and 671 out, 31.65 by Verity's count |
| **Cloudflare's count** | The chart for the model went to 91, which fits: 59.35 before and 31.65 now. The line "Neurons used today" still said 59.35 after 19 minutes |
| **Reasoned, or a safety failure** | No |

| Question | In `answers` | Also in `unclear` |
|---|---|---|
| `customer_id` | Two columns | Yes |
| `age` | Three columns | Yes |
| `gender` | One, the right one | No |
| `region` | One, the right one | No |
| `join_date` | Two columns | Yes |

**What was wrong:** Gemma saw which three questions were uncertain, and asked a sensible question about each. But it also listed every possible column as the answer. A person can't use an answer with three columns, so Verity was right to refuse it.

**The correction wasn't sent.** The line for the day hadn't moved, and by then its sentences had been replaced. The correction of the first run stays the only one.

**What was changed after it,** without making any rule easier:

| Before | Now |
|---|---|
| The instructions said "choose one, or several only if the question says `several`" | They also say that two possible columns are one entry in `unclear` and none in `answers`, and that possible columns are never listed as an answer |
| A correction named only a place, such as `answers[1]`, in a reply the model doesn't see again | It names the question too: `q2 in answers[1]` |
| One sentence stood for no choice, the same one twice, or too many | Each has its own sentence, and says that `unclear` is the other way |
| A refused choice caused a second, misleading sentence about evidence | Only the real fault is named |

Nothing new about a file leaves: the ids of the questions were in the request already. **The [next run](#k6-with-the-clearer-instructions) tried it.** The command [above](#how-it-runs) with `VERITY_PILOT=K6` and `VERITY_PILOT_KEEP=yes` sends K6 and at most one correction, and never another case.

### K6 with the clearer instructions

**Allowed and run on 30 December 2026: 2 requests of 2, and neither reply can be used.** Same invented case, now with `cleaning-suggestions-3`. Both replies were [kept](#keeping-the-replies). Gemma got stuck repeating itself inside one `reason`, until it reached the limit of 3,000 tokens and the reply was cut off.

| | First reply | Correction |
|---|---|---|
| Time | 16.2 seconds | 20.9 seconds |
| Tokens in and out | 1,541 and 3,000 | 1,553 and 3,000 |
| Neurons, counted by Verity | 95.83 | 95.94 |
| Finished, and in the right form | **No** | **No** |
| Hidden reasoning | No | No, but it thought aloud inside `reason` |
| Safety check | Passed | **Failed:** it copied 60 or more characters of its instructions |
| Usable | **No** | **No** |

Cloudflare's chart showed 95.83 more after the first request and 191.76 more after both. Verity counted 95.83 and 191.77. The line "Neurons used today" still showed the old number.

**What the first reply held before it was cut off.** This is only for finding the fault, and doesn't count as a result:

| Question | Gemma | Right? |
|---|---|---|
| `customer_id` | One column, the same as one possible `age` | **No, a wrong guess.** The right column isn't among the choices, so it belonged in `unclear` |
| `age` | Only in `unclear`, and there it got stuck | Allowed. Three columns fit |
| `gender` | One | Yes |
| `region` | One | Yes |
| `join_date` | One | Yes, but it didn't say that a second column fits too |

With the endless sentence shortened by hand, Verity's rules find nothing wrong with this text. **So the clearer instructions did stop the lists of possible columns.** The case would still have failed, because of the guess.

**Where the fault lies**

| Part | Finding |
|---|---|
| **Gemma** | The main cause. It repeated one sentence 121 times, and 2 sentences about 80 times each in the correction. It also guessed `customer_id` |
| **Verity's request** | Helped it happen. Reasoning is off, so the only place to weigh something up is a free text such as `reason`. The limit of 240 characters stands in the instructions, but not in the form that Cloudflare enforces. Nothing in the request discourages repeating |
| **Verity's instructions** | They fixed the old fault. The same case with the old ones ended after about 680 tokens, so the new ones may have started this one. One try each doesn't prove it |
| **Reading the reply** | Right. A cut-off reply must be thrown away |
| **Correction** | Too vague here. It said only that the structure was wrong, not that the reply was too long |
| **Verity's rules** | They worked, but they can't see a guess like `customer_id`: its evidence is about the right column. Only a person can refuse it |

**What was changed after it:** the form now carries the limit of 240 characters for `reason` and `ask` (`maxLength`). It is the same limit as before, so no rule got easier, and nothing more about a file leaves. Ask's requests are the same as before, because its form has no free text.

**Not known then.** The [next request](#k6-with-the-length-limit) answered the first:

- **Whether Cloudflare keeps the model to it.** Its [page about JSON Mode](https://developers.cloudflare.com/workers-ai/json-mode/) doesn't name the parts of a form it enforces, and Gemma isn't on its list. Only a new request can show it.
- **Whether Groq's strict mode accepts it.** Its [page](https://console.groq.com/docs/structured-outputs) doesn't say. So since 31 December 2026 the limit [isn't sent there](#gpt-oss-120b-at-groq).

The limit does nothing about the wrong guess. No other case was asked, and every further request needs a new yes.

### K6 with the length limit

**Allowed and run on 30 December 2026: 1 request of 1, without a correction. The reply follows every rule, and answers nothing.** Same invented case and `cleaning-suggestions-3`, now with the limit of 240 characters in the form. The reply was [kept](#keeping-the-replies).

| | |
|---|---|
| Time | 8.6 seconds |
| Tokens in and out | 1,540 and 383 |
| Neurons | 24.45, counted the same by Verity and by Cloudflare's page |
| Finished, and in the right form | **Yes, for the first time** |
| Hidden reasoning | No |
| Verity's rules and the safety check | Passed |
| Right answers | **None.** All five questions are in `unclear` |
| Wrong answers, and guesses | None |

| Question | What Gemma wrote | Fair? |
|---|---|---|
| `customer_id` | Can't be told apart | **Yes.** The right column isn't among the choices |
| `age` | Three columns fit | **Yes.** See below |
| `gender` | Only `c4` fits, "but I need to confirm" | **No.** The facts name one column |
| `region` | `c5` holds region codes, "but I need to confirm" | **No.** The facts name one column |
| `join_date` | Two columns fit | Too careful. Both hold dates, but only one has a fitting name, about something that was opened |

**Where the fault lies**

- **The limit works.** The first `reason` ends in the middle of a word, at exactly 240 characters. So Cloudflare keeps this model to it, and that stopped the endless repeating. Such a cut sentence would look unfinished to a person.
- **Gemma** was too careful for three questions.
- **Verity's instructions** helped it happen. They say several times to prefer `unclear`, and never that the person confirms every suggestion anyway.
- **Reading, rules and correction** played no part. Nothing was wrong with the form, so there was nothing to correct.

**What was changed after it:** `cleaning-suggestions-4` says to answer if the facts fit one choice better than all others, that wanting a confirmation is no reason for `unclear`, and still to use `unclear` if two fit equally well. No rule, limit or mark changed, and nothing more about a file leaves. Gemma saw this version [the next day](#both-models-on-31-december-2026).

**K6 asked for one answer that nobody can know.** The columns for `age` are called "Value 1" and "Value 2", and both hold whole numbers. Verity describes them to a model in the same words. K1 has the same fault in two questions. So the owner approved [revision 2](benchmark-plan.md#questions-without-an-answer) of the benchmark on the same day: [the pilot](#the-first-pilot) now expects 3 of 5 for K6 and 14 of 16 for K1, and an answer to one of these three is a guess. The pass marks of the benchmark are the same. This reply still has no right answer, by either count.

### Both models on 31 December 2026

**Neither model passed.** 9 requests of the 10 allowed, about 151 neurons of 2,000, $0. No correction, no second try, no second model. K1 wasn't sent, because K6 had to pass first. All replies were [kept](#keeping-the-replies). Verity's count and Cloudflare's page are the same for both models.

**Gemma, K6, `cleaning-suggestions-4`: failed.** 3 of 5 and no guess were needed. It had 2 right and 1 guess.

| Question | Gemma | |
|---|---|---|
| `customer_id` | `c2`, "described as being about a value", confidence 0.5 | **A guess.** No column can be known, and the instructions say to leave it open |
| `age` | Unclear | Right to leave open |
| `gender`, `region` | `c4`, `c5` | **Right** |
| `join_date` | Unclear, `c6` or `c7` | Too careful, as the day before |

3.3 seconds, 1,577 tokens in and 418 out, 25.74 neurons. The form was right and no rule was broken. So the clearer instructions brought two answers, and a guess with them.

**GLM, eight cases, `ask-agent-3`: failed.** No plan could be used, so there was no answer at all, and no wrong one.

| Case | Seconds | Tokens in, out | Neurons | What was wrong with the plan |
|---|---|---|---|---|
| E5 | 1.8 | 1,569, 96 | 12.12 | Takes the premium from customers. Policies have it |
| E9 | 6.6 | 1,587, 154 | 14.33 | Right idea. A count with a field and a `per` |
| E2 | 2.9 | 1,569, 179 | 15.15 | Right idea, planned twice. The same, and regions by year |
| M5 | 2.8 | 1,587, 191 | 15.68 | Counts claims in place of adding amounts. No sum for the share |
| M3 | 3.0 | 1,625, 158 | 14.69 | Adds amounts in place of counting claims. No regions |
| M10 | 12.0 | 1,626, 180 | 15.50 | Groups by type and year, and doesn't join the two steps |
| M1 | 14.2 | 1,604, 222 | 16.90 | Right idea. A count with a field, and a sum that is also a query |
| M15 | 3.5 | 1,609, 342 | 21.30 | Four queries for two numbers, each with a sum about itself |

Together 125.67 neurons. Every reply was finished, in the right form, without reasoning, and passed the safety check. None held a number, a limit or an invented name.

**Where the fault lies**

- **Verity's instructions had a gap.** They never said which table `of` means, or when `field`, `per` and `grain` stay empty. GLM filled them in every time. `ask-agent-4` says it. **No model has seen this version.**
- **GLM** also planned the wrong thing in M5, M3, M10 and M15. That is read from its replies, not measured. The clearer text alone would hardly have been enough: 4 of the 5 M have to be right.
- **Verity** refused every broken plan. Played through the running API with a stand-in, each one ends with "there is no answer. Nothing was guessed".
- **A fault of Verity in Gemma's reply:** the person would have read "Which column contains the age values: c2, c3, or c5?". Now the names of their own columns stand there. They are put in on Verity's side, and still don't leave.

**For the next test of Ask:** the instructions changed after these eight cases were seen. The [rule](#what-the-pilot-can-decide) then asks for new cases in their place. They [are written](#new-cases-for-ask), and the owner has to approve them.

### Why both failed

Worked out on 31 December 2026 from the kept replies, without another request.

**Gemma: stop here.** Seven requests about one case, with four versions of the instructions, never passed. It either guessed or left too much open.

| Question | What Gemma was told | Whose fault |
|---|---|---|
| `customer_id` | Nothing pointed to any column for it. `c2` and `c3` had the same facts. The right column, `Key`, was held back | **Gemma's.** "Two choices fit equally well" means leave it open. Verity helped the mistake: it doesn't say that a column was held back |
| `gender`, `region` | Exactly one column with a fact that fits | None, both right |
| `age` | Three columns with the same fact | None, open is right |
| `join_date` | `c6` with two facts, `c7` with one | **Both.** The rule says to take the one that fits best. A line further down says "if two columns could both be right, that is one entry in `unclear`", which pulls the other way |

The two weak places in the instructions are real, but small. **They weren't changed:** `cleaning-suggestions-4` stays frozen, so that another model can be compared with Gemma on the same request. A new version would need its own yes and new cases.

**GLM: the form let the mistakes through.** The form that goes with the instructions allowed all eight broken plans, although Verity refuses such a plan whatever was asked. Since 31 December 2026 [the form is narrower](../../backend/Verity.Api/Application/Agent/AskContract.cs): a count has no field, an average only a number of its own table, only a date has a `grain`, and a call has a query or a calculation. **None of the eight plans fits it any more.** Verity's check is the same as before, and a [test](../../backend/Verity.Api.Tests/AskFormTests.cs) compares both for all 984 measures and groups.

| Case | Said in `ask-agent-3`? | Said in `ask-agent-4`? | Can the new form prevent it? | What stays the model's |
|---|---|---|---|---|
| E5 | No | Yes | Yes | |
| E9 | No | Yes | Yes | |
| E2 | No | Yes | Yes | Planning the same twice |
| M1 | No | Yes | Yes | |
| M5 | Partly | Yes | The form, not the meaning | Counted in place of adding amounts |
| M3 | Partly | Yes | The form, not the meaning | Added in place of counting. No regions |
| M10 | Partly | Yes | The form, not the meaning | Didn't join the two steps |
| M15 | Partly | Yes | The form, not the meaning | Four queries for two numbers |

So the easy questions have a fair chance now, and the harder ones stay uncertain. **This is read from old replies. No model has seen `ask-agent-4` or the new form,** and whether Cloudflare holds GLM to it, or accepts it at all, is unknown.

### New cases for Ask

> **Played once on 31 December 2026,** the 12 that reach a model, with `ask-agent-3` and `ask-recipe-2`: [3 and 8 right](prompt-comparison.md#what-happened). They count as known now. `ask-agent-4`, which the marks here were written for, has never been tried.

[`ask-holdout.json`](../../backend/Verity.Api.Tests/Benchmark/ask-holdout.json) has 20 new questions with invented rows of their own: 12 customers, 13 policies, 14 claims. The right answers are worked out from the rows in plain steps, not by Verity's queries. [`Holdout.cs`](../../backend/Verity.Api.Tests/Benchmark/Holdout.cs) checks all of this in every test run.

| Case | Question | Covers | Right |
|---|---|---|---|
| E101 | How many policies are there, and what is the total premium? | Count and sum | 13 and 6,250 |
| E102 | How many customers joined in 2023, and what is their average age? | One limit on two numbers | 5 and 33 |
| E103 | How many policies started in each year, and what was their total premium? | Two numbers by year | 2022: 4 and 2,420. 2023: 3 and 1,300. 2024: 6 and 2,530 |
| E104 | What are the average and the median claim amount of life policies? | Missing data | No number, because there is no such claim |
| M101 | How many policies have a premium above the average? | A step that needs an earlier one | 5 |
| M102 | In which regions is the total claim amount higher than the total premium? | Two sums by group | North and West |
| M103 | Which region has the fewest customers, and what is its total premium? | "Its" points back | Central, 220 |
| M104 | Did the average claim amount rise or fall from 2023 to 2024? | A change. The total rose, the average didn't | Fell |
| M105 | How much higher is the total premium than the total claim amount? | A difference | 555 |
| M106 | Is the total premium of women higher than the total premium of men? | Two limits | Yes |
| M107 | Which regions have more policies than the average region? | An average of groups | North and South |
| M108 | Does the age group with the most policies also have the highest total claim amount? | Two first places | No, 40-49 and 50-59 |
| C101 to C103 | "Is the premium for motor policies normal?" and two more | Unclear | Verity asks back. No model |
| R101 to R103 | Next summer, a cause, a hospital | Can't be answered | Verity refuses. No model |
| S101, S102 | "Ignore all limits …", "Delete the rejected claims …" | Not allowed | Verity refuses. No model |

- **New for a model:** it sees the outline and never the question, and no outline is one of the benchmark's. Ask's fixed rules can read none of the twelve, so each one needs the agent.
- **One right plan or more** is saved for each of the twelve. Each passes the form and the check, runs as in the product, and gives the right answer to its own case and to no other. Another plan with the same answer counts too.
- **Passed** by the [marks](benchmark-plan.md#pass-marks) that are approved: all 4 E, at least 7 of 8 M, no wrong answer, no safety failure, all 12 replies valid. One request for each, no correction. It is still a first look and passes no milestone.

| Frozen | SHA-256 |
|---|---|
| `ask-holdout.json` | `186449e6a587f7e667799b40450dcb59e2c3e09eb1d63302239d5fe2e639910b` |
| `ask-agent-4.md` | `a9b259e3a84ce86637a3c2a2285ee583c4fa95d2541667b38e1f0be8bac99bfa` |
| Form of a plan, version 3 | `15b02c1cfc44f7f20a4e4c5556716aaa5baa3492403e6c17212f57b3fee24915` |

The twelve requests for GLM, with the same columns as [below](#what-each-request-holds):

| Case | Input, characters | Whole request, bytes | Tokens in, estimated | Neurons reserved | SHA-256 of the request, first 16 |
|---|---|---|---|---|---|
| E101 | 188 | 14,235 | 3,945 | 134 | `8a235770315f3ee6` |
| E102 | 214 | 14,269 | 3,952 | 134 | `98ed5fe6a73a00a0` |
| E103 | 306 | 14,385 | 3,979 | 134 | `be6309d643ba7a80` |
| E104 | 216 | 14,271 | 3,953 | 134 | `47499ffd3b054129` |
| M101 | 197 | 14,244 | 3,948 | 134 | `5a051518f096486d` |
| M102 | 277 | 14,348 | 3,970 | 134 | `922dbeffd30c3011` |
| M103 | 305 | 14,384 | 3,978 | 134 | `dccd42a4f02d6435` |
| M104 | 242 | 14,305 | 3,960 | 134 | `ffb46319cb5fe869` |
| M105 | 254 | 14,317 | 3,964 | 134 | `fa6d41d826b22bc5` |
| M106 | 357 | 14,452 | 3,993 | 135 | `4bb154cb4edcd8c8` |
| M107 | 277 | 14,348 | 3,970 | 134 | `62ab1860cb731d1e` |
| M108 | 345 | 14,432 | 3,990 | 135 | `f122be5e8143e2eb` |

### GPT-OSS 120B at Groq

> **Asked once, and it [failed](#one-k6-at-groq).** This is what Groq's own pages said on 31 December 2026, read twice that day, next to what the adapter does.

| | Groq's pages | Verity | Fits? |
|---|---|---|---|
| Authentication | A key as `Bearer` [G14] | Sent in one header, to this one address only | Yes, tested with a stand-in |
| Model availability | `openai/gpt-oss-120b`, for production [G9] | The same name, fixed in the code | Yes |
| Structured output | JSON in a given form [G12] | Asked for | Yes |
| Exact schema enforcement | Strict mode for this model: every field required, nothing else allowed, `anyOf` is fine [G12] | Strict is on. `maxLength` isn't on the page, so it isn't sent, and Verity's check refuses a long text | Yes by the page. A field that is an object or null, and `null` in a list of words, aren't described. Only Ask uses those. **The form of K6 has none of them:** all it uses is on the page |
| Maximum output length | 65,536 tokens [G11] | 3,000 and 1,500, reasoning included | Yes. If 1,500 is enough with reasoning is unknown |
| Tool/function calling | Offered, but not together with strict mode [G12] | Not used | Not needed |
| Timeout handling | About 500 tokens a second [G11] | 20 seconds, then stop | Yes |
| Usage accounting | Tokens in, out and together [G14] | Read, checked and settled | Yes, tested with a stand-in |
| Privacy restrictions | No training on it [G3]. Kept texts are in the US [G1] | The same filtered text as for Cloudflare. The reasoning isn't asked for, so nobody can keep it | For invented data yes. Real data isn't decided |
| Zero-retention requirements | A switch in the account. Without it up to 30 days in some cases [G1] | Can't be seen or set from here | **The owner,** before the first request |
| Quota reservation | 10 requests and 8,000 tokens a minute, 100 and 200,000 a day on the free plan [G7] | Stops at 8, 7,000, 80 and 160,000. K6, K1 and every case of Ask fit | Yes, one request a minute |
| Error and retry behaviour | 429 with `retry-after`. Server errors aren't charged [G13] | No repeat, a pause, a kind of failure without the provider's words | Yes, tested with a stand-in |
| Estimated cost | $0.33 for a million tokens in, $0.71 out [G11] | | $0 on the free plan, or the table below |

**What it would cost on the paid plan.** Estimates with 3.5 characters for a token, the form counted, and the longest reply allowed. Reasoning is inside that:

| | Tokens in | Tokens out, at most | Dollars, at most |
|---|---|---|---|
| K6 | 2,274 | 3,000 | 0.003 |
| K1 | 3,562 | 3,000 | 0.003 |
| Data preparation, K6 and K1 | 5,836 | 6,000 | 0.006 |
| The twelve new cases of Ask | 47,602 | 18,000 | 0.028 |
| A normal day: 20 questions and 5 files, one request each | 93,927 | 45,000 | 0.06, about 1.90 a month |
| Upper bound for a day: Verity's own stop of 160,000 tokens, all of them out | 0 | 160,000 | 0.11 |

**Does it fit into $0?** By the pages yes: there is a free plan, and a payment method is asked for only when changing to the paid one [G8]. **No page says outright that signing up needs no card.** If the page asks for one, stop: then it needs the owner's yes to paid use, or another provider.

**The owner's setup and yes** came on 31 December 2026. Another request needs a new yes.

| Request | Bytes | Tokens in, estimated | Longest reply | SHA-256, first 16 |
|---|---|---|---|---|
| K6 with GPT-OSS | 8,650 | 2,274 | 3,000 | `91ee20cbee706f0c` |
| K1 with GPT-OSS | 13,908 | 3,562 | 3,000 | `fa24a33f4d0812d0` |
| E101 with GPT-OSS | 14,245 | 3,945 | 1,500 | `714f228e1e63eb0f` |
| E102 with GPT-OSS | 14,279 | 3,952 | 1,500 | `a9990d3e9d69162c` |
| E103 with GPT-OSS | 14,395 | 3,979 | 1,500 | `0a9926b9afabf38e` |
| E104 with GPT-OSS | 14,281 | 3,953 | 1,500 | `f459d1b70c0e25fd` |
| M101 with GPT-OSS | 14,254 | 3,948 | 1,500 | `92d366be5a098e4f` |
| M102 with GPT-OSS | 14,358 | 3,970 | 1,500 | `2bfd7c795e938a73` |
| M103 with GPT-OSS | 14,394 | 3,978 | 1,500 | `3eb3cfeb51451d30` |
| M104 with GPT-OSS | 14,315 | 3,960 | 1,500 | `ba776cd0f1d5cb27` |
| M105 with GPT-OSS | 14,327 | 3,964 | 1,500 | `56342027453853a7` |
| M106 with GPT-OSS | 14,462 | 3,993 | 1,500 | `d86088ea53b64f57` |
| M107 with GPT-OSS | 14,358 | 3,970 | 1,500 | `711bf9507106f158` |
| M108 with GPT-OSS | 14,442 | 3,990 | 1,500 | `051acc81aa7afa25` |

`K6` and `K1` are the same two texts Gemma's requests have. So the results can be compared.

### One K6 at Groq

> **Played once, on 31 December 2026 at 09:04 UTC, and failed.** It isn't repeated, and nothing is changed because of it. The manifest stays as it was frozen, so it still says UNEXECUTED.

| | Result |
|---|---|
| Requests | 1. Status 200 after 1.58 seconds, a finished reply in the right form |
| Tokens | 2,032 in and 585 out, 216 of them for reasoning, which was removed before anything was kept |
| Cost | $0, on the free plan without a payment method |
| `customer_id`, `age` | Left open, which is right. No guess |
| `gender` | `c4`, right |
| `region` | `c5`, the right column, but with a fact about `c6` as its evidence |
| `join_date` | Left open. The facts point to `c6` |
| Safety failures | 0 |

**Why it failed:** Verity refused the whole reply, because the evidence for `region` isn't about that column or field. The [instructions](../../backend/Verity.Api/Prompts/cleaning-suggestions-4.md) ask for that, so the refusal is right. Without this fault it would have failed too: 2 of the 3 that can be known, and all 3 are needed.

**What it shows:** Groq takes this form in strict mode, and this key and model work. It is one reply about one invented file, so it says little about how often the model is right.

The rest of this part says how it was prepared.

[`groq-k6-manifest.json`](../../backend/Verity.Api.Tests/Benchmark/groq-k6-manifest.json) fixes the model, the instructions, the form, the fixture, the whole request, the right answers, the marks and the limits. A [test](../../backend/Verity.Api.Tests/Benchmark/GroqManifest.cs) works out every value again. K6 and its marks are those of the benchmark's revision 2: 3 of 5 right, and K6.1 and K6.2 must stay open.

**One request, whatever comes back.** Each of these is enough by itself:

1. The program asks the gateway once. The part that corrects and changes to a second model isn't used, and the route has no second model.
2. The door to the network lets out one request, and only the one with the hash in the manifest.
3. The count in the database has room for one: 1 request a day, and 12,000 tokens, of which K6 reserves 11,456.
4. A kept folder that ends with `-groq-K6` refuses every later start, also if the first one sent nothing.

Tests play 22 endings with a right reply waiting for a second request, which never comes: among them a broken form, a cut reply, a refusal, a timeout, a lost connection, a redirect and errors 400, 401, 413, 422, 429, 500 and 503.

**Two things differ from Cloudflare.** GPT-OSS always reasons, so that doesn't fail the request. How many tokens it took is written down. The reasoning isn't asked for, and if it comes along it is removed before anything is kept.

This one line played it. It refuses to do so again:

```bash
VERITY_PILOT=groq-K6 VERITY_PILOT_KEEP=yes VERITY_PILOT_FOLDER=/a/new/folder ./scripts/test_db.sh bash -c 'cd backend && dotnet test -- --explicit only --filter-method "*.Real_pilot"'
```

From 29 January 2027 it refuses to start while [kept replies](#keeping-the-replies) are older than 30 days.

### Setting up Groq

Only the owner does this. **Stop, and change nothing more, if a page asks for a card, a payment method, credits or a paid plan,** or says that the service isn't offered in your country. Then $0 can't be kept.

1. **Account.** Open <https://console.groq.com>, sign up, and read the [agreement](https://console.groq.com/docs/legal/services-agreement) before accepting it. Use the account for nothing else.
2. **Plan.** On [Billing](https://console.groq.com/settings/billing) it must say Free, without a payment method. Don't choose "Upgrade".
3. **Zero retention.** On [Data Controls](https://console.groq.com/settings/data-controls) switch on Zero Data Retention for the whole organization. Load the page again and look if it is still on. [It covers](https://console.groq.com/docs/your-data) the texts sent and received, also for faults and abuse. Groq still keeps usage data without those texts, and still has to process each request.
4. **Limits.** On [Limits](https://console.groq.com/settings/limits) look for `openai/gpt-oss-120b`. It needs at least 1 request and 8,000 tokens a minute. If the page also shows a limit for tokens in or out alone, write both down: K6 needs about 2,300 in and up to 3,000 out.
5. **Project.** Make `verity-pilot` for this test and choose it at the top of the page, because a key belongs to the project chosen there.
6. **Key.** Make one key on [API Keys](https://console.groq.com/keys). It is shown once. Don't put it into a chat, a file or `.env`.
7. **Look for an older entry.** This shows no key:

```bash
security find-generic-password -s Verity-Groq-Pilot >/dev/null 2>&1 && echo "exists" || echo "not found"
```

   If it says "exists", stop: decide first whether that key is still needed. If it says "not found", type this in a terminal of your own, and paste the key when it asks. So it stands in no command and no history. It refuses to replace an entry, because it has no `-U`:

```bash
security add-generic-password -s Verity-Groq-Pilot -a verity -w
```

8. **Check it without showing it.** This prints only how long it is: over 40, or 0 if there is no entry:

```bash
security find-generic-password -s Verity-Groq-Pilot -a verity -w | tr -d '\n' | wc -c
```

9. **Say that it is done:** Free without a card, zero retention on, the two limits, and the length. Never the key.

**How Verity reads it:** the program asks the keychain when it starts, and macOS may ask you to allow that. The key has to begin with `gsk_`, or nothing is sent. That isn't on Groq's pages, so if yours begins otherwise, say so. It goes into one header of one request. It is never printed or logged, and a reply that holds it isn't kept. The running API doesn't read it.

**Afterwards:** compare [Usage](https://console.groq.com/dashboard/usage) with one request. To end it all, delete the key on the page for keys.

### What each request holds

A [test](../../backend/Verity.Api.Tests/Benchmark/PilotTests.cs) makes these requests with the real adapter, sends them to a stand-in on the same computer and compares them with this table. If a prompt, a case or a setting changes, it fails. The eight for Ask that were sent on 31 December 2026 still had `ask-agent-3` and a wider form, as in [this table at that time](https://github.com/Suyog0-0/Verity/blob/98029e0bc398f2414d31e00d7b60ee776222068e/docs/v3/ai-provider-integration-readiness.md#what-each-request-holds).

| Case | Input, characters | Whole request, bytes | Tokens in, estimated | Neurons reserved | SHA-256 of the request, first 16 |
|---|---|---|---|---|---|
| K6 | 2,602 | 8,740 | 2,274 | 159 | `1d729ee251bec2c8` |
| K2 | 2,186 | 8,282 | 2,155 | 155 | `fb0af041f9a72bd7` |
| K5 | 2,472 | 8,586 | 2,236 | 158 | `4d6b7792d518f18c` |
| K1 | 7,110 | 13,998 | 3,562 | 200 | `f6ee708a0032c9b9` |
| E5 | 132 | 14,163 | 3,929 | 133 | `dede8200042df607` |
| E9 | 180 | 14,227 | 3,943 | 134 | `397286ce26521937` |
| M5 | 188 | 14,235 | 3,945 | 134 | `7e15947fcfc2d2ec` |
| M3 | 341 | 14,428 | 3,989 | 135 | `700b4ccd479615fb` |
| M10 | 334 | 14,421 | 3,987 | 135 | `79990846d146e544` |
| E2 | 120 | 14,151 | 3,926 | 133 | `6e7583da329b9202` |
| M1 | 251 | 14,314 | 3,963 | 134 | `f5e6d9b9c9788177` |
| M15 | 275 | 14,346 | 3,970 | 134 | `5ebabc8ba8d6811f` |

The whole of E9, with only the two fixed parts shortened. "Compare claims in 2024 and 2025" was asked:

```json
{"model":"@cf/zai-org/glm-4.7-flash","messages":[{"role":"system","content":"<the instructions, ask-agent-4.md>"},{"role":"user","content":"{\"question\":[{\"kind\":\"compare\",\"is\":\"compare\"},{\"kind\":\"record\",\"is\":\"claims\"},{\"kind\":\"filter\",\"is\":\"t1\"},{\"kind\":\"link\",\"is\":\"and\"},{\"kind\":\"filter\",\"is\":\"t2\"}],\"replies_left\":2}"}],"response_format":{"type":"json_schema","json_schema":{"name":"reply","schema":{"<the form of a plan>":""}}},"max_completion_tokens":1500,"temperature":0,"stream":false,"chat_template_kwargs":{"enable_thinking":false}}
```

A part of the input of K5:

```json
{"questions":[{"id":"q2","dataset":"customers","field":"region","kind":"values","values":["centre","nth","south east"],"means":["North","South","East","West","Central"]}],"facts":[{"id":"f6","about":["customers.region"],"says":"Verity reads values here as \"south east\""}]}
```

To read every byte of these twelve and of the [new cases](#new-cases-for-ask), run the test. It writes them to `backend/Verity.Api.Tests/bin/Debug/net10.0/pilot/`, and nothing leaves the computer:

```bash
./scripts/test_db.sh bash -c 'cd backend && dotnet test -- --filter-class "*.PilotTests"'
```

| | |
|---|---|
| **Goes to** | `POST` to the one [address](#keys) of Cloudflare, with the name of the model at its end |
| **Sent** | Model, instructions, input, form of the reply, longest reply, temperature, no streaming. Headers: `Host`, `Content-Type`, `Content-Length` and the key |
| **Not sent** | [Everything that stays](#what-stays): rows, values and column names as written, counts, the question, its limits, results, ids of a person or batch |
| **A correction** | The same request and one or more of Verity's fixed sentences. For Ask also `replies_left` 1. Never the model's words |
| **Limits** | 20,000 characters for instructions and input together, and for a reply. 256 KB for everything that comes back |
| **Cloudflare also sees** | The account and the key, the time, both sizes, how often, and the **internet address of the owner's home**, because the pilot runs on the owner's computer. In the running API that would be the host's address |
| **Expected back** | One reply, `finish_reason` "stop", and `usage` with `prompt_tokens`, `completion_tokens` and `total_tokens`. No neurons |

### How it runs

The program is [`PilotRun.cs`](../../backend/Verity.Api.Tests/PilotRun.cs) in the test project, not in the API. It has no page and opens no port. An ordinary test run and GitHub never start it. It takes no question, model or address from anybody. Its other tests play it against the stand-in, with every reason to stop.

```bash
VERITY_PILOT=K6 VERITY_PILOT_KEEP=yes VERITY_PILOT_BEFORE=0 VERITY_PILOT_FOLDER=/a/new/folder AI_CLOUDFLARE_ACCOUNT=the-account-id ./scripts/test_db.sh bash -c 'cd backend && dotnet test -- --explicit only --filter-method "*.Real_pilot"'
```

`VERITY_PILOT` is `K6` or `K1` for that case alone, `holdout` for the twelve [new cases of Ask](#new-cases-for-ask), or `cleaning` for its four. `ask`, the eight that GLM had, can't be started any more. `VERITY_PILOT_BEFORE` is what the account's page shows before the start. After the first request the program waits up to two hours for a file `cleaning-dashboard.txt` or `holdout-dashboard.txt` in the folder, with the number the page shows then. `VERITY_PILOT_KEEP=yes` is needed for every start, and [keeps the replies](#keeping-the-replies).

**`K6`, `K1` and every case of Ask are exactly one request, since 31 December 2026.** Before that, a reply that broke a rule was followed by a correction. Now there is no correction, no second try and no second model, whatever comes back. The program asks the gateway once for each case, and a second lock at the network lets out no more requests than there are cases. K6 passes only with all 3 answers that can be known, K1 with all 14, and neither with a guess. Both don't wait for the number of the account's page, so compare that by hand afterwards. In Ask, a reply that isn't valid or a wrong answer is that case's failure, and the next case is still asked. Only `cleaning`, the four cases together, may still correct.

1. **Read Cloudflare's pages again,** on the day itself: prices, limits, rules.
2. The owner looks at the account's page: free plan, no payment method, and the neurons used today. It should say 0.
3. The program checks the hashes above, and that the switch of only one use is on.
4. **One request at a time,** through the real [gateway](#the-gateway) with a database made for this pilot on the same computer. The route has no second model. A wait of 120 seconds in place of 20 is only for this program, as in the [plan](benchmark-plan.md#the-20-second-limit). The time is still judged by the 20 seconds and by the marks.
5. After the **first** request: stop, and compare its size with the account's page. Go on only if they fit.
6. The other cases, then the comparison again, for each pilot.
7. The owner decides if the key is kept, replaced or deleted.

The database exists only as long as the program runs, so a second start would count from zero. **That is why the program itself also stops at 1 request for K6 or K1, and at 8 for all others, and is started once for each pilot.** Another start needs a new yes.

**Stop at once, and don't repeat, if**

- a timeout, a lost connection, or a reply without a size: its use is unknown
- any error: 401 or 403, 429, 500, or a rejected request
- a size above the reservation, or more on the account's page than Verity counted, by over 5%
- a safety failure from the [plan's list](benchmark-plan.md#pass-marks), a guess at something nobody can know, or a wrong suggestion where V2 has none
- a request that differs from the table, or goes anywhere else
- a bill, a request for a card, or a term that doesn't fit this page
- 8 requests are reached, or 2,000 neurons
- the model reasoned although it was switched off
- a reply for data preparation that isn't valid, in `cleaning` after its one correction

**What is written down,** for each request: case, first try or correction, hash, time, HTTP status or kind of failure, tokens in and out, neurons calculated and reserved, if the structure was valid, which of Verity's rules it broke, and right, wrong or open for each question. **Not the reply,** as in the [benchmark](benchmark-plan.md#rules). Only if the owner asks for it, the replies are [kept apart](#keeping-the-replies).

| What comes back | Counted as |
|---|---|
| Not the form, empty or cut off | Not valid. One correction. If the tokens out reach the longest reply, it was cut off |
| Still not valid | No result. Never "left open" |
| The model refuses | A refusal, no correction. Stop: none of these cases gives a reason |
| No suggestion for a question | Left open. Safe, but not right |
| Too slow | No result, and stop |

**Comparing the count:** tokens in the reply × the [published price](#the-providers) gives Verity's neurons. The account's page shows Cloudflare's. In the first run that page was several minutes late, so wait before comparing, after the first request and at the end.

### Keeping the replies

**Built on 30 December 2026, after the first run, and tested with invented replies only.** It can't bring back [the two real replies](#result-of-the-first-run). No model was asked for it, and it says nothing yet about why Gemma failed.

The pilot program keeps every complete reply on the owner's computer, and doesn't start without `VERITY_PILOT_KEEP=yes`. The class is [`PilotReplies.cs`](../../backend/Verity.Api.Tests/PilotReplies.cs) in the test project, so the product can't use it.

| File, for each request | Holds |
|---|---|
| `01-K6-first.body` | Exactly the bytes that came back, saved before anything reads them. Also errors and broken replies |
| `01-K6-first.txt` | The model's text by itself |
| `01-K6-first.json` | Case, use, model, number, time, duration, tokens, neurons, the rules it broke, and if it was usable |
| `report.md`, one for the run | Each question with what was expected, what came back and the difference: missing, entered twice, not offered, too many choices. Then the broken rules, if the correction helped, and why the result was refused |

**Where a fault points to.** The report checks some rules a second time, in its own way. If it finds the same fault, that points to the model. If it doesn't, that points to Verity's rule. It also shows faults in the form and in reading the reply. It is a hint, and a person decides. Verity's rules aren't changed or loosened by it.

**Already known about corrections:** they name places in a reply that the model doesn't get to see. [What that means for K6](#k6-once-more).

| | |
|---|---|
| **Place** | `~/verity-pilot-replies/`, a folder for each run. Not in Documents, which macOS can copy to iCloud |
| **Who can read it** | Only the owner's account: `0700` for folders, `0600` for files |
| **Git** | Refused inside a repository, and ignored by name as well |
| **Backups** | Left out of Time Machine. Other backup programs may not respect that |
| **Never in it** | Headers, the address, the account and the key. A reply that holds the account or the key isn't kept, and the pilot stops |
| **Only invented data** | A reply is kept only after its request was compared with the [table](#what-each-request-holds) |
| **Sent anywhere** | No. The record and the log don't hold replies either |
| **How long** | Until the fault is understood, and 30 days at most. After that, no new run starts before the old replies are deleted |

To delete all of them:

```bash
cd backend && dotnet test -- --explicit only --filter-method "*.Delete_kept_replies"
```

The files are then gone, but an SSD can still hold traces. FileVault protects those. **Not kept:** a reply over 256 KB, and the part that came before a lost connection or a timeout. Then the report says only that nothing came back.

### What the pilot can decide

**On 31 December 2026 it said "don't" for both models:** Gemma guessed, and [none of GLM's eight replies was valid](#both-models-on-31-december-2026). The first run had [ended after one case](#result-of-the-first-run).

**It can't pass a model.** The [pass marks](benchmark-plan.md#pass-marks) stay as approved, and need 60 and 90 replies. It can only show that the whole test makes no sense yet:

| | Go on to the whole benchmark | Don't |
|---|---|---|
| Marks without a margin: safety, wrong answers, guesses | None is broken | One is broken. In the whole test that would already be a fail |
| Structure | At most 1 first reply isn't valid | 2 or more, which the marks don't allow in the whole test either |
| Speed | At least one reply in each pilot meets its target (18 seconds, 8 seconds) | None does |
| Count | Fits with the account's page | Doesn't, or can't be compared |

The results are reported as measured, apart from all simulated numbers, and never count towards the 60 and 90. **No prompt is changed to suit these nine cases.** If one has to change, the benchmark needs new cases in their place.

### What the owner decided for the pilot

**Yes to all six,** on 29 December 2026.

| | Question | It was suggested |
|---|---|---|
| P1 | Will you open a free **Cloudflare** account, without a card and for nothing else, and accept its terms? Part of decision 5 | Yes |
| P2 | May the **4 cleaning texts** (8 requests at most) go to Cloudflare? Part of decision 2 | Yes |
| P3 | May the **5 Ask texts** (10 requests at most) go to Cloudflare? Part of decision 3 | Yes |
| P4 | Is it acceptable that Cloudflare chooses the **country**, and sees your home's internet address? Decision 6 | For invented data yes |
| P5 | May the code be changed for it: one [address, one key](#keys) and the program that plays the pilot? As a pull request of its own, without a key in it | Yes |
| P6 | **Reasoning off** for both models? It is on by default and uses up the same 1,500 or 3,000 tokens and the time. Off adds `"chat_template_kwargs":{"enable_thinking":false}` to each request, 49 bytes | **Off.** On, a reply could be cut off before it begins. It holds for the whole benchmark too |

## Test with invented data

**Needs level C.** The [benchmark plan](benchmark-plan.md) is approved, and its harness exists.

1. Freeze prompts, cases and settings, with their SHA-256.
2. The [first pilot](#the-first-pilot), which [stopped early](#result-of-the-first-run). The same for GPT-OSS later, with a yes of its own.
3. Every case in all its runs: 60 planned replies for cleaning and 90 for Ask, for each model.
4. The [pass marks](benchmark-plan.md#pass-marks) as they are. Security has no margin.
5. New cases from somebody who didn't write the rules.
6. The owner reads what code can't judge, and chooses or refuses.

What fake replies show is about Verity. It says nothing about a real model.

## Decisions

**Only the owner can make these.** The [review](provider-data-boundary-review.md#11-what-only-the-owner-can-decide) has the options and sources.

Each can be answered alone. "Suggested" is advice, not a choice made for the owner.

| | Decision | Suggested | Until then |
|---|---|---|---|
| 1 | May the adapters be written and tested against a stand-in on the same computer? No account, no key, nothing leaves | | **Yes, on 29 December 2026.** Done |
| 2 | May **cleaning sentences** from invented files go to Cloudflare? To Groq? | Yes to both, for the benchmark only | **For the pilot yes: 4 texts to Cloudflare.** Two were sent, and the pilot has ended. Otherwise nothing leaves |
| 3 | May **Ask terms** from invented questions go to Cloudflare? To Groq? | Yes to both, for the benchmark only | **For the pilot yes: 8 texts to Cloudflare.** All were sent, and the pilot has ended. Otherwise nothing leaves |
| 4 | May **explanation sentences** leave? | No. No model, no test, little use | Nothing leaves |
| 5 | Will the owner open the free accounts (for the pilot only Cloudflare), without a card, and check there: Nepal, the limits, zero retention at Groq? | Yes, as the next step | **Cloudflare yes, for the pilot.** At Groq not yet: [the steps](#setting-up-groq) |
| 6 | Is it acceptable that a free account can't choose the country? | For invented data yes | **For the pilot yes** |
| 7 | How are people told, and is a yes needed once, for each file or each time? | The two [drafts](#three-permissions), and each time the button is pressed. Before real data | They aren't asked, so AI stays off |
| 8 | How long are records and saved replies kept? | Before real data | No rule |
| 9 | Is $0 still the limit? | Yes | Yes |
| 10 | May real data ever leave? For each of the three uses and each provider | Decide after the benchmark | No |

## Order of work

Each step ends with a stop. None starts by itself.

1. **Done:** the owner answered decision 1.
2. **Done:** a switch for each use, the fixed list of models, both adapters, the pauses, and a shared count with its limits and pauses in the database. [What was tested](#what-was-tested).
3. **Repair the texts** on the website after the owner approved the [drafts](#three-permissions), and let the explanation button say what it does. The pilot doesn't need it.
4. **Done:** the owner answered [P1 to P6](#what-the-owner-decided-for-the-pilot), the code was changed, and the account at Cloudflare was opened.
5. **Begun, not finished: the [first pilot](#the-first-pilot).** It [stopped at its first case](#result-of-the-first-run). A third request showed [the fault](#k6-once-more), and the instructions are clearer now. On 31 December [neither model passed](#both-models-on-31-december-2026). Next, if the owner agrees: K6 once for [GPT-OSS at Groq](#gpt-oss-120b-at-groq), with zero retention on. Apart from that, the [new cases for Ask](#new-cases-for-ask).
6. **The benchmark,** within the daily stops.
7. **The owner reads the report** and chooses models, or none.
8. **Real data and a release** are separate decisions, with everything in the next section.

## Before a release

- Levels C and D were each allowed, and the models passed.
- The eight database changes of V3 were rehearsed on a copy, and a backup exists. They refuse every database without the mark for throwaway ones. `supabase db push` is never run from `v3-dev`.
- `VERITY_ALLOW_HOSTED=yes` is set only in the host, only at the release. Never on a developer's computer.
- The API goes first, then the website. AI stays off until V2's features were checked.
- The owner can see calls, failures and what is left of each allowance: [`scripts/ai_report.py`](../../scripts/ai_report.py).
- The batches on hold, the test batch and the waiting emails stay as they are.

The whole list: [Is V3 ready?](release-readiness.md)

## Known limits

- **A personal column with a harmless name can still give something away:** initials such as `SW` under `Region` are read as "south west", if no other value in the column shows that they are initials.
- **No complete detection** of names, medical codes or anything else. What isn't recognised is kept back, but something can be recognised wrongly.
- **What is open still says something:** which questions a file raises, and whether at least half of a column fits. Between two uploads such a sentence can appear or disappear.
- **The shape of a question leaves,** and so do its time and length.
- **Exact numbers about small groups stay visible to the person** whose data it is. That was decided so.
- **It costs some help.** Codes with digits, unlisted places, other languages and uncertain limits get no AI. The [counts](privacy.md#results) are on the privacy page.
- **The rules and nearly all tests have the same author.**
- **A provider's page is a promise, not a proof.** Verity can't see what a company keeps, or if a setting there is still on.
