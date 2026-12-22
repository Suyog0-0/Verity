<p align="center">
  <img src="docs/assets/verity-hero.svg" width="100%" alt="Verity: three insurance CSV files pass through a validation step and come out as approved tables and a chart.">
</p>

<p align="center">
  <b>Agentic data preparation and question answering for insurance data, with a person in charge of every load.</b><br>
  Angular 22 · ASP.NET Core 10 · Python 3.12 · LangGraph · PySpark · Great Expectations · Supabase · Gemini + Ollama
</p>

> **Status: Phase 3 complete, of phases 0 to 7.** You can sign in, upload CSV files as a batch, have them checked, and finish the batch. Nothing cleans or loads the data yet: the rest of Prepare, and all of Ask, are **target workflows**. Each section says which parts exist.

All data in this project is synthetic. Verity is a learning project; it is not an official Verisk product and is not affiliated with Verisk.

## Contents

[Problem](#the-problem) · [What it does](#what-verity-does) · [Architecture](#system-architecture) · [Uploads](#uploading-files-built) · [Prepare](#prepare-workflow-target) · [Ask](#ask-workflow-target) · [Responsibilities](#agent-system-and-human-responsibilities) · [Security boundaries](#security-boundaries) · [Models](#ai-models-and-fallback) · [Stack](#technology-stack) · [Status](#implementation-status) · [Repository](#repository-structure) · [Setup](#local-setup) · [Config](#environment-configuration) · [Running](#running-the-project) · [Tests](#testing) · [Data](#synthetic-data) · [Security](#security-practices) · [Limitations](#known-limitations) · [Roadmap](#roadmap) · [Learning docs](#learning-documentation)

## The problem

Insurance data arrives as CSV exports full of small mistakes: impossible ages, duplicate customers, claims dated before their policy, negative amounts, regions spelled five ways. Cleaning it by hand is slow. Letting an AI clean it unchecked is worse, because nobody can say what changed or why.

Verity lets an AI agent do the tedious part: profiling, writing cleaning code, repairing it. Meanwhile, ordinary code enforces the rules and a person approves every load.

## What Verity does

| | **Prepare** | **Ask** |
|---|---|---|
| Input | CSV files (customers, policies, claims) | A question in plain English |
| AI's job | Find issues, propose rules, write and repair PySpark code | Turn the question into one SQL query, explain the answer |
| Checked by | Great Expectations, with rules frozen before the code runs | A SQL validator and a read-only database transaction |
| Ends with | A person approving or rejecting the load | A chart, key numbers and a short explanation |
| Status | Uploads built (Phase 3). The rest is planned (Phases 4–5) | Planned (Phase 6) |

## System architecture

<img src="docs/assets/verity-architecture.svg" width="100%" alt="Architecture: a data steward uses the Angular frontend, which calls the ASP.NET Core API. CSV files go from the browser straight to private Supabase Storage through signed URLs. Postgres holds batches, events and queued emails, and wakes the Python worker to send them. The worker's model module calls Gemini or a local Ollama model. Generated PySpark runs in an isolated Docker sandbox; Great Expectations validates the output in a separate trusted run. Nothing loads without human approval.">

The same structure as text. Dotted lines aren't built yet, except Ollama, which is built but local only:

```mermaid
flowchart LR
  user([Data steward]) --> fe[Angular 22]
  fe -- JWT --> api[ASP.NET Core 10 API]
  fe -- CSV, signed URL --> st[(Supabase Storage<br/>private)]
  api -- batches, events --> db[(Supabase Postgres)]
  api -- checks files --> st
  db -- wake-up --> wk[Python worker]
  wk --> mail[Email, Gmail SMTP]
  wk --> llm[Model module]
  st -. Phase 4 .-> wk
  llm --> gem[Gemini, cloud]
  llm -.local only.-> oll[Ollama]
  wk -. generated code, Phase 4 .-> sb[Docker sandbox<br/>no network, no secrets]
  sb -. output, Phase 4 .-> gx[Great Expectations]
  gx -.-> rev{Human approval<br/>Phase 5}
  rev -. approve .-> db
```

**Key rule:** the browser never holds a secret. Database, storage, model and email credentials live only in the API and worker environments.

## Uploading files (built)

A **batch** is a set of files that belong together: customers, policies, claims, or some of them.

```mermaid
sequenceDiagram
  actor U as Data steward
  participant A as API
  participant S as Private Storage
  participant D as Postgres
  participant W as Email worker
  U->>A: new file: name, size, SHA-256
  A->>D: record the upload
  A-->>U: signed URL: this file only, 10 minutes
  U->>S: send the file directly
  U->>A: done
  A->>S: read it back, check size, SHA-256, header, structure
  A->>D: one transaction: accepted + event + queued email
  D-->>W: wake up
  W->>U: email: what arrived, what's missing
  U->>A: Finish batch
  A->>D: seal the batch and record batch_ready
```

- **Any order.** Claims may arrive before policies. The early file is kept, and the screen says what it's waiting for.
- **Finishing is your decision.** It's refused while a file is missing or invalid, or a dataset it depends on isn't in the batch or already loaded.
- **Changing a finished batch** starts a new revision, and anything from the old one can no longer take effect.
- **No polling.** Nothing repeatedly checks Storage for files. A row and its event are saved together, and Postgres wakes the worker.
- **Files are never modified,** and messy values inside them are left for Phase 4.

## Prepare workflow (target)

<img src="docs/assets/verity-prepare-workflow.svg" width="100%" alt="Prepare workflow in four lanes, human, AI agent, system and validation, with 15 steps from upload to load. Failed validation sends code back to the agent for at most three repairs. Rejection loads nothing.">

Steps 1 and 2 are built. From step 3 on, the agent proposes and the system enforces. A failed check sends the code back for **at most three** repairs, never an open loop. Rules are frozen before any code runs, so the agent can't weaken a check to make its own code pass. Rejection loads nothing.

## Ask workflow (target)

<img src="docs/assets/verity-ask-workflow.svg" width="100%" alt="Ask workflow in nine steps: question, interpretation, approved schema, SQL draft, then inside a read-only boundary SQL validation, a read-only query on approved views and result checks, then a chart and an explanation.">

The model only *drafts* SQL. Verity validates it and runs it inside a `READ ONLY` transaction, against approved views only, with a time limit and a row cap.

## Agent, system and human responsibilities

<img src="docs/assets/verity-trust-boundaries.svg" width="100%" alt="Trust boundaries: an untrusted Docker sandbox and a trusted validation step inside the worker; protected secrets and the answer key outside, never reachable; an approval gate before any load; and four lists of what the agent may decide, what the system enforces, what the agent cannot access and what a person must approve.">

Verity uses **controlled autonomy**. The agent has room to make choices about analysis and code. It has no access to secrets, the network from the sandbox, the database, or the evaluation answer key, and it never makes the final decision.

## Security boundaries

| Boundary | How it is enforced | Status |
|---|---|---|
| Untrusted code | Docker sandbox: `--network none`, read-only root, non-root user, all capabilities dropped, no env vars, 2 GB / 2 CPUs / 512 processes | Implemented |
| Model calls | One module, keys from env only, no prompts or keys in logs, validated JSON only | Implemented |
| Answer key | Written outside the repo (`~/verity-eval`, `700`/`600`), never mounted or sent to a model | Implemented |
| Database connections | `verify-full`: encrypted, and the server's certificate is checked against [Supabase's root](supabase/prod-ca-2021.crt) | Implemented |
| Setup checks | Read-only transactions | Implemented |
| Browser | No secrets in Angular; the build is scanned | Implemented |
| Users' data | The user id comes only from a verified token; row-level security is forced on every table; the API and worker use separate limited logins | Implemented |
| Uploads | Private bucket; each URL allows one exact path, size and type for 10 minutes and can't replace a stored file; the API hashes the stored file again | Implemented |
| Approval gate | Load only after a person approves, in one transaction | Planned |

