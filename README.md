# Verity

Verity is an agentic data-preparation and question-answering app for **invented** insurance data. This README describes only what exists today.

**The plan (not built yet):** you upload CSV files; an AI agent profiles them, writes PySpark cleaning code, runs it in a locked-down Docker sandbox, checks the result with Great Expectations, and asks you to approve one load into Supabase Postgres. Then you ask questions in plain English and get SQL, a chart and a short explanation. The frontend is Angular, the API is ASP.NET Core, and the worker is Python (LangGraph, PySpark). Models: Gemini on the free tier, with a local Ollama fallback.

> **Status: Phase 1 (fake data) built.** The repository holds project skeletons, setup checks and a synthetic data generator. The app itself has no features yet. See [Known limitations](#known-limitations).

All data in this project is synthetic. Verity is not an official Verisk product and is not affiliated with Verisk.

## What exists today

| Part | Folder | State |
|---|---|---|
| Frontend | `frontend/` | Angular 22 skeleton with Tailwind CSS 4, Angular CDK and ECharts installed |
| API | `backend/` | ASP.NET Core 10 skeleton with a `/health` endpoint, OpenAPI and Swagger UI |
| Worker | `worker/` | Python 3.12 (uv) project with LangGraph, PySpark 4.1.4 and Great Expectations 1.25.0 installed |
| Sandbox | `worker/sandbox/` | Docker image that runs untrusted Spark code in isolation |
| Fake data | `data_gen/` | Generates the three insurance CSVs with 745 planted errors from a private seed; the answer key is written outside the repo |
| Database | `supabase/` | Local Supabase CLI config only. Nothing has been changed on the hosted project. |

## Prerequisites

- macOS or Linux, with Docker Desktop running
- Node.js 24.15 or newer (`^22.22.3 || ^24.15.0 || >=26` for Angular 22)
- .NET SDK 10.0.405 (pinned in `backend/global.json`)
- uv, and Java 21 (the worker needs it; Spark 4.1 supports Java 17 and 21)
- Ollama with `mimo-v2.6:9b`, used for local fallback only

## Quick start

```bash
cp .env.example .env && chmod 600 .env   # then fill in real values; .env is git-ignored
```

Where to get each value: [docs/learn/phase-0.md, "Setting up `.env`"](docs/learn/phase-0.md#setting-up-env).

```bash
npm ci                        # repo-level tools: Supabase CLI 3.7.0 (use npx supabase)
```

```bash
cd frontend && npm ci && npx ng serve      # http://localhost:4200
```

```bash
cd backend && dotnet test && dotnet run --project Verity.Api   # http://localhost:5080/health, Swagger at /swagger
```

```bash
cd worker && uv sync && uv run pytest
```

```bash
docker build -t verity-sandbox:phase0 worker/sandbox && scripts/sandbox_selftest.sh
```

```bash
docker buildx build --platform linux/amd64 --load -t verity-sandbox:phase0-amd64 worker/sandbox   # optional: AMD64 check
```

```bash
python3 -c 'import secrets; print("VERITY_DATA_SEED=" + secrets.token_hex(32))' >> .env   # once: your private data seed
uv run --project worker python data_gen/generate.py   # creates data/*.csv (not in Git) + private answer key in ~/verity-eval
uv run --project worker pytest data_gen               # 9 tests, public test seed only
```

```bash
uv run --project worker python scripts/check_setup.py   # read-only integration checks; exit 0 = all passed
```

```bash
scripts/secret_scan.sh        # run before every commit
```

## What has been verified (Phase 0)

| Area | Result |
|---|---|
| Angular build + tests, .NET build + tests, worker tests | Pass |
| API `/health`, OpenAPI, Swagger | Pass |
| Docker sandbox on ARM64 and AMD64 (emulated) | Isolation holds: no network or DNS, read-only, non-root, no secrets |
| Supabase Postgres 17.12 | SSL, read-only connection verified |
| Supabase Storage (S3) | Login and bucket listing verified |
| Gmail SMTP | STARTTLS + login only; no email sent |
| Ollama `mimo-v2.6:9b` and the fallback chain | Pass |
| Gemini `gemini-helium` | Valid structured answers, though calls intermittently get `503` |

## Phase 1: synthetic data

- Three CSVs: customers (about 5,000), policies (about 8,000) and claims (about 4,700). Each contains planted errors on purpose: impossible ages, missing values, messy regions and dates, duplicates, ids that match nothing, negative amounts, and claims before their policy started (745 in total).
- A private seed (`VERITY_DATA_SEED`, only in your `.env`) makes your data reproducible for you, but not for readers of this public repo.
- The answer key lives in `~/verity-eval/` (permissions `700`/`600`). It's never in Git and never given to the agent or its sandbox.
- Details: [docs/learn/phase-1.md](docs/learn/phase-1.md).

## Known limitations

- **`gemini-3.8-flash` is pending external verification.** It's listed for the key, but Google answered every call with `503`/`504` ("high demand"). Re-run `check_setup.py` later.
- **Deferred:** the tenant-isolation transaction test needs the database schema and access policies, which a later phase creates.
- The Ollama fallback runs only on a local machine; it's never used in the cloud.
- Local Spark and the 8.8 GB Ollama model don't fit in 16 GB of memory together. `check_setup.py` unloads the model after each call.

## Learning notes

Each phase has a plain-English write-up in [`docs/learn/`](docs/learn/). Start with [phase 0](docs/learn/phase-0.md), then [phase 1](docs/learn/phase-1.md).
