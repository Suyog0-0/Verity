# Verity

Verity is an agentic data-preparation and question-answering app for **invented** insurance data. This README describes only what exists today.

**The plan (not built yet):** you upload CSV files; an AI agent profiles them, writes PySpark cleaning code, runs it in a locked-down Docker sandbox, checks the result with Great Expectations, and asks you to approve one load into Supabase Postgres. Then you ask questions in plain English and get SQL, a chart and a short explanation. The frontend is Angular, the API is ASP.NET Core, and the worker is Python (LangGraph, PySpark). Models: Gemini on the free tier, with a local Ollama fallback.

> **Status: Phase 0 (setup) complete, with one external limitation.** The repository holds project skeletons and setup checks. No product features exist yet. See [Known limitations](#known-limitations).

All data in this project is synthetic. Verity is not an official Verisk product and is not affiliated with Verisk.

## What exists today

| Part | Folder | State |
|---|---|---|
| Frontend | `frontend/` | Angular 22 skeleton with Tailwind CSS 4, Angular CDK and ECharts installed |
| API | `backend/` | ASP.NET Core 10 skeleton with a `/health` endpoint, OpenAPI and Swagger UI |
| Worker | `worker/` | Python 3.12 (uv) project with LangGraph, PySpark 4.1.4 and Great Expectations 1.25.0 installed |
| Sandbox | `worker/sandbox/` | Docker image that runs untrusted Spark code in isolation |
| Database | `supabase/` | Local Supabase CLI config only. Nothing has been changed on the hosted project. |

## Prerequisites

- macOS or Linux, with Docker Desktop running
- Node.js 24.15 or newer (`^22.22.3 || ^24.15.0 || >=26` for Angular 22)
- .NET SDK 10.0.405 (pinned in `backend/global.json`)
- uv, and Java 21 (the worker needs it; Spark 4.1 supports Java 17 and 21)
- Ollama with `mimo-v2.6:9b`, used for local fallback only

## Quick start (Phase 0)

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

## Known limitations

- **`gemini-3.8-flash` is pending external verification.** It's listed for the key, but Google answered every call with `503`/`504` ("high demand"). Re-run `check_setup.py` later.
- **Deferred:** the tenant-isolation transaction test needs the database schema and access policies, which a later phase creates.
- The Ollama fallback runs only on a local machine; it's never used in the cloud.
- Local Spark and the 8.8 GB Ollama model don't fit in 16 GB of memory together. `check_setup.py` unloads the model after each call.

## Learning notes

Each phase has a plain-English write-up in [`docs/learn/`](docs/learn/). Start with [phase 0](docs/learn/phase-0.md).