## AI models and fallback

All model calls go through [`worker/verity_worker/llm/`](worker/verity_worker/llm/). Callers write:

```python
result = await ModelService.from_env().generate(prompt, MySchema)
result.data            # a validated MySchema instance
result.provider        # "gemini" or "ollama"
result.fallback_used   # True if the first model didn't answer
result.attempts        # what happened at each step, with no prompt text or keys
```

The chain is set by `MODEL_CHAIN`, in order:

```mermaid
flowchart LR
  A[gemini-helium] -- 429 / 503 / 504 / timeout / bad output --> B[gemini-3.8-flash]
  B -- same --> C[ollama:mimo-v2.6:9b<br/>local only]
  C -- fails --> X[AllModelsUnavailable]
  A -- valid JSON --> OK([validated result])
  B -- valid JSON --> OK
  C -- valid JSON --> OK
```

| Rule | Why |
|---|---|
| One call per model; the SDK's own retries are off | Don't hammer an overloaded free-tier model |
| Only invalid JSON or a schema failure earns **one** corrective call | The model may fix its format; an outage won't fix itself in a second |
| A rejected API key skips that provider's other models | They share the key |
| At most 2 calls per chain entry, no loops back | Cost and time are bounded |
| Every reply is checked with Pydantic, even after HTTP 200 | "200 OK" says nothing about the content |
| Errors are typed: `authentication`, `model_not_found`, `rate_limited`, `unavailable`, `timeout`, `network`, `local_unavailable`, `invalid_json`, `schema_invalid`, `bad_request` | Each one means a different fix |
| Ollama is used only where `OLLAMA_BASE_URL` is set | A cloud worker reports it as `local_unavailable`; it never pretends |

