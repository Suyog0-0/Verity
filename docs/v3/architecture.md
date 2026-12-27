# V3 architecture

> [!IMPORTANT]
> **Only the [AI gateway](#ai-gateway) is built, without a provider and switched off.** Everything else here is a plan, and V2 uses no AI. For what is live today, read the [current architecture](../learn/technical/architecture.md). For the order of the work, read the [roadmap](roadmap.md).

[The main rule](#the-main-rule) · [The parts](#the-parts) · [AI gateway](#ai-gateway) · [Development database](#development-database) · [Cleaning agent](#cleaning-agent) · [Ask agent](#ask-agent) · [Tools](#tools) · [What stays as it is](#what-stays-as-it-is) · [Security and privacy](#security-and-privacy) · [Testing](#testing) · [Not in V3](#not-in-v3)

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

**M1 built the gateway itself.** No feature calls it, no address of the API leads to it, and it can't reach a model, because no provider exists.

| Concern | Built in M1 | Still to come |
|---|---|---|
| Provider | A small interface, [`IAiProvider`](../../backend/Verity.Api/Infrastructure/IAiProvider.cs). The only class behind it is a fake in the test project | A real one, before M2 uses a model |
| Request | [`AiRequest`](../../backend/Verity.Api/Application/AiGateway.cs): purpose, batch, instructions and their version. The data is kept apart from the instructions. At most 20,000 characters | Prompts as files in the repository, and the check for personal details (M2) |
| Reply | Must match the expected structure exactly. An unknown, missing or repeated field is refused | One correction, then it stops (M2) |
| Failure | A reason instead of an answer, after 20 seconds at the latest. The provider's own words are never logged | The V2 way without AI, in each feature |
| Cost | 50 calls for each person and day (UTC), counted in the database | Limits for one question (M5) |
| Switch | `AI_ENABLED`. Anything but `true` means off | |
| Record | One row for each call in `app.ai_calls` | A page that shows it |
| New model | | Only after it passes the [evaluation](#testing) |

### What happens in a call

1. **Is it on?** Without `AI_ENABLED=true` it stops here. If the switch is on but no provider exists, it also stops, and the log says why. The rest of the API keeps working.
2. **May this person do it, and is there room today?** The database decides both and writes the record. A call for cleaning needs a batch of one's own. A call for Ask has none. Calls at the same moment wait for each other, so together they can't pass the limit.
3. **Ask the provider,** without holding a database connection.
4. **Check the reply** and complete the record.

If the record can't be written, the model isn't asked. Every call that began counts towards the limit, also a failed one. If the API stops during a call, the record stays without an outcome, and still counts.

| The record holds | It never holds |
|---|---|
| Person, purpose, batch, provider, model, prompt version, times, tokens, outcome, and an id shared by all calls for one request | The question, the prompt, file contents, the reply, an error message or a key |

Refused calls aren't in the record, because no model was asked. The table is protected like the others: people can read only their own rows, only two database functions can write, and the workers have no access.

## Development database

V3 has a database change, [`20261229090000_ai_calls.sql`](../../supabase/migrations/20261229090000_ai_calls.sql), and **it isn't on the live database**. V3 is built and tested against a temporary database in Docker:

```bash
./scripts/test_db.sh
```

It starts an empty PostgreSQL of the same version as the live one, applies every migration, runs the tests and deletes it again. It listens only on your computer, with made-up passwords, and reads no `.env`. It has no Supabase sign-in or storage, so the tests replace those.

> [!WARNING]
> Starting the API by hand still uses the database in your `.env`, which may be the live one. The gateway can't harm it while it's off. Before M2 is tried by hand, the API needs a local setup of its own.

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

- **The model sees** column names, types, counts, date shapes, and short category values that occur at least twice. All of it is filtered first, because even a column name can hold personal details.
- **It never sees** rows, ids, names or free text.
- **It suggests** which column is which, what codes mean, date formats, questions and warnings, each with a reason. How sure it is counts only as its own claim.
- **It chooses and sets up known operations.** The plan it helps to write is the plan V2 already uses.
- **If an operation is missing,** it says so. A developer then writes and tests a new one.
- **"Continue without AI"** is always there and gives the V2 way.

Example: a column holds `N`, `S`, `E` and `W`. V2 asks about each one alone. V3 would ask one question: "Do these mean North, South, East and West?" The person still decides.

Later, the agent may ask for extra measurements from a fixed list, for two rounds at most, before it suggests a plan.

## Ask agent

```mermaid
flowchart TB
    Q["Question"] --> G["Check for personal details"]
    G --> R{"Do the fixed rules<br/>understand it?"}
    R -->|yes| D["Answer as in V2, without AI"]
    R -->|no| A["Ask agent"]
    A -->|unclear| C["Ask the person"]
    A --> T["Tools"]
    T --> V["Checks from V2, read-only login"]
    V --> A
    A --> N["Check every number"]
    N --> O["Answer with evidence"]
```

- **The model fills in a typed query, never SQL.** Verity writes the SQL and checks it as it does today.
- **Code does the arithmetic,** such as differences and shares.
- **Limits:** at most 4 calls to a model and 5 queries for one question, within 30 seconds.

An answer keeps three things apart:

| Part | Rule |
|---|---|
| Evidence | Every number comes from a query result that is named |
| Possible reasons | Marked as not tested, with what would confirm them |
| Limits | What the data can't show. It may show where claims rose, but not why |

A sentence with a number that is in no result is left out.

## Tools

| Tool | Does | Changes anything? |
|---|---|---|
| Describe the data | Lists the fields a question may use | No |
| Run a query | Takes a typed query and returns totals | No |
| Compare periods, work out shares | Calculates from results | No |
| Suggest a plan | Saves suggestions for one batch | Only the suggestion |
| Ask the person | Shows a question | Only the question |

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
| Personal details reach a provider | Invented data only, as little as possible, and a check first. **No filter finds everything,** so the provider's terms matter |
| A wrong suggestion | Checked by code, then by a person, then by the final checks. Suggestions are never selected in advance |
| Someone else's batch | Row-level security, also for new tables |
| Endless calls or cost | A daily limit in the database, and the switch. Both are built |
| A leaked key | Kept only by the API's host. Never in the code, the browser or a log |
| A result nobody can repeat | The suggestion itself is saved. A repeated run uses the saved plan and doesn't ask the model again |

## Testing

All of it uses invented data. V2's own results are in the [baseline](evaluation-baseline.md).

1. **After every push:** a fake model with fixed replies. No network, key or cost.
2. **After every push:** attacks and failures, such as hidden instructions, broken replies, invented columns, other people's batches, attempts to approve or write, and a provider that doesn't answer.
3. **By hand:** a real model against a fixed set of files and questions, compared with V2. Some cases are kept apart and never used while writing prompts.

V3 may be released only if it has no unsupported number, no way around a permission or decision, no worse result than V2 where V2 already works, and a measured gain where V2 doesn't.

## Not in V3

- **Code written by AI.** The model only chooses from known operations. Anything more needs a design and an approval of its own.
- Other subjects than customers, policies and claims.
- SQL written by a model.
- AI that approves or loads.
- Paid services. The budget is zero.
