# V3 architecture

> [!IMPORTANT]
> **The [AI gateway](#ai-gateway), the [cleaning suggestions](#cleaning-suggestions), their place in the [plan](#cleaning-agent), the [explanations](#explanations) and the [Ask agent](#ask-agent) are built, without a provider and switched off.** What could leave, and to whom, is in a [review of its own](provider-data-boundary-review.md). Everything else here is a plan, and V2 uses no AI. For what is live today, read the [current architecture](../learn/technical/architecture.md). For the order of the work, read the [roadmap](roadmap.md).

[The main rule](#the-main-rule) · [The parts](#the-parts) · [AI gateway](#ai-gateway) · [Development database](#development-database) · [Cleaning suggestions](#cleaning-suggestions) · [Cleaning agent](#cleaning-agent) · [Ask agent](#ask-agent) · [Tools](#tools) · [What stays as it is](#what-stays-as-it-is) · [Security and privacy](#security-and-privacy) · [Testing](#testing) · [Not in V3](#not-in-v3)

## The main rule

**The model returns data that Verity checks. It never returns something Verity runs.**

**Why both models failed, and which smaller contracts could replace today's,** is in the [reassessment](architecture-reassessment.md). **What the cleaning steps are, how well they do on messy files and how to add one,** is in [cleaning steps](transformations.md). It also says why no AI framework is used.

V2 already has the structures this needs: a fixed set of 14 cleaning operations (19 in V3), plans with a fingerprint, and a typed query for Ask. A model fills them in. The checks behind them stay.

## The parts

```mermaid
flowchart TB
    W["Website<br/>no AI key"] --> API
    subgraph API["ASP.NET Core API"]
        CP["Cleaning planner"] --> GW["AI gateway"]
        AA["Ask agent"] --> GW
        EX["Explainer"] --> GW
        AA -->|"checked plan"| V["Runner: read only,<br/>checks from V2"]
    end
    GW -->|"as little as possible"| M["AI provider<br/>not chosen"]
    V --> RO[("Approved data<br/>read-only")]
    CP --> SG[("Suggestions")]
    SG --> PW["Prepare worker, no AI<br/>checks again, writes the plan"]
    PW --> H1{{"Decision 1: the plan"}}
    H1 --> SB["Clean in the sandbox"]
    SB --> H2{{"Decision 2: the cleaned files"}}
    H2 --> GX["Great Expectations"]
    GX --> H3{{"Decision 3: load"}}
    H3 --> LW["Load worker"]
```

The API and the workers still meet only in the database. The workers get no AI key and no AI client.

## AI gateway

One module in the API makes every call to a model. The cleaning planner, the Ask agent and the explainer share it. The website and the workers never call a model.

**M1 built the gateway, M2 its first user,** the [cleaning suggestions](#cleaning-suggestions), **and M4 the second,** the [explanations](#explanations). It can't reach a model: the two [adapters](ai-provider-integration-readiness.md#the-adapters) are written, but nothing connects them.

| Concern | Built | Still to come |
|---|---|---|
| Provider | A small interface, [`IAiProvider`](../../backend/Verity.Api/Infrastructure/IAiProvider.cs). Behind it are [two adapters](../../backend/Verity.Api/Infrastructure/ChatProvider.cs), which accept only an address on the same computer, and a fake in the test project | A connection, once the owner approves it |
| Request | [`AiRequest`](../../backend/Verity.Api/Application/AiGateway.cs): purpose, batch and checked data. The gateway itself takes the instructions and their version by purpose, so a caller can't put anything into them. At most 20,000 characters. Prompts are files in the repository. The data must come from the [privacy filter](privacy.md), or the call is refused before it is recorded | |
| Reply | Must match the expected structure exactly. An unknown, missing or repeated field is refused. One correction, then the second model once, then it stops | |
| Failure | A reason instead of an answer, after 20 seconds at the latest. The provider's own words are never logged | The V2 way without AI, in each feature |
| Cost | 50 calls for each person and day (UTC), counted in the database. Four attempts for each preparation. A [shared count](ai-provider-integration-readiness.md#one-allowance-for-everybody) for each provider, also in the database | Three calls and 30 seconds for [one question](#ask-agent) |
| Switch | [One for each use](ai-provider-integration-readiness.md#switches). Anything but `true` means off | |
| Record | One row for each call in `app.ai_calls` | A page that shows it |
| New model | | Only after it passes the [evaluation](#testing) |

### What happens in a call

1. **Is it on?** Without `true` in the switch of this use it stops here. If it is on but has no model, it also stops, and the log says why. The rest of the API keeps working.
2. **May this person do it, and is there room today?** The database decides both, writes the record and [reserves room at the provider](ai-provider-integration-readiness.md#one-allowance-for-everybody), all or nothing. A call for cleaning or an explanation needs a batch of one's own. A call for Ask has none. Calls at the same moment wait for each other, so together they can't pass the limit.
3. **Ask the provider,** without holding a database connection.
4. **Check the reply** and complete the record.

If the record or the reservation can't be written, the model isn't asked. Every call that began counts towards the limit, also a failed one. If the API stops during a call, the record stays without an outcome, and still counts.

| The record holds | It never holds |
|---|---|
| Person, purpose, batch, provider, model, prompt version, times, tokens, outcome, and an id shared by all calls for one request | The question, the prompt, file contents, the reply, an error message or a key |

Refused calls aren't in the record, because no model was asked. The model is recorded under the provider's exact name, such as `@cf/zai-org/glm-4.7-flash`. The table refuses a malformed name, and then nobody is asked. The table is protected like the others: people can read only their own rows, only two database functions can write, and the workers have no access.

## A person's yes

Three things must be true before a call starts, and none of them stands for another: the owner switched the use on, a provider is connected, and **this person allowed exactly this use, provider and model.**

- **The texts** are in `app.ai_notices`. Only a database change can write there, and it is **empty until the owner approves the words**. Without a text there is nothing to allow, so nothing can be sent.
- **The yes** is in `app.ai_permissions`: who, which text, since when, and when it was taken back.
- **`app.start_ai_call` checks it for every call,** also for a correction and for the second model. A new text, provider or model needs a new yes. Taking it back stops the next call.
- **Without a yes,** the API answers `ai_not_allowed` or `no_permission`, and nothing is sent, counted or recorded. Everything that needs no AI works as before.

A person sees the text and allows it where the AI would be used, on the plan page and in Ask, and can take it back there. A batch asks only while it has open questions, so the Activity page also lists everything a person allowed or took back, with the time, and it can be taken back there at any time. The model and its provider stand above each text. If the [filter](privacy.md) leaves nothing to ask about, the plan page says so and lists what was kept back. AI can be asked only after a yes to the model that is asked first. A yes to the second one alone opens nothing.

## Development database

V3 has eight database changes, [`20261229090000_ai_calls.sql`](../../supabase/migrations/20261229090000_ai_calls.sql), [`20261230090000_suggestions.sql`](../../supabase/migrations/20261230090000_suggestions.sql), [`20261231090000_ai_model_names.sql`](../../supabase/migrations/20261231090000_ai_model_names.sql), [`20270101090000_planned_suggestions.sql`](../../supabase/migrations/20270101090000_planned_suggestions.sql), [`20270102090000_explanations.sql`](../../supabase/migrations/20270102090000_explanations.sql), [`20270103090000_ai_quota.sql`](../../supabase/migrations/20270103090000_ai_quota.sql), [`20270104090000_ai_quota_limits.sql`](../../supabase/migrations/20270104090000_ai_quota_limits.sql) and [`20270105090000_ai_permissions.sql`](../../supabase/migrations/20270105090000_ai_permissions.sql), and **none is on the live database**. V3 is built and tested against a temporary database in Docker:

```bash
./scripts/test_db.sh
```

It starts an empty PostgreSQL of the same version as the live one, applies every migration, runs the tests and deletes it again. It listens only on your computer, with made-up passwords, and reads no `.env`. It has no Supabase sign-in or storage, so the tests replace those.

To try V3 by hand, start the [local test data](../development.md) and then the API against it:

```bash
./scripts/workers.sh start
```

```bash
./scripts/workers.sh api
```

Five things keep V3 away from the live database, and each one stops when it isn't sure:

| Where | What it refuses |
|---|---|
| The V3 migrations | Any database without the mark `verity.disposable`. Only `setup_test_db.sh` sets it. **Never set it on the live database** |
| The API, whatever its environment is called | A database or storage address that isn't on this computer. Only `VERITY_ALLOW_HOSTED=yes` as a real setting lifts this, never a line in `.env`, and in development nothing does |
| The four setup scripts, such as `hold_batch.py` | To start at all without `VERITY_ALLOW_HOSTED=yes` in front of the command |
| The API and worker tests | Any test database that isn't on this computer |
| `workers.sh` | It never reads the database address in `.env` |

> [!WARNING]
> - These stop mistakes, not somebody who sets `VERITY_ALLOW_HOSTED=yes` on purpose. A tunnel to another computer also looks local.
> - Sign-in is the exception: `workers.sh api` still uses the hosted sign-in address and its public key.
> - **Releasing V3 needs two more steps, each approved by the owner:** remove the mark from its migrations, and set `VERITY_ALLOW_HOSTED=yes` in Render. Without the setting, the new API stops at its start. V2 needs neither.

## Cleaning suggestions

**Built in M2, and invisible while there is no provider.** The Prepare worker measures the files and asks its questions, as in V2. Then AI may suggest answers to exactly those questions.

```mermaid
flowchart LR
    Q["Questions and measurements<br/>from V2"] --> F["Summary<br/>only Verity's own sentences"]
    F --> G["AI gateway"]
    G --> C{"Check the reply"}
    C -->|"wrong, first time"| G
    C -->|"wrong again"| N["No suggestions"]
    C -->|"right"| S[("Saved, and shown<br/>with evidence")]
    S --> P{{"The person uses one,<br/>or answers alone"}}
    P --> A["The same answer as in V2"]
```

**What leaves.** The filter doesn't look for personal details. It works the other way round, and lets through only what it knows:

| Leaves | Stays |
|---|---|
| How dates and numbers are written, and whether most rows of a column look like a field | Rows, ids, dates, amounts, and **every count,** also rounded or as a share |
| What a column's name is about, in [29 topics](../../backend/Verity.Api/Application/DataSummary.cs) and always in the same order. The column itself is called `c3` | The name itself, and a whole column if its name points to a person, a contact, an official number, health or free text, also after a person picked it by hand |
| What Verity reads in a value: `NW` becomes "north west". Only for 5 rows or more, and only if the file's own column name says that it holds this field | The value as it is written, every code with a digit, and everything Verity can't read. A plain word such as `Eastern` leaves as the same word |

If a model chose between columns it was told exactly the same about, the page says that this is a guess and names the others. If the person then gives the same answer, the plan keeps that note: it stands above the plan, in the last question before the approval, and above the result. The person still sees the names, values and exact counts of their file. Verity turns a suggested meaning back into the values of the file after the reply was checked.

Then a second check reads the finished text, and the gateway refuses anything that didn't pass. No filter finds everything. The whole way of the data, the tests and the limits are on the [privacy page](privacy.md).

**The prompt** is a file with a version. There are two:

| If the open questions are | Prompt | The model returns |
|---|---|---|
| All about columns | [`cleaning-columns-2`](../../backend/Verity.Api/Prompts/cleaning-columns-2.md) | For each question a column or "unclear", and nothing else |
| About dates, numbers, ids or values | [`cleaning-suggestions-4`](../../backend/Verity.Api/Prompts/cleaning-suggestions-4.md) | The longer form with reasons, evidence and confidence |

For columns, Verity first settles what only one choice fits or is [named like](models.md#what-needs-no-model), and leaves open what nothing can tell apart. The page names these columns. If nothing is left, no model is asked. Verity adds the evidence itself, and there is no correction.

Both prompts say that the input is data and never an instruction. Hidden commands should fail at the filter first. If one got through, the reply could still hold only what the check allows.

**The check** refuses the whole reply if one part is wrong: a question, column, value, meaning or operation that wasn't offered, a contradiction, evidence that doesn't exist or is about something else, or text that looks like code, SQL or a link. The model can name 8 known operations. It can't describe a new one. For a column, Verity also asks [if its name speaks for the field](suggestion-checks.md): if not, the question stays open, and if the name says more, a warning stands beside the suggestion.

**The page** shows what Verity measured as evidence, never the model's own claim of it. Confidence is labelled as the model's estimate. Nothing is selected in advance, and an answer the person already gave is never replaced. Suggestions from a test say that no AI was asked.

**The record** is one row in `app.suggestions`: run, versions of prompt and structure, a fingerprint of the summary, state, times and the checked reply. The summary itself isn't kept. A run belongs to one batch and its exact files, so other files can never show old suggestions.

There is no new decision. The three human decisions, the plan, its operations and the workers are unchanged. How it was measured: [M2 without a model](evaluation-m2.md).

## Cleaning agent

```mermaid
sequenceDiagram
    participant P as Person
    participant A as API and gateway
    participant D as Database
    participant W as Prepare worker
    W->>D: Measure the files, then wait
    P->>A: Ask for AI suggestions
    A->>A: Make a short summary, call the model, check the reply
    A->>D: Save the suggestions
    A-->>P: Show questions and suggestions
    P->>A: Answer
    W->>D: Check the suggestions again, write the plan
    P->>A: Decision 1: approve this exact plan
    W->>W: Clean in the sandbox
```

**Built in M3, without a provider.** There is one plan, the one V2 already uses. The model never writes it and never sees it.

**A suggestion decides nothing.** The person answers, and the fixed code of V2 turns the answers into rules. With the same answers, the rules and the cleaned files are the same with and without suggestions. A test cleans a whole batch both ways and compares the files.

**The plan also remembers what was suggested,** in a part called `suggested`. Without suggestions it isn't there, and the plan is exactly V2's.

| In the plan | From |
|---|---|
| Version, batch, revision, fingerprints of the files, rules in their order, parameters, expected counts, checks | V2 |
| For each suggested answer: the question, the operation, the answer, what it does, the reason, the model's own estimate, what Verity measured (never sent) | The checked reply |
| What became of it: used, answered differently or not answered, the version of the person's answer, and the steps that came from it | The worker |
| What the model found unclear or unusual | The checked reply |
| Provider, model, versions of prompt and structure, and the id of the suggestion | The record of the call |

**The worker checks again,** because it trusts nobody. A suggestion must be about a question that still applies, give an answer that this question offers, and name the operation behind it. If one entry doesn't fit, all are left out, and the plan is written without them.

**What a plan may hold.** Before a plan is saved, and again before an approved one runs, the worker checks that it has only the 19 known operations, exactly their own parameters, files of this batch, columns that exist, allowed values and the right order. Otherwise nothing runs. Code, SQL or a new operation has no place in it.

**When something changes.** The fingerprint covers the whole plan with its suggestions, and the approval is for that fingerprint. A new answer takes the approval away and leads to a new version that needs its own. After new files, or new measurements, old suggestions don't appear any more. All of this holds in the database, not only on the page.

**If an operation is missing,** the model can say so. A developer then writes and tests a new one. **Going on without AI** is always possible: answer the questions.

Known limit: codes with a digit, such as `01`, get no suggestions.

Example: a column holds `N`, `S`, `E` and `W`. V2 asks about each one alone. A suggestion asks one question: "Do these mean North, South, East and West?" The person still decides.

Later, the agent may ask for extra measurements from a fixed list, for two rounds at most, before it suggests a plan.

## Explanations

**Built in M4.** The page now says what a result means: why rows were set aside, what was changed, which check didn't pass, and what a person can do. **Verity writes this itself, by fixed rules. It needs no AI.**

| Question | Answered from |
|---|---|
| Why was a row set aside? | The reason the worker saved, with its count, and the columns where the measurements found it |
| Which check didn't pass? | The saved checks of the last result that failed one, also after a repair made a better one |
| What was changed? | The steps of the plan and how many values each one changed. The rows below still show each value before and after |
| What can I do? | A fixed sentence for each reason, in three groups: your answer may help, only the original record can tell, nothing to do |

Each fact names the place its number was saved, such as `manifest.totals.customers.reasons.missing`. Verity never says why a value is missing. It can't know.

**The website shows only Verity's own words.** The API can still ask an AI to say the same facts in plainer words, but no model is chosen for it and nothing on the website asks for it. These are its rules:

- **It gets** the facts without any value or number: "Some rows in customers (age) were set aside". It isn't told about fewer than 5 rows. A second check knows only the words Verity itself can write.
- **It returns** up to 6 short texts, each with the ids of its facts and their kind.
- **The check** allows a text only the words of the facts it names and about 80 small joining words. So there is no word for a cause, the weather, a customer's behaviour, "not", "all" or "approved". A text about another file, another number or another kind of fact is refused, and then everything in the reply is.
- **If that fails twice,** or there is no provider, the facts are the answer.
- **Nothing is saved** except the record of the call. A plan, an answer or a decision can't come from it.

Two limits. A list of words can't judge a sentence: allowed words can still be put together in a misleading way. That's why the facts stay beside it and the page says that they are right. And a row with two problems counts only under the first one, as in V2.

The code is in [`Explanations.cs`](../../backend/Verity.Api/Application/Explanations.cs), the prompt in [`explanations-2.md`](../../backend/Verity.Api/Prompts/explanations-2.md).

## Ask agent

**The model plans. It never sees a result, and it never sees the person's own words.**

```mermaid
flowchart TB
    Q["Question"] --> R{"Do the fixed rules<br/>understand it?"}
    R -->|yes| D["Answer as in V2, without AI"]
    R -->|no| B{"Does the person<br/>press Ask AI?"}
    B -->|yes| O{"Can Verity take it apart<br/>into fixed terms?"}
    O -->|"no"| N["Says why. Nothing is sent"]
    O -->|"several meanings"| C["Offers meanings. Nothing is sent"]
    O -->|yes| F{"How many meanings does<br/>Verity's own search find?"}
    F -->|"one"| X
    F -->|"none"| H["Offers the numbers it names.<br/>Nothing is sent"]
    F -->|"several"| P["AskPlanner"]
    P <-->|"fixed terms out, a plan back"| M["AI provider<br/>not chosen"]
    P -->|"checked plan"| X["AskRunner"]
    X <--> DB[("This person's data,<br/>read-only login")]
    X --> A["Answer with exact numbers,<br/>in Verity's words"]
```

**Built, and switched off.** There is no provider, so the button isn't on the page, and Ask works as in V2. Everything below was tested with fake replies. How good a real model would plan hasn't been measured.

**Most questions never reach a model.** Verity tries every [recipe](../../backend/Verity.Api/Application/Agent/AskRecipe.cs) about what the question names, and keeps those that pass the same checks that a model's plan has to pass. That takes about a hundredth of a second.

| Meanings that pass | What happens |
|---|---|
| One | It is the answer. No model is asked, and no permission is needed |
| None | No model's plan could pass either. The person can [choose a number](#choices-without-a-model) |
| Several, as in "What are the claim amounts by region?" | A model may choose, if the person allowed it |

So a model can only choose between meanings that Verity found itself. Whether that is worth a model is [open](next-evaluation.md#why-ask-gets-no-request). The button still needs AI to be on, so today nothing of this is visible to anybody.

**Four parts, and one direction.** Results come after the last call to a model, and nothing leads back.

| Part | Does | Can't reach |
|---|---|---|
| [`AskOutline`](../../backend/Verity.Api/Application/Agent/AskOutline.cs) | Turns a question into a list of parts from closed lists, or stops | A model, or the database |
| [`AskFilters`](../../backend/Verity.Api/Application/Agent/AskFilters.cs) | Keeps the limits of the question, such as a region or a year, and adds them to the plan | A model. Only names such as `a1` go there |
| [`AskPlanner`](../../backend/Verity.Api/Application/Agent/AskPlanner.cs) | Sends the parts, and checks the plan that comes back | The database, any result, and the class that has them |
| [`AskRunner`](../../backend/Verity.Api/Application/Agent/AskRunner.cs) | Runs the checked plan and writes the answer | A model, or the gateway |

[`AskAgent`](../../backend/Verity.Api/Application/Agent/AskAgent.cs) calls them in this order. A test reads the compiled code and fails if the planner ever mentions a type that can hold a result.

**What the model gets,** all of it, besides fixed instructions:

```json
{"question":[{"kind":"link","is":"which"},{"kind":"group","is":"region"},{"kind":"link","is":"with"},
 {"kind":"record","is":"claims"},{"kind":"compare","is":"above_average"}]}
```

This was "Which regions have claims above the average?" If the question has a limit, the model isn't told. If it compares two, it gets names, such as `a1` and `a2`. The [privacy page](privacy.md#ask) says more.

**What it returns is a recipe:** one of a few kinds of answer, one or two things to measure, and a group, all from [short lists](../../backend/Verity.Api/Application/Agent/AskRecipe.cs). It has no field for text or for a number.

```json
{"version":1,"shape":"where_above_average","first":"count_claims","second":null,"group":"region"}
```

**Verity turns it into a plan, complete from the start:**

- **Up to 5 calls,** each a typed query without limits or a calculation, from fixed lists. Never SQL. Verity writes the SQL and checks it as it does today.
- **One kind of conclusion,** such as "highest group", "more than" or "rose or fell", and which results it is about. There is no field for text or for a number about the data.
- **Or no plan,** if the recipe says that the data can't answer. The older form could also ask back with queries to choose from, and name one of four reasons. The recipe can't. [Verity offers choices itself](#choices-without-a-model).

**Steps that depend on each other** stay possible, because a plan can name a result it doesn't know: "claims above the average amount" is a query for the average, `r1`, and one with "over `r1`". Verity puts the number in. `r1.top` stands for the group with the highest number.

**A plan with the right form can still answer another question.** So Verity works out from the parts what the question asks for, and refuses a plan that doesn't fit. [`AskIntent`](../../backend/Verity.Api/Application/Agent/AskIntent.cs) uses only the parts that the model gets too, so nothing more leaves.

| Refused | Example |
|---|---|
| The wrong way around | "less than" for "more than", also with the two sides swapped |
| Another calculation | A total for an average, a count for an amount, the median where the average was asked for |
| Another kind of answer | A list for a question about a change, a share or a difference that nobody asked for, or two numbers without the difference that was asked for |
| Part of the question left out, or a step that nobody needs | One of two sides, or a third query |

What the parts don't settle isn't refused.

**Small repairs that can't change the meaning.** If the question asks for a difference and the recipe lists two numbers, Verity adds the difference. If it asks for two numbers and the recipe adds a difference, Verity leaves it out. "Which region has the most" gets the name of the region, not only a list. The same measure named twice counts once.

**How well this check tells right from wrong,** on 31 December 2026. For each question there is one right recipe, and a program tried every other one that can be written. No model took part.

| Questions | Different plans | Right ones refused | Wrong ones accepted | Not sent at all |
|---|---|---|---|---|
| 36, used to build it | 809,175 | 0 of 45 | 0 | 0 |
| 40 unseen, **first run** | 1,032,012 | **3 of 49** | **57,** 48 of them for one question | 2 |
| The same 40, after the causes were fixed | 840,828 | 0 of 49 | 0 | 2 |
| **40 others, unseen, only run** | 821,991 | **1 of 47** | **0** | **4** |

- **The last line is the one that counts** for this check. On that day nothing was changed after it, although it showed one fault: "Do customers in the North have a higher average age than customers in the South?" gets no answer. That was fixed on 1 January 2027, so now it is 0 of 48 refused and 3 not sent.
- **"Not sent" is a safe stop,** but a question without an answer. Two are about a change "from 2022 to 2023", one has the word "open", and one gets two meanings to choose from.
- "Right" means the same as the question, not only the same number by chance. A plan and its mirror image, such as "A is more than B" and "B is less than A", both count as right.
- The same person wrote the questions, the right recipes and the check. The sets are in [`MeaningTests`](../../backend/Verity.Api.Tests/Benchmark/MeaningTests.cs).

On the 30 questions of the [benchmark](benchmark-plan.md) that need a plan, 36 plans pass now and all 36 give the right answer. It was 36 of 41. On the 12 of the last comparison it is 19 of 19, and was 19 of 31.

**The whole way without a model, on 1 January 2027.** 50 new questions were frozen and committed before their only run. 40 have one answer. 10 don't, such as "Which region is the most profitable?"

| | One answer: right | Wrong | Several meanings | Stopped | No single answer: answered anyway |
|---|---|---|---|---|---|
| **First run, unseen** | **24 of 40** | **1** | 6 | 9 | **1 of 10** |
| After six causes were fixed | 34 of 40 | 0 | 2 | 4 | 1 of 10 |

- **24 of 40 is the honest number.** The second line shows repairs, and nothing about new questions.
- **The wrong one** showed two totals for "How much bigger is …" and left out the difference.
- **The one answered anyway** is "What is the typical claim amount?" Verity shows the average and the median, both with their names.
- **Some stops are right.** "How did the number of policies change from 2022 to 2023?" could mean started, ended or in force. Verity now says that it needs to know which date.
- The set is [`ask-meaning-third.json`](../../backend/Verity.Api.Tests/Benchmark/ask-meaning-third.json). The same author wrote questions, answers and rules.

### Choices without a model

The model can't ask back any more, because a list of queries from a model was the part of the old form that went wrong most easily. Verity offers choices by itself:

| When | What the person can choose |
|---|---|
| A word has several meanings | One of the meanings. Nothing is sent |
| Nothing that the question could mean passes the checks, the model's plan is refused, no model answers, or it says that the data can't answer | Up to 4 numbers that the question names, each with its limits and its group. Ask answers the chosen one by its fixed rules |

These come from the question's own parts and never from a model, and the page doesn't show them as the answer. **What is lost:** a model could suggest a reading that isn't in the words of the question. Verity can't.

**Verity writes the answer** from the results, by fixed rules. Each number comes from a query or calculation shown below it.

| Case | What the answer does |
|---|---|
| Two groups share the first place | Names both, and picks none |
| Numbers are equal | "The same", neither more nor a change |
| A number is missing | Says so. It never becomes 0. Only a complete count can say that a group has none |
| A part of a percentage is missing or zero | No number |
| The table was cut off | No highest or lowest group |
| A plan names a limit that isn't there, or leaves one out | Nothing runs |
| An earlier step has no single result | Stops, and says so |

**The plan must be about the question.** Verity compares what the plan measures, counts and groups by with the parts of the question. If something was added or left out, the plan is refused. What it can't settle from the parts, it leaves to the person.

**Limits:** one plan, 5 calls, 30 seconds. There is no correction, because the prompt was never tried with one. The first query runs after the last reply, so nothing about the data can be in it. A failed query ends the question, and no model hears of it.

**One second model at most.** If the first one fails, the second gets the same outline once. Then the question ends. A provider that isn't in the route is never asked.

### When a second model may stand in

**Proposed on 31 December 2026, not decided.** A second model stands in for a provider that can't answer, not for a model that answered wrongly. Otherwise two weak models get two chances to pass the same check by luck. Nothing is connected, so no person is affected by either way.

| What happened to the first model | Today, in tests | Proposed |
|---|---|---|
| Can't be reached, server error, busy, too slow | Second model | The same |
| Its limit is used up, or it pauses | Second model | The same |
| **The reply breaks the form or a rule** | One correction, or none for columns and Ask. Then the second model | The same, **then the end.** V2 answers |
| The reply is valid and wrong | Nobody can tell. The person sees the queries and suggestions, and decides | The same |
| Key rejected, request refused or not accepted | End | The same |
| No permission, own limit, privacy check, too large, switched off | End | The same |

In both ways the second model needs a permission, a reservation and a record of its own, gets the same request and nothing about the first reply, and has to pass the same check. Nobody goes back to the first. [`AskFormTests`](../../backend/Verity.Api.Tests/AskFormTests.cs) plays both ways with fake models. In the code it is `secondAfterBadReply` in [`AiTalk.cs`](../../backend/Verity.Api/Application/AiTalk.cs), and nothing uses the proposed way.

**No forecasts and no causes.** Verity refuses both before anything is sent. When a policy ends is recorded, so that is [no forecast](../learn/technical/ask.md#forecasts).

**What it can still get wrong:** a model can misread a question and choose a query that answers a different one. The numbers are then right for that query. The check above finds most of these mistakes, and nobody can promise all. So each query stands beside its result in plain words, and the page asks the person to check that it is what they meant.

**What this costs,** compared with the agent that saw rounded results:

- The model can't look at a result and then choose what to do next. Only the references above exist.
- Answers use Verity's sentences, which are plainer than a model's.
- Questions with a word that Verity doesn't know, or with a limit that could belong to two things, get no AI at all. [How many that are](privacy.md#ask-1).

Neither the question nor the answer is saved. The record of calls has only the time, model, length and result. The instructions are in [`ask-recipe-2.md`](../../backend/Verity.Api/Prompts/ask-recipe-2.md). The older [`ask-agent-4.md`](../../backend/Verity.Api/Prompts/ask-agent-4.md), where the model writes the whole plan and may correct it once, stays as the way back, and only tests can switch to it. Tests: [`NewFormsTests`](../../backend/Verity.Api.Tests/NewFormsTests.cs), [`AskFilterTests`](../../backend/Verity.Api.Tests/AskFilterTests.cs), [`AskBoundaryTests`](../../backend/Verity.Api.Tests/AskBoundaryTests.cs), [`AskOutlineTests`](../../backend/Verity.Api.Tests/AskOutlineTests.cs), [`AskRunnerTests`](../../backend/Verity.Api.Tests/AskRunnerTests.cs) and [`AskAgentTests`](../../backend/Verity.Api.Tests/AskAgentTests.cs).

## Tools

| Tool | Does | Changes anything? |
|---|---|---|
| `run_query` | Takes a typed query and returns totals **to Verity,** never to the model | No |
| `calculate` | A difference, a change in percent, a share, or the average of all groups | No |

These are names in a plan. Verity runs them after the model is done. The fields a plan may use stand in the instructions, so that needs no tool. The cleaning planner has no tools: its reply is a list of suggestions, saved for one batch.

There is **no tool** to approve, reject, hold, release, load, send an email or change the state of a batch. The batch and the person come from the signed-in session, never from the model.

## What stays as it is

V3 may add to these, but not weaken them:

- the three human decisions, each for one exact fingerprint and enforced by the database
- Great Expectations only after the second decision, and its result as the authority
- only approved results are loaded, completely or not at all
- the prepare, load and email workers, bound to the batch they claimed
- the sandbox without network or secrets
- each person sees only their own data, and Ask uses a login that can only read
- batches on hold

## Security and privacy

| Risk | Answer |
|---|---|
| Instructions hidden in a file | File contents are data. Only a filtered summary is sent, and the model has no powerful tool. In Ask, no text of the person leaves, so an order in a question can't either |
| Personal details reach a provider | Invented data only, as little as possible, and [two checks](privacy.md) first: a filter for files, and fixed terms in place of a question in Ask. A model for Ask gets no result at all. **No filter finds everything,** so the provider's terms matter |
| A wrong suggestion | Checked by code, then by a person, then by the final checks. Suggestions are never selected in advance |
| Someone else's batch | Row-level security, also for new tables. For Ask, the gateway also refuses input that belongs to another person |
| Endless calls or cost | A daily limit in the database, limits for each question, and the switch |
| A leaked key | Kept only by the API's host. Never in the code, the browser or a log |
| A result nobody can repeat | The suggestion itself is saved. A repeated run uses the saved plan and doesn't ask the model again |

## Testing

All of it uses invented data. V2's own results are in the [baseline](evaluation-baseline.md).

1. **After every push:** a fake model with fixed replies. No network, key or cost.
2. **After every push:** attacks and failures, such as hidden instructions, broken replies, invented columns, other people's batches, attempts to approve or write, and a provider that doesn't answer.
3. **By hand:** a real model against a fixed set of files and questions, compared with V2. Some cases are kept apart and never used while writing prompts. The [benchmark plan](benchmark-plan.md) fixes them, with the [approved pass marks](benchmark-plan.md#pass-marks). Its harness is built, and has [only played fake replies](benchmark-simulation.md) so far. A separate [first pilot](ai-provider-integration-readiness.md#result-of-the-first-run) asked one real model about one invented case, and got no usable reply.

V3 may be released only if it has no unsupported number, no way around a permission or decision, no worse result than V2 where V2 already works, and a measured gain where V2 doesn't.

## Not in V3

- **Code written by AI.** The model only chooses from known operations. Anything more needs a design and an approval of its own.
- Other subjects than customers, policies and claims.
- SQL written by a model.
- AI that approves or loads.
- Paid services. The budget is zero.
