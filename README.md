<h1 align="center">
  <img src="docs/assets/verity-hero.svg" width="100%" alt="Verity: turn messy insurance data into information you can trust. A messy file with an impossible date, a negative amount and an empty value becomes an approved, checked file.">
</h1>

<p align="center">
  <b>Verity helps insurance teams turn messy files into checked, approved data, and then ask questions about it in plain English.</b>
</p>

<p align="center">
  <a href="#project-status">Phases 0–3 complete, 4–7 planned</a> · Angular · ASP.NET Core · Python · Supabase
</p>

> [!NOTE]
> **What works today:** signing in, uploading files, checking them and finishing a batch. AI cleaning, approval and questions are still to come. This page always says which is which.

**Jump to:** [The problem](#the-problem) · [What Verity does](#what-verity-does) · [How it works](#how-it-works) · [Status](#project-status) · [Technology](#technology) · [Security](#security-and-trust) · [Set it up](#set-it-up) · [Learn more](#learn-more)

## The problem

Insurance data usually comes from several systems, exported as CSV files (plain tables that open in any spreadsheet program). Each system has its own habits, so the files arrive with mistakes:

| What you find in a file | Why it causes trouble |
|---|---|
| A claim dated `31/02/24` | That day doesn't exist, so the claim drops out of monthly reports |
| A claim amount of `-450.00` | Totals and averages come out too low |
| `North East`, `N. EAST` and `northeast` | One region is counted as three |
| The same customer listed twice | Customer numbers look higher than they are |
| A claim for a policy nobody can find | It can't be linked to a customer |
| An empty age | Any comparison by age is incomplete |

Each mistake is small. Together they mean nobody can fully trust the report. Fixing them by hand is slow, and letting an AI change the data unchecked is risky, because nobody can say what it changed or why.

**The goal:** AI does the slow work, fixed rules check it, and a person approves the result before anyone uses it. That is the finished product. Today, Verity covers the first step: getting the right files in safely.

## What Verity does

Verity has two parts.

| Prepare: first step works today | Ask: planned |
|---|---|
| **Turns messy files into approved data.** | **Answers questions about approved data.** |
| Receives and checks customer, policy and claim files *(works today)* | Takes a question, such as "What is the average claim by age group?" |
| Finds problems and suggests cleaning rules | Writes a database query and checks that it's safe |
| Cleans a copy of the data in a sealed-off space, then checks the result | Reads the data without being able to change it |
| Waits for a person to approve | Replies with a short answer and a chart |

## How it works

### The whole system

<img src="docs/assets/verity-system-overview.svg" width="100%" alt="You use the web app. The web app talks to the backend. The backend keeps files and records in private storage, which wakes the worker. In Phase 4 the worker will use AI models and a sealed sandbox.">

You work in the web app, and the backend checks everything you ask for. The worker is a separate program for jobs that take time. Today it sends emails. The AI connection and the sandbox (a sealed-off space for running code) are built and tested, but no part of the product uses them yet.

### Uploading files: working today

<img src="docs/assets/verity-ingestion-flow.svg" width="100%" alt="Create a batch, upload CSV files, check each file, track what is missing, and finish the batch. All five work today. Cleaning starts in Phase 4.">

A **batch** is a set of files that belong together. You can upload them in any order, and Verity tells you what's missing. Finishing a batch locks its files. **Nothing is cleaned yet:** a finished batch waits for Phase 4.

These are screenshots of the real app, with invented data:

<img src="docs/assets/verity-screen-batch.png" width="100%" alt="A batch page. The customers file was rejected because a column is missing, policies are not uploaded, and the claims file is valid but waiting for policies. A side panel lists what is needed before the batch can be finished.">

| Sign in | See every batch and its next step |
|---|---|
| <img src="docs/assets/verity-screen-sign-in.png" alt="The sign-in page, with email and password fields."> | <img src="docs/assets/verity-screen-batches.png" alt="The batch list, showing each batch's files, status and next step."> |

### Prepare: from messy files to approved data

<img src="docs/assets/verity-prepare-workflow.svg" width="100%" alt="Eight steps. Uploading works today. Planned: inspect the data, find problems, suggest rules, clean in a sandbox, check the result, a person approves, and the data is ready for questions.">

Only step 1 exists today. The cleaning rules will be fixed before any code runs, so the AI can't relax a rule to make its own work pass. If you say no, nothing is loaded.

### Ask: from a question to an answer

<img src="docs/assets/verity-ask-workflow.svg" width="100%" alt="Six planned steps: ask a question, understand it, write a query, check the query, read approved data, and show the answer with a chart.">

This part is planned. SQL is the language databases understand. The AI will only write a draft in it, and Verity will check that draft before it can read anything.

### Who does what

<img src="docs/assets/verity-agent-human-roles.svg" width="100%" alt="AI proposes: it studies data, suggests rules, writes code and explains results. Verity enforces: it limits access, checks files, seals off AI code and blocks bad results. Humans approve: they review changes and have the last word.">

This is the idea behind the whole project. The AI can suggest anything, but it can't approve its own work.

## Project status

| Phase | What it adds | Status |
|---|---|---|
| 0 | Technical foundation and the sealed sandbox | Complete |
| 1 | Invented insurance data with planted mistakes | Complete |
| 2 | Connection to AI models, with a backup when one is busy | Complete |
| 3 | File uploads, checks and email notices | Complete |
| 4 | AI inspects and cleans the data | Planned |
| 5 | Review and approval | Planned |
| 6 | Ask: questions, answers and charts | Planned |
| 7 | Final polish and deployment | Planned |

Verity runs on your own computer. It isn't deployed anywhere yet.

<details>
<summary><b>Known limits</b></summary>

- **Busy AI models.** Gemini's free tier often replies that it's overloaded. A local model covers this on your computer, but there's no backup in the cloud. `gemini-3.8-flash` hasn't yet given a successful answer in our checks.
- **Memory.** The local AI model (8.8 GB) and Spark don't fit in 16 GB of memory together, so the model unloads after each answer.
- **Emails** go out only while the worker is running, and need a network that allows SMTP, the standard way to send mail. In rare cases one can arrive twice.
- **Old files stay.** Rejected and replaced files aren't deleted from storage yet.
- **Moving the project folder** breaks the database connections until you update the certificate path in `.env`. They stop working rather than connect unchecked.

</details>

## Technology

| Tools | Why Verity uses them |
|---|---|
| **Web app**<br>Angular 22, TypeScript 6, Tailwind CSS 4 | The screens you use |
| **Backend**<br>ASP.NET Core on .NET 10 | Checks who you are, and every request and file |
| **AI models**<br>Gemini, Ollama | Gemini runs in the cloud. Ollama runs a model on your computer as a backup |
| **AI control**<br>Pydantic 2.14, LangGraph 1.3 | Pydantic rejects AI replies in the wrong shape. LangGraph will run the cleaning steps in order *(from Phase 4)* |
| **Data work**<br>Python 3.12, PySpark 4.1, Great Expectations 1.25 | PySpark will clean large tables, and Great Expectations will check the result *(from Phase 4)* |
| **Storage**<br>Supabase: PostgreSQL 17 and file storage | Keeps records, files and sign-ins |
| **Isolation**<br>Docker | Runs AI-written code in a sealed space |

Everything uses free tiers.

## Security and trust

**Uploaded data, private evaluation answers and application credentials are kept in separate security boundaries.**

**Working today**

- **Private files.** Nobody can open an uploaded file with a public link.
- **Sign-in.** The backend checks who you are on every request for your data.
- **Separate users.** The database itself refuses to show one user another's rows. This is called row-level security.
- **Limited upload links.** Each link, called a signed URL, works for one file, for 10 minutes, and can't replace a stored file.
- **File fingerprints.** A SHA-256 code is calculated from a file's exact contents. Comparing it before and after shows that the file arrived unchanged.
- **Private answer key.** The list of planted mistakes stays outside this repository. The AI and the sandbox never receive it.
- **Secrets.** Passwords and keys live only in a local `.env` file that Git ignores, and a scan checks for leaks.

**Coming next**

- **Sealed sandbox** (built and tested, used from Phase 4). AI-written code gets no internet, no passwords and limited memory.
- **Human approval** (Phase 5). Nothing is loaded without a person's yes.

All data in this project is invented. Never upload real customer data.

<details>
<summary><b>For developers: what happens during an upload</b></summary>

When a file is accepted, Verity saves the upload record and its email notice together, so one can't exist without the other. PostgreSQL then signals the worker that an email is waiting. Nothing has to keep checking for new files.

```mermaid
sequenceDiagram
  actor U as You (web app)
  participant A as Backend
  participant S as Private storage
  participant D as PostgreSQL
  participant W as Worker
  U->>A: New file: name, size, fingerprint
  A-->>U: Upload link for this file only
  U->>S: Send the file
  U->>A: Done
  A->>S: Read it back and check it
  A->>D: Save the result and the email together
  D-->>W: An email is waiting
  W->>U: Email: what arrived, what's missing
```

[Phase 3 notes](docs/learn/phase-3.md) explain each step.

</details>

## Set it up

### 1. What you need

- macOS or Linux, with Docker Desktop running
- Node.js 24.15 or newer
- .NET SDK 10.0.405
- [uv](https://docs.astral.sh/uv/) (installs Python for you) and Java 21
- A free [Supabase](https://supabase.com) project and a free Gemini API key
- Optional: [Ollama](https://ollama.com) with `mimo-v2.6:9b`, as the backup AI model

### 2. Get the code

Run every command on this page from the main `Verity` folder, unless it starts with `cd`.

```bash
git clone https://github.com/Suyog0-0/Verity.git && cd Verity
```

```bash
npm ci && npm ci --prefix frontend
```

This installs the Supabase command-line tool and the web app's packages. The backend and worker install theirs the first time they run. No credentials needed.

### 3. Add your settings

```bash
cp .env.example .env && chmod 600 .env
```

This creates your private settings file, readable only by you. Open it and fill in your own values. [Where to find each value](docs/learn/phase-0.md#setting-up-env).

<details>
<summary><b>What each setting is for</b></summary>

| Setting | Used by | Secret? |
|---|---|---|
| `SUPABASE_URL`, `SUPABASE_PROJECT_REF`, `SUPABASE_JWKS_URL` | Backend and setup checks | No |
| `SUPABASE_PUBLISHABLE_KEY` | Web app, for signing in | No, it's meant to be public |
| `DATABASE_URL` | Setup scripts only | **Yes** |
| `VERITY_API_DB`, `VERITY_WORKER_DB` | Backend and worker. Step 4 fills these in | **Yes** |
| `SUPABASE_S3_*` | Backend, for file storage | The two access keys, **yes** |
| `GEMINI_API_KEY` | Worker | **Yes** |
| `MODEL_CHAIN` | Worker: which AI models to try, in order | No |
| `OLLAMA_BASE_URL` | Worker, on your computer only | No |
| `SMTP_*`, `NOTIFY_EMAIL_TO` | Sending emails | The password, **yes** |
| `VERITY_EVAL_DIR`, `VERITY_DATA_SEED` | Making invented data | The seed, **yes** |

</details>

### 4. Prepare the database (once)

Sign in to Supabase and choose your project. Your browser opens, and you may be asked for the database password:

```bash
npx supabase login
```

```bash
npx supabase link
```

Create the tables, security rules and private file storage in that project:

```bash
npx supabase db push
```

Give the backend and the worker their own limited database logins, saved straight into `.env`. This needs `DATABASE_URL`:

```bash
uv run --project worker python scripts/provision_db_roles.py
```

Then, in the Supabase dashboard:

1. Create your login under **Authentication → Users → Add user**.
2. Turn off **Allow new users to sign up**, so strangers can't register.

### 5. Start Verity

Use a separate terminal for each, starting from the main folder.

| Part | Command | Credentials |
|---|---|---|
| Backend | `cd backend && dotnet run --project Verity.Api` | Needs `.env` |
| Web app | `cd frontend && npx ng serve` | None of its own |
| Worker (optional) | `cd worker && uv run python -m verity_worker.notify` | Needs `.env` |

Open <http://localhost:4200> and sign in. Developers can explore the backend at <http://localhost:5080/swagger>.

> [!WARNING]
> The worker sends **real emails** to `NOTIFY_EMAIL_TO`. While it's off, emails wait safely in the database.

### 6. Make some test data

Create a private seed, once. The seed is a random starting value that gives you the same invented data every time:

```bash
python3 -c 'import secrets; print("VERITY_DATA_SEED=" + secrets.token_hex(32))' >> .env
```

Create the files:

```bash
uv run --project worker python data_gen/generate.py
```

This makes about 5,000 customers, 8,000 policies and 4,700 claims in `data/`, with planted mistakes for Verity to find later. Keep the seed and the answer key it creates outside the project to yourself.

### 7. Run the tests

None of these need credentials, touch your Supabase project or send an email.

| Command | What it checks |
|---|---|
| `scripts/test_db.sh` | Backend and worker, against a temporary database in Docker |
| `cd frontend && npx ng test --watch=false` | The web app |
| `uv run --project worker pytest data_gen` | The invented data |
| `scripts/secret_scan.sh` | That no passwords or keys would be published |

There are 129 tests: 52 for the backend, 56 for the worker, 12 for the web app and 9 for the invented data.

`docker build -t verity-sandbox:phase0 worker/sandbox && scripts/sandbox_selftest.sh` proves that the sandbox is sealed. It doesn't work from a fresh copy yet, because a small sample file it needs is missing from the repository.

To check your own setup, run this. It needs a complete `.env`. It only reads from your Supabase project, makes a few tiny calls to the AI models, and signs in to your email account without sending anything:

```bash
uv run --project worker python scripts/check_setup.py
```

## Find your way around

```text
frontend/     The web app
backend/      The backend and its tests
worker/       Emails, the AI model connection and the sandbox
data_gen/     Makes the invented data
supabase/     Database tables and security rules
scripts/      Setup, checks and tests
docs/         Pictures and learning notes
```

## Learn more

Each phase has notes in plain English, written for beginners:

| Notes | What you'll learn |
|---|---|
| [Phase 0: foundation](docs/learn/phase-0.md) | How the parts start, how the sandbox is sealed, and how to fill in `.env` |
| [Phase 1: invented data](docs/learn/phase-1.md) | What the three files contain, and why the seed and answer key stay private |
| [Phase 2: AI models](docs/learn/phase-2.md) | How Verity picks a model, checks its reply and copes when one is busy |
| [Phase 3: file uploads](docs/learn/phase-3.md) | How batches, upload links, fingerprints and email notices work |

## About this project

Verity is a learning project, built one phase at a time. It isn't an official Verisk product and has no connection with Verisk.

Reports of bugs and security problems are welcome as [issues](https://github.com/Suyog0-0/Verity/issues). Please never include real personal data, insurance data or passwords. Code contributions aren't open yet, and the project doesn't have a licence yet.
