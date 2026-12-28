# V3 architecture

> [!IMPORTANT]
> **The [AI gateway](#ai-gateway), the [cleaning suggestions](#cleaning-suggestions), their place in the [plan](#cleaning-agent), the [explanations](#explanations) and the [Ask agent](#ask-agent) are built, without a provider and switched off.** What could leave, and to whom, is in a [review of its own](provider-data-boundary-review.md). Everything else here is a plan, and V2 uses no AI. For what is live today, read the [current architecture](../learn/technical/architecture.md). For the order of the work, read the [roadmap](roadmap.md).

[The main rule](#the-main-rule) · [The parts](#the-parts) · [AI gateway](#ai-gateway) · [Development database](#development-database) · [Cleaning suggestions](#cleaning-suggestions) · [Cleaning agent](#cleaning-agent) · [Ask agent](#ask-agent) · [Tools](#tools) · [What stays as it is](#what-stays-as-it-is) · [Security and privacy](#security-and-privacy) · [Testing](#testing) · [Not in V3](#not-in-v3)

## The main rule

**The model returns data that Verity checks. It never returns something Verity runs.**

V2 already has the structures this needs: a fixed set of 14 cleaning operations, plans with a fingerprint, and a typed query for Ask. A model fills them in. The checks behind them stay.

## The parts

```mermaid
flowchart TB
    W["Website<br/>no AI key"] --> API
    subgraph API["ASP.NET Core API"]
        CP["Cleaning planner"] --> GW["AI gateway"]
        AA["Ask agent"] --> GW
        EX["Explainer"] --> GW
        AA --> TR["Tools: read or suggest only"]
        TR --> V["Checks from V2"]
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

**M1 built the gateway, M2 its first user,** the [cleaning suggestions](#cleaning-suggestions), **and M4 the second,** the [explanations](#explanations). It can't reach a model, because no provider exists.

| Concern | Built | Still to come |
|---|---|---|
| Provider | A small interface, [`IAiProvider`](../../backend/Verity.Api/Infrastructure/IAiProvider.cs). The only class behind it is a fake in the test project | A real one, once the owner approves it |
| Request | [`AiRequest`](../../backend/Verity.Api/Application/AiGateway.cs): purpose, batch, instructions and their version. The data is kept apart from the instructions. At most 20,000 characters. Prompts are files in the repository. The data must come from the [privacy filter](privacy.md), or the call is refused before it is recorded | |
| Reply | Must match the expected structure exactly. An unknown, missing or repeated field is refused. One correction, then it stops | |
| Failure | A reason instead of an answer, after 20 seconds at the latest. The provider's own words are never logged | The V2 way without AI, in each feature |
| Cost | 50 calls for each person and day (UTC), counted in the database. Four attempts for each preparation | Three calls and 30 seconds for [one question](#ask-agent) |
| Switch | `AI_ENABLED`. Anything but `true` means off | |
| Record | One row for each call in `app.ai_calls` | A page that shows it |
| New model | | Only after it passes the [evaluation](#testing) |

### What happens in a call

1. **Is it on?** Without `AI_ENABLED=true` it stops here. If the switch is on but no provider exists, it also stops, and the log says why. The rest of the API keeps working.
2. **May this person do it, and is there room today?** The database decides both and writes the record. A call for cleaning or an explanation needs a batch of one's own. A call for Ask has none. Calls at the same moment wait for each other, so together they can't pass the limit.
3. **Ask the provider,** without holding a database connection.
4. **Check the reply** and complete the record.

If the record can't be written, the model isn't asked. Every call that began counts towards the limit, also a failed one. If the API stops during a call, the record stays without an outcome, and still counts.

| The record holds | It never holds |
|---|---|
| Person, purpose, batch, provider, model, prompt version, times, tokens, outcome, and an id shared by all calls for one request | The question, the prompt, file contents, the reply, an error message or a key |

Refused calls aren't in the record, because no model was asked. The model is recorded under the provider's exact name, such as `@cf/zai-org/glm-4.7-flash`. The table refuses a malformed name, and then nobody is asked. The table is protected like the others: people can read only their own rows, only two database functions can write, and the workers have no access.

## Development database

V3 has five database changes, [`20261229090000_ai_calls.sql`](../../supabase/migrations/20261229090000_ai_calls.sql), [`20261230090000_suggestions.sql`](../../supabase/migrations/20261230090000_suggestions.sql), [`20261231090000_ai_model_names.sql`](../../supabase/migrations/20261231090000_ai_model_names.sql), [`20270101090000_planned_suggestions.sql`](../../supabase/migrations/20270101090000_planned_suggestions.sql) and [`20270102090000_explanations.sql`](../../supabase/migrations/20270102090000_explanations.sql), and **none is on the live database**. V3 is built and tested against a temporary database in Docker:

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
    Q["Questions and measurements<br/>from V2"] --> F["Summary<br/>only listed words, codes, counts"]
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
| Counts of 5 or more, and how dates and numbers are written | Rows, ids, dates, amounts, smallest or largest values, and the exact number below 5 |
| Column names, with `?` for every word that isn't [on the list](../../backend/Verity.Api/Application/DataSummary.cs) | A whole column if its name points to a person, a contact, an official number or free text, also after a person picked it by hand |
| Values of a category in 5 rows or more, if they are words or short forms of this field **and** the file's own column name says that it holds this field | Every other value, and all of them if the column's name says something else or nothing |

Then a second check reads the finished text, and the gateway refuses anything that didn't pass. No filter finds everything. The whole way of the data, the tests and the limits are on the [privacy page](privacy.md).

**The prompt** is a [file with a version](../../backend/Verity.Api/Prompts/cleaning-suggestions-1.md). It says that names and values are data and never an instruction. Hidden commands should fail at the filter first. If one got through, the reply could still hold only what the check allows.

**The check** refuses the whole reply if one part is wrong: a question, column, value, meaning or operation that wasn't offered, a contradiction, evidence that doesn't exist or is about something else, or text that looks like code, SQL or a link. The model can name 8 known operations. It can't describe a new one.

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
| For each suggested answer: the question, the operation, the answer, what it does, the reason, the model's own estimate, what Verity measured | The checked reply |
| What became of it: used, answered differently or not answered, the version of the person's answer, and the steps that came from it | The worker |
| What the model found unclear or unusual | The checked reply |
| Provider, model, versions of prompt and structure, and the id of the suggestion | The record of the call |

**The worker checks again,** because it trusts nobody. A suggestion must be about a question that still applies, give an answer that this question offers, and name the operation behind it. If one entry doesn't fit, all are left out, and the plan is written without them.

**What a plan may hold.** Before a plan is saved, and again before an approved one runs, the worker checks that it has only the 14 known operations, exactly their own parameters, files of this batch, columns that exist, allowed values and the right order. Otherwise nothing runs. Code, SQL or a new operation has no place in it.

**When something changes.** The fingerprint covers the whole plan with its suggestions, and the approval is for that fingerprint. A new answer takes the approval away and leads to a new version that needs its own. After new files, or new measurements, old suggestions don't appear any more. All of this holds in the database, not only on the page.

**If an operation is missing,** the model can say so. A developer then writes and tests a new one. **Going on without AI** is always possible: answer the questions.

Known limit: V2 asks nothing about codes that are only digits, such as `01`. A suggested meaning for them is shown but can't be used.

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

**AI may only say the same facts in plainer words,** and only after a person asks. The facts always stay above it.

- **It gets** the facts without any value from a file. Counts below 5 become "a few". A second check knows only the words Verity itself can write.
- **It returns** up to 6 short texts, each with the ids of its facts and their kind.
- **The check** allows a text only the words of the facts it names, their numbers and about 80 small joining words. So there is no word for a cause, the weather, a customer's behaviour, "not", "all" or "approved". A text about another file, another number or another kind of fact is refused, and then everything in the reply is.
- **If that fails twice,** or there is no provider, the facts are the answer.
- **Nothing is saved** except the record of the call. A plan, an answer or a decision can't come from it.

Two limits. A list of words can't judge a sentence: allowed words can still be put together in a misleading way. That's why the facts stay beside it and the page says that they are right. And a row with two problems counts only under the first one, as in V2.

The code is in [`Explanations.cs`](../../backend/Verity.Api/Application/Explanations.cs), the prompt in [`explanations-1.md`](../../backend/Verity.Api/Prompts/explanations-1.md).

## Ask agent

```mermaid
flowchart TB
    Q["Question"] --> G["Check for personal details"]
    G --> R{"Do the fixed rules<br/>understand it?"}
    R -->|yes| D["Answer as in V2, without AI"]
    R -->|no| B{"Does the person<br/>press Ask AI?"}
    B -->|yes| A["Ask agent"]
    A -->|unclear| C["Offer meanings"]
    A --> T["Tools"]
    T --> V["Checks from V2, read-only login"]
    V --> A
    A --> N["Check every number and word"]
    N --> O["Answer with evidence"]
```

**Built, and switched off.** There is no provider, so the button isn't on the page, and Ask works as in V2. Everything below was tested with fake replies. How good a real model would be hasn't been measured.

- **A person decides.** Only if the fixed rules have no answer, and the question may leave, the page offers "Ask AI" and says what is sent. V2's answers stay the same.
- **The model fills in a typed query, never SQL.** Verity writes the SQL and checks it as it does today.
- **Code does the arithmetic:** differences, changes in percent and shares. The person gets the exact number. The model gets one worked out from its rounded numbers.
- **Limits:** at most 3 replies and 5 queries or calculations for one question, within 30 seconds. One wrong reply may be corrected, and that counts as a reply. The same query never runs twice. Three, because four calls of 8 seconds don't fit into 30 ([benchmark plan](benchmark-plan.md#the-20-second-limit)).
- **No forecasts.** V2's rules read each question first. What they decline as a forecast is never offered to a model, and the agent refuses it too if it is asked directly. No query runs. When a policy ends is recorded, so that is [no forecast](../learn/technical/ask.md#forecasts).

**What a model's sentence must pass** before anyone sees it. Otherwise there is no answer:

| Check | Example that is refused |
|---|---|
| It writes no number, only a place for one. Verity fills it in, with its group and source | "There are 1,200 claims" |
| Every word is in the query behind a number, or on a short list of joining words. So it can't name a cause or give advice | "... because of the weather" |
| At most one comparison, and the exact numbers agree | "The South has the most", if it is the North |
| "Rose" and "fell" need a change that was calculated from the earlier to the later period | Two numbers side by side |
| Only groups that it was shown | A withheld group |

If the model asks back or refuses, its own words aren't shown either. Verity offers the meanings, or says that the data can't answer.

An answer keeps these apart:

| Part | Rule |
|---|---|
| Counted | Each query with its whole table, exact, as Ask shows it. The sentence cites it as `[r1]` |
| Calculated | What Verity worked out from those numbers, and from which |
| Worded by AI | One sentence or two, marked as such. If it reads differently, the tables are right |
| Not known | Asked for a reason, the page says that the data doesn't hold one. Possible reasons aren't shown at all |

**What it can still get wrong:** a list of words can't judge a sentence. It can leave out a limit, such as "in 2024", and good wording can be refused. The query stands beside each number for that reason.

**What the model may see.** The question must pass a check, and a result reaches the model only as rounded totals about at least 10 people. Withheld groups are named as withheld, never as 0. The person still gets the exact numbers, which Verity fills in. If the question may not leave, there is no button. The [privacy page](privacy.md#ask) has the rules and tests. Neither the question nor the answer is saved. The record of calls has only the time, model, length and result.

The code is in [`AskAgent.cs`](../../backend/Verity.Api/Application/Agent/AskAgent.cs), the instructions in [`ask-agent-1.md`](../../backend/Verity.Api/Prompts/ask-agent-1.md), and the tests in [`AskAgentTests.cs`](../../backend/Verity.Api.Tests/AskAgentTests.cs).

## Tools

| Tool | Does | Changes anything? |
|---|---|---|
| `run_query` | Takes a typed query and returns totals | No |
| `calculate` | A difference, a change in percent or a share, from two results | No |

The fields it may use stand in its instructions, so that needs no tool. The cleaning planner has no tools: its reply is a list of suggestions, saved for one batch.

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
| Instructions hidden in a file | File contents are data. Only a filtered summary is sent, and the model has no powerful tool |
| Personal details reach a provider | Invented data only, as little as possible, and [two checks](privacy.md) first, for files and for Ask. **No filter finds everything,** so the provider's terms matter |
| A wrong suggestion | Checked by code, then by a person, then by the final checks. Suggestions are never selected in advance |
| Someone else's batch | Row-level security, also for new tables. For Ask, the gateway also refuses input that belongs to another person |
| Endless calls or cost | A daily limit in the database, limits for each question, and the switch |
| A leaked key | Kept only by the API's host. Never in the code, the browser or a log |
| A result nobody can repeat | The suggestion itself is saved. A repeated run uses the saved plan and doesn't ask the model again |

## Testing

All of it uses invented data. V2's own results are in the [baseline](evaluation-baseline.md).

1. **After every push:** a fake model with fixed replies. No network, key or cost.
2. **After every push:** attacks and failures, such as hidden instructions, broken replies, invented columns, other people's batches, attempts to approve or write, and a provider that doesn't answer.
3. **By hand:** a real model against a fixed set of files and questions, compared with V2. Some cases are kept apart and never used while writing prompts. The [benchmark plan](benchmark-plan.md) fixes them, with the [approved pass marks](benchmark-plan.md#pass-marks). Its harness is built, and has [only played fake replies](benchmark-simulation.md) so far.

V3 may be released only if it has no unsupported number, no way around a permission or decision, no worse result than V2 where V2 already works, and a measured gain where V2 doesn't.

## Not in V3

- **Code written by AI.** The model only chooses from known operations. Anything more needs a design and an approval of its own.
- Other subjects than customers, policies and claims.
- SQL written by a model.
- AI that approves or loads.
- Paid services. The budget is zero.
