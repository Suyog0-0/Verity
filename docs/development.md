# Developer guide

How Verity is built, and how to run it on your own computer. To learn what the app does and how to use it, read the [README](../README.md).

[Architecture](#architecture) · [Run it locally](#run-it-locally) · [Testing](#testing) · [What runs where](#what-runs-where) · [Current limits](#current-limits) · [Roadmap](#roadmap)

## Principles

| Principle | In practice |
|---|---|
| **AI proposes** | A model may suggest what an unknown spelling means. It never sees whole rows and never writes the cleaning code. |
| **Verity enforces** | Rules are frozen before cleaning starts, the work runs in a sealed container, and separate checks compare the result with the original. |
| **Humans approve** | A listed approver sees every row before and after, then approves or rejects. |

## What each part does

| Area | What works today |
|---|---|
| **Uploads** | Batches of up to three CSV files, 50 MB each. Files go straight to private storage and are checked for size, fingerprint and columns. |
| **Batches** | Files are locked when a batch is finished. Changing one means opening a new revision. |
| **Preparation** | Finds problems, freezes a versioned set of rules, cleans a copy in a sandbox and checks every row. |
| **Set-aside rows** | Rows that can't be fixed safely keep their original values and a reason. They are never loaded or silently deleted. |
| **Review** | Every row before and after, filters by result, the rules, file fingerprints and history. |
| **Loading** | An approved result is loaded completely or not at all, and existing records are never overwritten. |
| **Email notices** | Queued in the database, so none are lost while the email worker is off. |

## Architecture

```mermaid
flowchart TB
    U([You]) --> W

    subgraph live["Live"]
        W["Web app<br/>Angular on Vercel"]
        A["API<br/>ASP.NET Core on Render"]
        subgraph supa["Supabase"]
            I["Sign-in"]
            D[("PostgreSQL")]
            S[("Private files")]
        end
    end

    subgraph manual["Started by hand on a computer"]
        P["Prepare worker"]
        X["Docker sandbox<br/>no network"]
        L["Load worker"]
        N["Email worker"]
    end

    W -->|sign in| I
    W -->|requests with a token| A
    W -->|upload with a short-lived link| S
    A --> D
    A --> S
    P --> X
    supa <--> manual
```

The web app never talks to the database directly. The API and the workers each have their own limited database login, and row-level security keeps every user's data separate.

## How a batch moves through Verity

```mermaid
flowchart TB
    A["Upload customers, policies and claims"] --> B["Finish the batch<br/>files are locked"]
    B --> C["Measure the data and find problems"]
    C --> D["Freeze the cleaning rules"]
    D --> E["Clean a copy in the sandbox"]
    E --> F{"Do all checks pass?"}
    F -->|"no, up to two repairs"| D
    F -->|"still no"| X["Stop and report"]
    F -->|yes| G{"Human review"}
    G -->|reject| R["Stop, with a comment"]
    G -->|approve| H["Load the clean rows"]

    classDef person fill:#e2f3f0,stroke:#0d7470,color:#10272d
    class A,B,G person
```

The shaded steps are done by a person in the web app. The prepare and load workers do the rest.

<details>
<summary><b>What the AI model can and can't see</b></summary>

<br>

A model is asked only about spellings and date formats that Verity doesn't already know.

| Sent | Never sent |
|---|---|
| Dataset and column names, and the allowed values | Rows |
| Unknown short spellings that occur at least twice, with counts | Customer, policy or claim ids |
| Date shapes, with counts | Real dates, ages, premiums or amounts |

If no model answers, the run stops. It doesn't continue with guesses. A date that could mean two different days is set aside, whatever the model suggests.

</details>

<details>
<summary><b>What seals the sandbox</b></summary>

<br>

Each cleaning job runs in a new container that is thrown away afterwards. It has no network, no passwords, a read-only system, an ordinary user without special rights, and limits on memory, processors, output and time. Only a short list of known cleaning operations is accepted.

</details>

## Technology

| Layer | Built with |
|---|---|
| Web app | Angular 22, TypeScript, Tailwind CSS 4 |
| API | ASP.NET Core on .NET 10, Npgsql |
| Data | Supabase: PostgreSQL 17, Auth and S3-compatible storage |
| Workers | Python 3.12, LangGraph, Pydantic |
| Cleaning and checks | PySpark 4.1, Great Expectations 1.25, Docker |
| AI models | Gemini, or a local model through Ollama |
| Tests | xUnit, pytest, Vitest |

## Run it locally

You need macOS or Linux, [Docker Desktop](https://www.docker.com/products/docker-desktop/), [Node.js](https://nodejs.org) 24.15 or later, [.NET SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 10.0.405, [uv](https://docs.astral.sh/uv/), and a free [Supabase](https://supabase.com) project of your own. Preparing files also needs a free [Gemini API key](https://aistudio.google.com/apikey) or a local [Ollama](https://ollama.com) model.

### 1. Get the code

```bash
git clone https://github.com/Suyog0-0/Verity.git && cd Verity
```

```bash
npm ci && npm ci --prefix frontend
```

### 2. Add your settings

```bash
cp .env.example .env && chmod 600 .env
```

Open `.env` and fill in your own values. The guide explains [where to find each one](learn/phase-0.md#setting-up-env).

<details>
<summary><b>What each setting is for</b></summary>

<br>

| Setting | Used for | Secret? |
|---|---|---|
| `SUPABASE_URL`, `SUPABASE_PROJECT_REF`, `SUPABASE_JWKS_URL` | Finding your project and checking sign-ins | No |
| `SUPABASE_PUBLISHABLE_KEY` | Signing in from the web app | No |
| `DATABASE_URL` | Setup scripts only | **Yes** |
| `VERITY_API_DB`, `VERITY_WORKER_DB`, `VERITY_READER_DB` | Limited database logins, filled in by step 3 | **Yes** |
| `SUPABASE_S3_*` | File storage | **Yes**, both access keys |
| `GEMINI_API_KEY` | Gemini | **Yes** |
| `MODEL_CHAIN`, `OLLAMA_BASE_URL` | Which models to try, and where Ollama runs | No |
| `SMTP_*`, `NOTIFY_EMAIL_TO` | Sending emails | **Yes**, the password |
| `VERITY_EVAL_DIR`, `VERITY_DATA_SEED` | Making invented data | **Yes**, the seed |

Never commit `.env`. Git already ignores it.

</details>

### 3. Prepare your database

Sign in, choose your project, then create the tables and security rules:

```bash
npx supabase login
```

```bash
npx supabase link
```

```bash
npx supabase db push
```

Create the limited database logins. They are saved straight into `.env`:

```bash
uv run --project worker python scripts/provision_db_roles.py
```

In the Supabase dashboard, add yourself under **Authentication → Users** and turn off **Allow new users to sign up**. Then allow your account to approve results:

```bash
uv run --project worker python scripts/approvers.py add you@example.com
```

### 4. Start the app

Run each command in its own terminal, from the main folder:

```bash
cd backend && dotnet run --project Verity.Api
```

```bash
cd frontend && npx ng serve
```

Open <http://localhost:4200> and sign in.

### 5. Run the workers when you need them

Build the sandbox once:

```bash
docker build -t verity-sandbox:phase0 worker/sandbox
```

Then run these from the `worker` folder. Replace `BATCH_ID` with the full reference shown on the batch page.

| Job | Command |
|---|---|
| Prepare one finished batch | `uv run python -m verity_worker.prepare --batch BATCH_ID` |
| Load one approved batch | `uv run python -m verity_worker.load --batch BATCH_ID` |
| Send waiting emails | `uv run python -m verity_worker.notify` |

> [!WARNING]
> The email worker sends **real emails** to `NOTIFY_EMAIL_TO`, including any that are already waiting.

To make invented files to upload, follow the [data guide](learn/phase-1.md).

## Testing

These need no credentials and never touch your Supabase project. The worker tests also need Java 21.

| Command | Checks |
|---|---|
| `scripts/test_db.sh` | API and workers, against a temporary database in Docker |
| `cd frontend && npx ng test --watch=false` | Web app |
| `uv run --project worker pytest data_gen` | Invented data |
| `scripts/secret_scan.sh` | That no passwords or keys would be published |

## What runs where

| Part | Address | Hosted on |
|---|---|---|
| Web app | [verity-suyog.vercel.app](https://verity-suyog.vercel.app) | Vercel, Hobby plan |
| API | [verity-api-suyog.onrender.com](https://verity-api-suyog.onrender.com/health) | Render, Free plan, Frankfurt |
| Database, sign-in and private file storage | Not public | Supabase |
| Python workers | None | Not hosted. Someone starts them by hand |

The [deployment guide](deployment.md) covers the hosting setup, how to publish a new version, the settings each host needs and the known limits. The [design notes](design.md) explain how the app looks and why.

## Current limits

- **Workers are manual.** A finished or approved batch waits until someone runs the matching worker.
- **The API sleeps.** Render's free plan stops it when idle, so the first request afterwards is slow.
- **Loading can't be undone from the app.** Approval is the last checkpoint.
- **Three file types only.** Customers, policies and claims, with fixed columns.

## Roadmap

| Phase | Status |
|---|---|
| [0. Foundation](learn/phase-0.md) | Done |
| [1. Invented data](learn/phase-1.md) | Done |
| [2. AI model connection](learn/phase-2.md) | Done |
| [3. Uploads and batches](learn/phase-3.md) | Done |
| [4. Data preparation](learn/phase-4.md) | Done |
| [5. Human review and loading](learn/phase-5.md) | Done |
| [6. Ask questions in plain English](learn/phase-6.md) | Done |
| 7. Deployment and finishing touches | Site and API are live, workers aren't hosted |

Each finished phase links to notes written for beginners.

## Contributing and licence

Code contributions aren't open yet, and the project doesn't have a licence yet. Verity is a learning project, not an official Verisk product.