## Technology stack

| Layer | Choice (pinned) |
|---|---|
| Frontend | Angular 22.3, TypeScript 6.0, Tailwind CSS 4, supabase-js auth client (sign-in only), Angular CDK, ECharts |
| API | ASP.NET Core 10 (SDK 10.0.405), Npgsql, AWS SDK for S3, OpenAPI + Swagger UI, xUnit v3 |
| Worker | Python 3.12 (uv), LangGraph 1.3.5, PySpark 4.1.4, Great Expectations 1.25.0, Pydantic 2.14, google-genai 3.12, httpx |
| Data | Supabase Postgres 17 and Storage (S3 API), free tier |
| Models | Gemini (free tier) with a local Ollama fallback |
| Isolation | Docker, Eclipse Temurin 21 image pinned by digest, hashed lockfile |

## Implementation status

| Area | Status |
|---|---|
| Project skeletons, setup checks, secret scanning | Implemented |
| Docker sandbox (ARM64 and AMD64) | Implemented |
| Synthetic data generator with private seed and answer key | Implemented |
| Model module: Gemini + Ollama, fallback, validation | Implemented |
| Sign-in, batch uploads, file checks, finish and revise | Implemented |
| Event log, email outbox with retries | Implemented |
| LangGraph agent: profiling, rules, cleaning, repair | Planned (Phase 4) |
| Live activity, review screen, approved load | Planned (Phase 5) |
| Ask: question → SQL → chart | Planned (Phase 6) |

## Repository structure

```text
frontend/          Angular 22 app: sign-in and batch uploads
backend/           ASP.NET Core 10 API + tests
worker/
  verity_worker/
    llm/           the model module: errors, providers, service
    notify.py      sends queued emails
  sandbox/         Docker image for untrusted Spark code
  tests/           worker tests (Spark + GX, model module)
data_gen/          synthetic data generator + tests
scripts/           setup checks, sandbox self-test, secret scan, test database, database logins
supabase/          migrations (tables, security rules, private bucket), Supabase's root certificate
docs/
  assets/          README diagrams (SVG)
  learn/           plain-English notes for each phase
```

