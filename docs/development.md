# Developer guide

How Verity is built, and how to run it on your own computer. To learn what the app does and how to use it, read the [README](../README.md).

[Principles](#principles) · [Run it locally](#run-it-locally) · [Testing](#testing) · [Current limits](#current-limits) · [More documentation](#more-documentation)

## Principles

| Principle | In practice |
|---|---|
| **AI proposes** | A model may suggest what an unknown spelling means, or write a query. It never sees rows and never writes the cleaning code. |
| **Verity enforces** | Rules are frozen before cleaning starts, the work runs in a sealed container, and separate checks compare the result with the original. |
| **Humans approve** | A listed approver sees every row before and after, then approves or rejects. |

The [architecture](learn/technical/architecture.md) shows the parts and the technology, and the [workflows](learn/technical/workflows.md) show how a batch moves through them.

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
| See what is waiting | `uv run python -m verity_worker.status` |

> [!WARNING]
> The email worker sends **real emails** to `NOTIFY_EMAIL_TO`, including any that are already waiting.

A worker that stays running, and the status command, need the `20261223200000_worker_status.sql` migration. The `--batch` and `--once` options don't.

To make invented files to upload, follow the [data guide](learn/phase-1.md).

## Testing

These need no credentials and never touch your Supabase project. The worker tests also need Java 21.

| Command | Checks |
|---|---|
| `scripts/test_db.sh` | API and workers, against a temporary database in Docker |
| `cd frontend && npx ng test --watch=false` | Web app |
| `uv run --project worker pytest data_gen` | Invented data |
| `scripts/secret_scan.sh` | That no passwords or keys would be published |

## Current limits

- **Workers are manual.** A finished or approved batch waits until someone runs the matching worker. [Hosting them](deployment.md#workers) is ready but not live.
- **The API sleeps.** Render's free plan stops it when idle, so the first request afterwards is slow.
- **Loading can't be undone from the app.** Approval is the last checkpoint.
- **Three file types only.** Customers, policies and claims, with fixed columns.

## More documentation

| To learn about | Read |
|---|---|
| Everything, with links | [Documentation index](learn/README.md) |
| What was built in each phase, and what is open | [Phase summary](learn/phase-summary.md) |
| Hosting and releases | [Deployment guide](deployment.md) |
| How the app looks, and why | [Design notes](design.md) |

## Contributing and licence

Code contributions aren't open yet, and the project doesn't have a licence yet. Verity is a learning project, not an official Verisk product.
