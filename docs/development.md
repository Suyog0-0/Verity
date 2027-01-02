# Developer guide

How Verity is built, and how to run it on your own computer. To learn what the app does and how to use it, read the [README](../README.md).

[Principles](#principles) · [Run it locally](#run-it-locally) · [Testing](#testing) · [Current limits](#current-limits) · [What comes next](#what-comes-next) · [The phases of V2](#the-phases-of-v2) · [More documentation](#more-documentation)

## Principles

| Principle | In practice |
|---|---|
| **AI proposes** | No part of V2 asks an AI model: fixed rules read questions and prepare batches. [V3](v3/architecture.md) has the parts for one, but none is connected. It may only propose, and never see rows. |
| **Verity enforces** | Rules are frozen before cleaning starts, the work runs in a sealed container, and separate checks compare the result with the original. |
| **Humans approve** | A listed approver sees every row before and after, then approves or rejects. |

The [architecture](learn/technical/architecture.md) shows the parts and the technology, and the [workflows](learn/technical/workflows.md) show how a batch moves through them.

## Run it locally

You need macOS or Linux, [Docker Desktop](https://www.docker.com/products/docker-desktop/), [Node.js](https://nodejs.org) 24.15 or later, [.NET SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 10.0.405, [uv](https://docs.astral.sh/uv/), and a free [Supabase](https://supabase.com) project of your own. You need no AI key and no local model.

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
| `GEMINI_API_KEY`, `MODEL_CHAIN`, `OLLAMA_BASE_URL` | Nothing in the API or the workers, so you can leave them out. Only the old setup check, `scripts/check_setup.py`, reads them | **Yes**, the key |
| `SMTP_*`, `NOTIFY_EMAIL_TO` | Sending emails | **Yes**, the password |
| `FRONTEND_ORIGIN` | The button in an email. Without it, emails have no link | No |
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
npx supabase db push --remote
```

Create the limited database logins. They are saved straight into `.env`:

```bash
VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/provision_db_roles.py
```

In the Supabase dashboard, add yourself under **Authentication → Users** and turn off **Allow new users to sign up**. Then allow your account to approve results:

```bash
VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/approvers.py add you@example.com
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

### 5. Run the workers on your computer

One script runs all three workers in Docker, with a test database, test storage and a mailbox that sends nothing. They are off until you start them, and they cost nothing.

| To | Run |
|---|---|
| Start all three | `./scripts/workers.sh start` |
| See what runs, waits and fails | `./scripts/workers.sh status` |
| Send one made-up batch through all three | `./scripts/workers.sh try` |
| Follow the logs | `./scripts/workers.sh logs prepare` |
| Restart | `./scripts/workers.sh restart` |
| Run the API against the test data | `./scripts/workers.sh api` |
| Stop. The test data is kept | `./scripts/workers.sh stop` |
| Stop and delete the test data | `./scripts/workers.sh reset` |

On the `v3-dev` branch, the API refuses to start while its database or storage is on a hosted project, whatever its environment is called. Use `./scripts/workers.sh api` there. It takes only the sign-in address and its public key from `.env`. [Why](v3/architecture.md#development-database).

`start`, `stop`, `restart` and `logs` also take the name of one worker: `prepare`, `load` or `email`. The others carry on.

```mermaid
flowchart LR
    Y(["You"]) -->|"workers.sh"| K
    P["Live database, storage,<br/>Gmail, internet"] x-. "can't be reached" .-x K
    subgraph mac["Your computer, in Docker Desktop"]
        subgraph closed["Network without a way out"]
            K["prepare, load, email"]
            D[("Test database")]
            S["Test storage<br/>and mailbox"]
        end
        X["Sandbox<br/>no network, one at a time"]
    end
    K <--> D
    K <--> S
    K -->|"prepare starts it"| X
```

*The workers on your computer. Nothing in this picture touches the live project.*

**What you need**

- Docker Desktop, running, with 8 GB of memory (**Settings → Resources**). This was tested on a MacBook Air M2 with 16 GB.
- At least 2 GB of free disk space, or 6 GB before the very first start, which also builds the sandbox image and takes several minutes. The script checks this.
- [uv](https://docs.astral.sh/uv/), only for `try`.

| Part | Limit | Highest measured, with a small batch |
|---|---|---|
| prepare, load, email | 768 MB each | 94, 92 and 31 MB |
| Sandbox, one at a time | 2 GB | 759 MB |
| Test database | 1 GB | 81 MB |
| Test storage and mailbox | 256 MB | 40 MB |
| **Together** | **5.5 GB** | **About 1.1 GB** |

**Good to know**

- **They only see test data.** A batch you finish on the website stays in the live database, and these workers don't touch it. The other way round, the website's [Activity page](activity.md#workers) doesn't show these workers.
- They don't start with macOS or Docker Desktop. After a crash, Docker starts a worker again.
- A worker you stop puts its batch back at once. If one is killed, its batch waits up to 20 minutes for the next try.
- When the computer sleeps or Docker Desktop closes, the work pauses. The jobs wait in the test database.
- Prepare never asks an AI model. It asks you about a spelling or date format it doesn't know, and cleans nothing before you [approve its plan](learn/phase-3-approvals.md). `try` answers and approves by itself, for its own test batch only. To clean your own files without a database, use [`--local`](learn/phase-4.md#try-it).
- **Don't run a large local model next to Docker on 16 GB.** On 23 December 2026, Ollama with `mimo-v2.6:9b` took 8 GB beside Docker, and the MacBook ran out of memory and restarted.
- The status lists recent problems with a short code. It never shows rows or passwords.
- After you pull a new database migration, run `reset` once, then `start`.

#### Workers and the live data

Your `.env` holds the address of your Supabase project. A worker started by hand would read it and begin with everything that waits there. So every worker refuses to start, before it takes a job, unless its database, storage and mail server are on your computer.

To work on one batch of your real project, allow it for that one command. Run this from the `worker` folder, with the full reference shown on the batch page:

```bash
WORKER_ALLOW_HOSTED=yes uv run python -m verity_worker.prepare --batch BATCH_ID
```

`verity_worker.load --batch BATCH_ID` works the same way after an approval. The setting has no effect inside `.env`, so it can't stay on by accident.

> [!WARNING]
> `verity_worker.notify` has no `--batch`, and refuses to start with one. With this setting it sends **real emails**, including all that are already waiting.

To make invented files to upload, follow the [data guide](learn/phase-1.md).

## Testing

These need no credentials and never touch your Supabase project. The worker tests also need Java 21.

### Python

Verity's workers run on **Python 3.12**, and on nothing else: `worker/.python-version`, `worker/pyproject.toml`, both Docker images and GitHub all say so. `worker/uv.lock` fixes the exact version of every package.

[uv](https://docs.astral.sh/uv/) 0.14 gets its own Python 3.12 (also for Apple Silicon) and puts the packages into `worker/.venv`. Your computer's own Python isn't used or changed.

```bash
uv sync --locked --project worker
```

`uv run` then needs no activation. If you'd rather activate it:

```bash
source worker/.venv/bin/activate
```

The tests stop at once under another Python version, and Spark always starts its helpers with the Python that runs the tests. Spark 4.1 needs Java 17 or 21. On a Mac the tests look for Java 21 by themselves.

### Commands

| Command | Checks |
|---|---|
| `uv run --project worker pytest worker/tests` | Workers. What needs a database or Docker is skipped if it isn't there |
| `scripts/test_db.sh` | API and workers, against a temporary database in Docker |
| `cd frontend && npx ng test --watch=false` | Web app |
| `uv run --project worker pytest data_gen` | Invented data |
| `scripts/secret_scan.sh` | That no passwords or keys would be published |

GitHub runs them by itself, with real Spark in the sandbox and a production build of the website. The [results](https://github.com/Suyog0-0/Verity/actions) are public. The [workflow](../.github/workflows/tests.yml) has no password or key, can only read the code, and deploys nothing. It costs nothing while the repository is public. GitHub shows a failed run beside the commit, but it doesn't block a merge.

| When | What runs |
|---|---|
| A pull request is opened or gets a new commit | The website's tests and the secret scan, always. The API and worker tests if the change can affect them. A newer commit stops the older run |
| After a merge into `v3-dev` or `main` | Everything |
| By hand: `gh workflow run Tests --ref <branch>` | Everything |

A branch without a pull request isn't tested.

[`scripts/ci_select.py`](../scripts/ci_select.py) decides what a change can affect. It lists what each group of tests never reads, such as `frontend/` for the workers. Anything else, also a file it doesn't know or a change it can't compare, runs the tests. Before the tests start on GitHub, the listed files are deleted there. So if a test starts to read one of them, it fails, and the list must be corrected. All seven checks always report. One that had nothing to do says so on the page of the run.

Several tests run at the same time, each group with its own database:

- **API:** three groups on one machine, built for release like the live API. The third takes every class the other two don't name, so a new class always runs.
- **Workers:** real Spark takes about 45 minutes, so five machines share it with two parts each. `VERITY_PART=0/10` runs the first of the ten. Every test is in exactly one part, and without the setting they all run. Tests that look at the same Spark run stay together, so it runs once. A part also fails if one of its tests is skipped, because GitHub has everything they need. [`seconds.json`](../worker/tests/seconds.json) holds how long the slow tests take, only to make the parts even. Each log ends with the current times. Update the file when the same machine takes much longer than the others in several runs: GitHub's machines differ by a third from one run to the next.

The workers' machines keep the finished sandbox image and the built PySpark for the next run. Both are made from nothing again every week, and whenever one of their files changes. Packages for the API and the website aren't kept, because fetching them from the cache took as long as downloading them.

To wait for a result, run this in the background and go on working:

```bash
scripts/ci_wait.sh "$(git rev-parse HEAD)" "$(git branch --show-current)"
```

It needs an open pull request or a merged commit. It checks this commit only, stops at the first failure and shows its reason. A second wait for the same run ends at once.

## Current limits

- **No workers for the live data.** The workers run on your computer with test data. A finished or approved batch on the live site waits until its owner runs the matching worker for it. Hosting them is [on hold](deployment.md#workers).
- **The API sleeps.** Render's free plan stops it when idle, so the first request afterwards is slow.
- **Loading can't be undone from the app.** Approval is the last checkpoint.
- **Three file types only.** Customers, policies and claims. They can have [other column names](learn/phase-4-columns.md) and [other text formats](learn/phase-5-text-files.md).
- **The newest steps were tried live only once.** One invented batch passed the questions, both approvals and the final checks on the live site. It was a `Label: value` file and wasn't loaded. The other new formats passed their tests only on a computer. [What was checked where](release-phases-3-5.md#what-is-live).
- **No retention rule.** The files of rejected and replaced results stay in private storage until someone [decides how long](learn/phase-4-output-approval.md#limits).

## What comes next

[V2](versions.md) is complete and live. [V3](v3/roadmap.md), with AI agents, isn't released. It is built on the `v3-dev` branch, while `main` stays the stable V2 line. Read [how the branches work](v3/roadmap.md#branches-and-merging) before you start.

## The phases of V2

V2 was built in phases of its own, which aren't the [phases 0 to 7](learn/README.md) of V1. It had eight requirements:

| Requirement | Phase | State |
|---|---|---|
| Email management | 2 | [Live](activity.md#emails) |
| Worker activity and progress | 2 | [Live](activity.md). The workers aren't hosted |
| Premium questions and explained answers in Ask | 1 | [Live](learn/technical/ask.md) |
| Questions back to the person while preparing, with choices, checkboxes and free text | 3 | [Live](learn/phase-3-approvals.md) |
| First approval, of the cleaning plan, before PySpark runs | 3 | [Live and enforced](learn/phase-3-approvals.md#what-stops-an-unapproved-plan) |
| Second approval, of the cleaned copy, after PySpark and before Great Expectations | 4 | [Live and enforced](learn/phase-4-output-approval.md) |
| Transformations for unfamiliar files | 4 | [Live, without AI](learn/phase-4-columns.md) |
| Text files: other separators, JSON, `Label: value` | 5 | [Live](learn/phase-5-text-files.md) |

Phases 0B and 0C are live: they took the AI model out of Ask. What the later phases contained:

| Phase | Contains | Needs |
|---|---|---|
| 4. Unfamiliar files and the second approval | **Live:** the [second approval](learn/phase-4-output-approval.md), with a preview and a record of what ran, checked by the backend right before Great Expectations. Also [column matching, seven operations, and type and schema checks](learn/phase-4-columns.md). **Left out:** AI suggestions, because a fixed list of names was enough | 3. Works without AI |
| 5. Text files | **[Live](learn/phase-5-text-files.md).** Other separators, JSON and `Label: value`. The format is detected, every value keeps the line it came from, and unclear parts become questions. The same two approvals. No PDF, pictures or scans | 3 and 4 |
| 0D. Several AI providers | Never built. See below | |
| 6. Small AI-written functions | Deferred: it was allowed only if 4 showed a need, and it [hasn't](release-phases-3-5.md#proposal-phase-6). First a threat model, strong isolation, limits, no secrets or open database access, human review and hostile tests. Spark is not a security boundary | 4 and 0D, and an approved design of its own |

**AI models.** V2 has none. Phase 0D was never built. The [V3 roadmap](v3/roadmap.md) replaces it, and lists what must be decided before any model is used. V3's code is built so far with a fake model in the tests only.

## More documentation

| To learn about | Read |
|---|---|
| What V1, V2 and V3 are | [Versions](versions.md) |
| Everything, with links | [Documentation index](learn/README.md) |
| What was built in each phase, and what is open | [Phase summary](learn/phase-summary.md) |
| Hosting and releases | [Deployment guide](deployment.md), [release plan for phases 3 to 5](release-phases-3-5.md) |
| How the app looks, and why | [Design notes](design.md) |

## Contributing and licence

Code contributions aren't open yet, and the project doesn't have a licence yet. Verity is a learning project, not an official Verisk product.