## Local setup

You need:

- macOS or Linux, with Docker Desktop running
- Node.js 24.15 or newer
- .NET SDK 10.0.405
- uv and Java 21
- Ollama with `mimo-v2.6:9b` (optional; local fallback only)

```bash
cp .env.example .env && chmod 600 .env   # then fill in real values; .env is git-ignored
```

```bash
npm ci                                    # repo tools: Supabase CLI 3.7.0 (use npx supabase)
```

Set up the database once. This creates the tables and the private bucket, then gives the API and the worker their own limited logins, saved straight into `.env`:

```bash
npx supabase login
```

```bash
npx supabase link
```

```bash
npx supabase db push
```

```bash
uv run --project worker python scripts/provision_db_roles.py
```

Then create your own login in the Supabase dashboard, under **Authentication → Users → Add user**. While you're there, turn off **Allow new users to sign up** unless you want strangers to be able to register.

Where to get each value: [docs/learn/phase-0.md, "Setting up `.env`"](docs/learn/phase-0.md#setting-up-env).

## Environment configuration

| Variable | Used by | Secret? |
|---|---|---|
| `SUPABASE_URL`, `SUPABASE_PROJECT_REF`, `SUPABASE_JWKS_URL` | API, checks | No |
| `SUPABASE_PUBLISHABLE_KEY` | Browser, for sign-in | No: public by design |
| `DATABASE_URL` | Setup scripts only | **Yes** |
| `VERITY_API_DB`, `VERITY_WORKER_DB` | API; worker. Written by `provision_db_roles.py` | **Yes** |
| `SUPABASE_S3_*` | API, to sign and check uploads | **Yes** |
| `GEMINI_API_KEY` | Worker model module | **Yes** |
| `MODEL_CHAIN` | Worker model module | No. Required; `.env.example` has the recommended value |
| `OLLAMA_BASE_URL` | Worker, local only | No. Leave empty in the cloud |
| `SMTP_*`, `NOTIFY_EMAIL_TO` | Worker sends; the API records the recipient | Password **yes** |
| `VERITY_EVAL_DIR`, `VERITY_DATA_SEED` | Data generator only | Seed **yes** |

## Running the project

Run each of these in its own terminal, then open http://localhost:4200:

```bash
cd backend && dotnet run --project Verity.Api   # http://localhost:5080, Swagger at /swagger
```

```bash
cd frontend && npm ci && npx ng serve           # passes /api on to the API
```

```bash
cd worker && uv run python -m verity_worker.notify   # sends REAL emails to NOTIFY_EMAIL_TO; add --once to send what's due and stop
```

The email worker is optional. While it's off, emails wait safely in the database.

Other checks:

```bash
docker build -t verity-sandbox:phase0 worker/sandbox && scripts/sandbox_selftest.sh
```

```bash
uv run --project worker python scripts/check_setup.py   # live, read-only checks incl. every model in MODEL_CHAIN
```

## Testing

```bash
cd frontend && npx ng test --watch=false && npx ng build
```

```bash
scripts/test_db.sh                                # API and worker tests
```

`test_db.sh` starts a throwaway Postgres in Docker, the same version as Supabase runs, applies every migration, runs the tests and removes it. The tests never touch the hosted project and never send an email: Storage, sign-in keys and SMTP are fakes. Without it, `dotnet test` and `pytest` still run, but skip the tests that need a database.

```bash
uv run --project worker pytest data_gen
```

```bash
scripts/secret_scan.sh                            # gitleaks + .env and bundle checks; run before every commit
```

There are 124 tests: 52 for the API and database, 56 for the worker, 9 for the data generator and 7 for the frontend. The upload tests cover bad files, wrong hashes, repeated and simultaneous requests, files in any order, sealing, revisions, email retries, and one user trying to reach another's data.

The model module's 36 tests cover success, fallback across all three models, 429, 503, 504 and timeouts, unknown models, malformed JSON, schema failures, the one corrective call, bad keys, a missing Ollama, metadata, a hard bound on calls, and logs that never contain keys or prompts.

## Synthetic data

```bash
python3 -c 'import secrets; print("VERITY_DATA_SEED=" + secrets.token_hex(32))' >> .env   # once
```

```bash
uv run --project worker python data_gen/generate.py   # data/*.csv (git-ignored) + answer key in ~/verity-eval
```

There are about 5,000 customers, 8,000 policies and 4,700 claims, with 745 planted errors: impossible ages, missing values, messy regions and dates, duplicates, orphan ids, negative amounts, and claims before their policy started. The private seed keeps your data reproducible for you but not for readers of this public repo. See [phase 1 notes](docs/learn/phase-1.md).

## Security practices

- Secrets live only in `.env` (mode `600`, git-ignored). `.env.example` holds placeholders, and the scanner checks that.
- `scripts/secret_scan.sh` runs gitleaks on tracked files and the frontend bundle before every commit.
- Model errors and logs never include prompts, model replies or keys; a test enforces this.
- No real customer data is ever sent to a model; all data here is synthetic.
- The sandbox gets no credentials, no network and no answer key; the self-test proves it.
- The API's database login can't read another user's rows, delete anything or mark a batch as loaded. The worker's login can't read any table: it can only call three functions. Tests check both.
- File contents never go into logs, events or emails.
- Free tiers only. No billing is enabled anywhere.

## Known limitations

- **Gemini is often overloaded.** Both `gemini-helium` and `gemini-3.8-flash` are listed by Google's API for this key, but they frequently return `503`. `gemini-3.8-flash` has not yet returned a successful answer in any check, so it's still pending verification. The fallback to Ollama covers this locally.
- **No cloud fallback.** In the cloud there's no Ollama, so if Gemini is down, the request ends with a clear `AllModelsUnavailable` error.
- Local Spark and the 8.8 GB Ollama model don't fit in 16 GB of memory together. Ollama is called with `keep_alive: 0`, so the model unloads after each answer.
- **Nothing is deployed.** Everything runs on your machine, so emails go out only while the worker is running.
- **An email can arrive twice.** If Gmail accepts it and the worker crashes before recording that, it's sent again. Duplicates carry the same `Message-ID`.
- **Emails need a computer that allows SMTP.** Supabase Edge Functions and some free hosts block port 587, so the worker sends them.
- **Rejected and replaced files stay in Storage.** Nothing deletes them yet, and the free tier has limited space.
- Phase 4 must compare each file with its recorded SHA-256 before using it. Upload links can't change a stored file, but the server's own Storage key could.
- The database connection strings in `.env` hold the full path of the certificate file. If you move the project folder, update them; until then, connections fail instead of going unchecked.

## Roadmap

| Phase | Scope | Status |
|---|---|---|
| 0 | Setup, sandbox, integration checks | Implemented |
| 1 | Synthetic insurance data with planted errors | Implemented |
| 2 | Central model module with fallback | Implemented |
| 3 | Batch uploads, file checks, events, email notices | Implemented |
| 4 | LangGraph agent: profile, rules, clean, repair | Planned |
| 5 | Live activity, human review, approved load | Planned |
| 6 | Ask: natural language → SQL → chart | Planned |
| 7 | Polish, evaluation against the answer key | Planned |

## Learning documentation

Each phase has a plain-English write-up for beginners in [`docs/learn/`](docs/learn/):

1. [Phase 0: setup and sandbox](docs/learn/phase-0.md)
2. [Phase 1: synthetic data](docs/learn/phase-1.md)
3. [Phase 2: the model module](docs/learn/phase-2.md)
4. [Phase 3: uploads, batches and emails](docs/learn/phase-3.md)

## Future work and contributions

Verity is built one phase at a time as a learning project, and it isn't accepting outside contributions yet. Issues that point out bugs or security problems are welcome. Please never include real personal or insurance data, keys, or anything from your `.env` in an issue.
