# Phase 0: Foundation

> **In simple words:** We set up all the tools Verity needs and checked that they work together. This gave us a safe place to build everything else.

| | |
|---|---|
| **Status** | Completed |
| **Built** | 21 December 2026, commit `33a9694` |

## Goals and requirements

**Goals**

- Prove that every tool works on one computer before writing features.
- Show that a script can reach the database, the file storage, the AI models and the mail server.
- Build a container in which untrusted code can do no harm.

**Requirements**

- No cost: free plans and free tools only.
- Exact, pinned versions.
- No password or key in Git, checked before every commit.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | Three separate projects (Angular, ASP.NET Core, Python) in one repository. Untrusted code and trusted checks run in two different containers |
| APIs and integrations | `GET /health`. Read-only checks against Supabase, Gemini, Ollama and Gmail |
| Database changes | None |

## How it was built

Phase 0 builds no product features. It makes sure every tool works on this Mac before we write real code, so later problems are about our code and not about the setup.

## 1. The repository at the end of Phase 0

```
verity/
├── frontend/          Angular app (what the user sees in the browser)
├── backend/           ASP.NET Core API (the only public server)
│   ├── Verity.Api/        Program.cs + Endpoints/ Application/ Domain/ Infrastructure/
│   └── Verity.Api.Tests/  xUnit tests
├── worker/            Python worker (agent + PySpark + Great Expectations)
│   ├── verity_worker/     the worker's code (just an entry point for now)
│   ├── tests/             pytest tests
│   ├── sandbox/           Docker image that runs untrusted code
│   └── rules/             fixed quality rules (empty until Phase 4)
├── data_gen/          synthetic data generator (Phase 1)
├── supabase/          Supabase CLI config; migrations/ stays empty until Phase 3
├── scripts/           check_setup.py, sandbox_selftest.sh, secret_scan.sh
├── docs/learn/        these notes
├── .github/workflows/ empty until later phases
├── .env.example       every setting name, with placeholder values
└── .gitignore         keeps secrets, build output and data out of Git
```

Later phases filled the empty folders and added more files. Since 26 December 2026, `.github/workflows/` holds the [automatic tests](../development.md#testing).

There are three separate projects: Angular (npm), .NET (NuGet) and Python (uv). Each has its own dependency file and its own tests, so you can work on one without the others.

**Why three languages?** Angular is the user interface. ASP.NET Core is a fast, strongly typed API that is cheap to host. Python is where the data tools live: PySpark, Great Expectations and LangGraph exist only in Python.

## 2. Installed versions

| Tool | Version | Why this version |
|---|---|---|
| Node.js | 24.24.0 (already installed) | Angular 22 needs Node `^22.22.3 \|\| ^24.15.0 \|\| >=26` |
| Angular / CLI | 22.3.4 / 22.3.2 | Current Angular 22 release |
| TypeScript | 6.0.3 | Angular 22's compiler requires `>=6.0 <6.1`. TypeScript 7 does **not** work with it. |
| Tailwind CSS | 4.3.5 | Styling |
| Angular CDK | 22.3.4 | Accessible building blocks (dialogs, focus handling) without a pre-designed look |
| ECharts | 6.1.0 | Charts, used directly without a wrapper library |
| .NET SDK | 10.0.405 (runtime 10.0.16), pinned in `backend/global.json` | .NET 10 is the long-term-support release; 10.0.405 includes the Dec 2026 security fixes. Older SDKs (9.0.305, 10.0.103) stay installed. |
| ASP.NET packages | OpenApi 10.0.16, Swashbuckle SwaggerUI 10.3.1 | API documentation |
| Tests (.NET) | xunit.v3 4.0.4, Mvc.Testing 10.0.16 | Starts the API in memory for tests |
| Python | 3.12.16 (uv-managed) | Separate from Anaconda, so nothing clashes |
| PySpark | 4.1.4 | Great Expectations 1.25 requires PySpark **below 4.2** |
| Great Expectations | 1.25.0 | Data-quality checks |
| LangGraph | 1.3.5 | Agent workflow (used from Phase 4) |
| google-genai | 3.12.0 | Gemini client |
| Java | Temurin 21 (already installed) | Spark 4.1 supports Java 17 and 21. Your default Java 23 is left alone. |
| Supabase CLI | 3.7.0 (root `package.json`) | Migrations later. Nothing was pushed. |
| GitHub CLI | 2.108.0 (Homebrew) | Login and pushes to the public repo |
| Sandbox base image | `eclipse-temurin:21-jre-noble@sha256:24993b03…` | Java 21 on Ubuntu 24.04, which ships Python 3.12 |

## 3. Angular: how it starts and builds

- `src/main.ts` starts the app and loads the root component `App` (`src/app/app.ts`).
- **Standalone components**: every component lists what it uses in `imports`, so there is no central module file.
- **Signals** (`signal('Verity')`) are values that update the page automatically when they change.
- Tailwind is wired in through `.postcssrc.json`, plus `@import "tailwindcss";` in `src/styles.css`.
- `tsconfig.json` has `"strict": true`, so TypeScript catches missing nulls and wrong types at build time.

```bash
cd frontend
npx ng serve                 # dev server on http://localhost:4200, reloads on save
npx ng build                 # production build into frontend/dist/
npx ng test --watch=false    # unit tests (Vitest)
```

## 4. ASP.NET Core: how it starts and tests

- `Program.cs` is the whole startup. It registers services (dependency injection), builds the app, adds routes and runs it.
- `Endpoints/HealthEndpoints.cs` maps `GET /health`, which returns `{"status":"ok","service":"verity-api",...}`. It gets the time from `TimeProvider`, which is registered in Program.cs. Asking for a service as a parameter like this is dependency injection in action.
- In Development mode the app also serves the OpenAPI description at `/openapi/v1.json` and Swagger UI at `/swagger`.
- The test uses `WebApplicationFactory<Program>`, which starts the real API **in memory** and calls `/health` without opening a port.
- `global.json` does two jobs. It pins the SDK to 10.0.405 (`rollForward: latestPatch` allows newer 10.0.4xx security patches, never a different feature band), and it tells `dotnet test` to use the new Microsoft Testing Platform, which xUnit v3 needs on the .NET 10 SDK.

```bash
cd backend
dotnet build
dotnet test
dotnet run --project Verity.Api      # http://localhost:5080/health and /swagger
```

## 5. The Python worker

uv manages the worker: `pyproject.toml` lists the pinned packages, and `uv.lock` records the exact version of every one of the 82 packages.

```bash
cd worker
uv sync                          # create .venv exactly from uv.lock
uv run python -m verity_worker   # prints the installed versions
uv run pytest                    # PySpark + Great Expectations compatibility tests
```

`tests/test_spark_gx.py` is the proof that PySpark 4.1.4 and GX 1.25.0 work together. It covers the core ideas:

- A **DataFrame** is a table spread across Spark's workers. Here it's a few rows.
- **Transformations** (`select`, `initcap`, `trim`, `distinct`) only *describe* the work, so nothing runs yet. Spark is **lazy**.
- An **action** (`collect`, `count`) makes Spark plan the work and run it.
- Great Expectations takes the DataFrame as a **batch** and checks an **expectation**: age between 0 and 120. It correctly reports one bad row (age 250).

`tests/conftest.py` points Spark at Java 21, because this Mac's default `java` is 23.

## 6. The Spark sandbox image

Later, the AI agent will *write* PySpark cleaning code. We must not trust that code, so it only ever runs inside this container.

The image (`worker/sandbox/Dockerfile`):

1. Starts from Temurin Java 21 on Ubuntu 24.04. The base is pinned by its **multi-architecture digest**, so the same pin works on your Mac (arm64) and on GitHub's servers (amd64).
2. Installs Python 3.12 and a virtual environment, then installs PySpark and GX from `requirements.lock`. That lockfile has a **hash for every file**, so a tampered download is refused.
3. Adds a user with UID 10001 and runs as that user, not root.
4. Copies in `spark-defaults.conf`, which makes Spark bind to `127.0.0.1` and write Parquet with gzip compression (see section 8).

The run flags (`scripts/sandbox_selftest.sh`) are the actual security boundary:

| Flag | What it stops |
|---|---|
| `--network none` | Any internet or DNS access (data can't be sent out) |
| `--read-only` + `/in` mounted `:ro` | Changing the input file or the image |
| only `/out` writable | Writing anywhere except the output folder |
| `--tmpfs /tmp:noexec` | Running programs dropped into the scratch space |
| `--user 10001` | Root privileges |
| `--cap-drop ALL`, `no-new-privileges` | Kernel privileges, including gaining them later |
| `--memory 2g --cpus 2 --pids-limit 512` | Using up the machine (memory, CPU, endless processes) |
| watchdog (300 s) | Running forever |
| no `-e`/`--env-file`, no Docker socket mount | Reaching secrets or controlling Docker |

Great Expectations checks run in a **second, trusted container**. It sees the output (read-only) and the frozen rules. The untrusted container never sees the rules, so generated code can't edit or read them to "make tests pass".

```bash
docker build -t verity-sandbox:phase0 worker/sandbox
scripts/sandbox_selftest.sh
```

## 6a. AMD64 build (GitHub's servers use AMD64)

```bash
docker buildx build --platform linux/amd64 --load -t verity-sandbox:phase0-amd64 worker/sandbox
scripts/sandbox_selftest.sh verity-sandbox:phase0-amd64
```

- It uses a **separate tag**, so the ARM64 image `verity-sandbox:phase0` is untouched.
- It runs under emulation on the Mac, so it's slow, but it proves the same Dockerfile and lockfile work on AMD64.
- Result: `x86_64`, Java 21.0.13.1, Python 3.12.3, PySpark 4.1.4, GX 1.25.0, user 10001. All isolation checks passed, and GX flagged the 1 bad row.
- During the build, the Mac's free disk never went below 13 GB. The build watched it and would have stopped at 8 GB.

## 7. Integration checks and secrets

`scripts/check_setup.py` is **read-only** and prints one status per check:

| Status | Meaning |
|---|---|
| PASS | The request completed and the answer was checked |
| FAIL | Something is wrong on our side: bad key, wrong model name (`404 NOT_FOUND`), invalid output |
| BLOCKED | A credential is missing from `.env` |
| UNAVAILABLE | The provider is overloaded (HTTP `503`/`504`). Not our fault, but **not a pass** either. |

The exit code is `0` only when every check passed, `1` if anything failed, and `2` if something was blocked or unavailable. `--self-test` checks the error classification without touching the network.

### Setting up `.env`

Copy `.env.example` to `.env` (it's git-ignored), then fill in each value. Never paste these values anywhere else.

| Variable | Where to get it | Secret? |
|---|---|---|
| `SUPABASE_PROJECT_REF`, `SUPABASE_URL`, `SUPABASE_JWKS_URL` | Already filled in; they're public project addresses | No |
| `SUPABASE_PUBLISHABLE_KEY` | Supabase dashboard → Project Settings → API Keys | No (safe in a browser) |
| `DATABASE_URL` | Supabase dashboard → **Connect** → Session pooler, with your database password | **Yes** |
| `SUPABASE_S3_ENDPOINT`, `SUPABASE_S3_REGION` | Storage → S3 Configuration (copy the endpoint shown there) | No |
| `SUPABASE_S3_ACCESS_KEY_ID`, `SUPABASE_S3_SECRET_ACCESS_KEY` | Storage → S3 Configuration → New access key | **Yes** |
| `GEMINI_API_KEY` | Google AI Studio → Get API key. Use a project **without** a billing account so it stays on the free tier. | **Yes** |
| `MODEL_CHAIN`, `OLLAMA_BASE_URL` | Leave them out. Only this phase's setup check reads them, and the key above. Verity needs no AI model and no Ollama now | No |
| `SMTP_USER`, `SMTP_APP_PASSWORD` | Your Gmail address, plus an App Password (Google Account → Security → 2-Step Verification → App passwords) | **Yes** (the password) |
| `NOTIFY_EMAIL_TO` | Where Verity sends notices (used from a later phase) | Personal |
| `VERITY_EVAL_DIR` | A folder **outside** the repo for the private answer key (used from a later phase) | No |

Later phases added the three database logins `VERITY_API_DB`, `VERITY_WORKER_DB` and `VERITY_READER_DB`, which a script fills in, and `VERITY_DATA_SEED`. The [developer guide](../development.md#2-add-your-settings) lists every setting.

Run `chmod 600 .env` so only your user can read it.

- Supabase: JWKS signing keys; Postgres version, user and table list over an **SSL, read-only** connection; and the Storage bucket list (listing only, no uploads).
  - Read-only is set per transaction (`conn.read_only = True` sends `BEGIN READ ONLY`). The Supabase pooler silently ignores connection start-up options, so the first version of this check, which used `-c default_transaction_read_only=on`, was **not** actually read-only. It only ever ran `SELECT`s, so nothing changed, but the check now proves the guard: a test write fails with `ReadOnlySqlTransaction`.
  - SSL is checked on our own link to the pooler (`sslmode=require`). The server's `pg_stat_ssl` view only describes the pooler's hop to the database, which is why it said `ssl=false` at first.
- Gemini: the live model list, then one tiny call to each model in `MODEL_CHAIN`. Each call times out after 30 s with one retry, so a busy model fails fast and the chain moves on. The output limit is 1024 tokens, because thinking models use tokens before they answer (60 cut the reply short).
- Ollama: one tiny call to `mimo-v2.6:9b`. It sends `keep_alive: 0`, so the 8.8 GB model unloads right away.
- Fallback: puts a deliberately invalid model first and shows which model really answered.
- Every model must return `{"ok": true, "answer": 5}`, which is checked with a Pydantic model. Free text doesn't count.
- Gmail: STARTTLS and login only. No email is sent.

`scripts/secret_scan.sh` runs gitleaks over every file Git would commit. It also checks that `.env` is ignored, that `.env.example` has placeholders only, and that the built frontend contains no server secrets. Run it before every commit.

## 8. Problems we hit and how we fixed them

1. **Spark couldn't start inside the sandbox.** With `--network none`, the container can't look up its own hostname, and Java's `getLocalHost` failed. Fix: bind Spark to `127.0.0.1` (image settings plus `--hostname localhost`). The loopback address works without a network, so isolation is unchanged.
2. **Writing Parquet failed.** Spark's default compression (snappy) unpacks a native library into `/tmp` and loads it. Our `/tmp` is `noexec` on purpose. Fix: make **gzip** the default in `spark-defaults.conf`, because gzip uses Java's built-in zlib. We did **not** make `/tmp` executable.
3. **`dotnet test` refused to run** on the .NET 10 SDK with xUnit v3. Fix: opt in to Microsoft Testing Platform in `backend/global.json`.
4. **The AMD64 sandbox build ran out of space.** The limit was Docker Desktop's 8 GB virtual disk, not the Mac's disk. After the limit was raised to 20 GB, the build passed (see section 6a).
5. **The Postgres check wasn't really read-only, and SSL looked off.** Both came from the Supabase pooler (see section 7). Fixed in `check_setup.py`.
6. **Gemini returned `503 UNAVAILABLE`.** Google's message said the model was "experiencing high demand". That's a temporary problem on Google's side, not our key or model IDs. The fallback chain handled it: Ollama answered.

## 9. Measured memory and disk

The sandbox peak comes from the container's own memory counter (`/sys/fs/cgroup/memory.peak`).

| State | Sandbox peak | Host memory free | Swap |
|---|---|---|---|
| Model unloaded | 853 MB | 49–52% | unchanged |
| Model loaded (8.8 GB) | 764 MB | **22%** | grew to about 7 GB |
| After `ollama stop` | 978 MB | 77–81% | falling |
| Final re-runs | 620–852 MB | — | — |

**Rule:** unload the local model before Spark runs. The 2 GB sandbox limit leaves about 2× headroom over the measured peak.

**Disk used by Phase 0:** about 0.4 GB `frontend/node_modules`, 0.75 GB `worker/.venv`, 0.13 GB Supabase CLI, 0.76 GB NuGet cache, and 2 GB for the sandbox image in Docker.

## 10. GitHub repository

- Public repository: https://github.com/Suyog0-0/Verity (default branch `main`).
- The Phase 0 baseline is commit `33a9694` (`chore: establish clean Verity project baseline`), with 65 files. The earlier Phase 0 commits were combined into this one in Phase 1. The project files are byte-for-byte the same.
- Commits use GitHub's private **noreply** address. It's set for this repository only (`git config --local user.email`), so your personal email never appears in public history.
- Before the push, personal details were removed (the Gmail address in `Verity_prompt.md` and `.env.example`). `scripts/secret_scan.sh` and gitleaks found no leaks.
- **Public repo, so GitHub Actions minutes on standard runners cost nothing.** No payment method is on file, so nothing can be billed. Workflows will use standard GitHub-hosted runners only.
- Pushing used `gh`'s credential helper for that single command, so the global Git config wasn't changed.

## 11. Test results (last run)

| Suite | Command | Result |
|---|---|---|
| Angular build + tests | `npx ng build`, `npx ng test --watch=false` | pass, 2/2 |
| API build + tests (SDK 10.0.405) | `dotnet build`, `dotnet test` | 0 warnings, 1/1 |
| API live | `dotnet run` then `/health`, `/openapi/v1.json`, `/swagger` | 200 on all three |
| Worker (PySpark + GX) | `uv run pytest` | 3/3 |
| Sandbox isolation + GX | `scripts/sandbox_selftest.sh` | all walls hold; GX flags 1 bad row |
| Sandbox on AMD64 (emulated) | `scripts/sandbox_selftest.sh verity-sandbox:phase0-amd64` | all walls hold; GX flags 1 bad row |
| Integration | `scripts/check_setup.py` | JWKS, Postgres 17.12 (SSL, read-only), Storage, Ollama, fallback and Gmail login pass. `gemini-helium` has returned valid structured answers, but Google's overload is intermittent: some calls get `503`. `gemini-3.8-flash` returned only `503`/`504`, so it's unverified. |
| Secrets | `scripts/secret_scan.sh` | no leaks |

## 12. What was open, and what became of it

| Open at the end of Phase 0 | Since then |
|---|---|
| `gemini-3.8-flash` had only answered `503` or `504` | Verity doesn't call a model any more ([Phase 2](phase-2.md#what-changed-later)) |
| A separate GitHub Actions budget | Not needed. The [automatic tests](../development.md#testing), added on 26 December 2026, are free because the repository is public |
| Testing that users are kept apart in the database | Done in [Phase 3](phase-3.md) and extended in Phases 4 to 6. `scripts/test_db.sh` runs these tests |

## 13. What you should be able to explain after Phase 0

1. **Three projects, one repo.** Angular (npm), ASP.NET Core (NuGet) and the Python worker (uv) each have their own lockfile and tests.
2. **Pinning.** Exact versions plus lockfiles, `global.json` for .NET, and an image **digest** for Docker. The same commands give the same result on any machine.
3. **Spark is lazy.** Transformations only describe the work; an action (`count`, `write`) runs it.
4. **Two containers for safety.** Untrusted Spark code runs with no network, no secrets and a read-only disk. A separate trusted container checks the result with Great Expectations rules the untrusted code never sees.
5. **Secrets.** They live only in `.env`, and every commit is scanned. A public repo makes this non-negotiable.
6. **Honest checks.** A test that never completed isn't a pass. That's why `UNAVAILABLE` and `BLOCKED` exist.

## Testing and validation

Section 11 holds the results of that time. Every part passed except one Gemini model, which Google reported as overloaded.

## Outcome

A working skeleton of all three projects, a tested sandbox, a setup check and a secret scan. Every later phase used them.

## Known limitations

- The first setup was checked on one Mac only.
- The sandbox build for AMD64 was tested through emulation, not on a real AMD64 computer.

## What changed later

- The original brief named Next.js and FastAPI. The project was built with Angular and ASP.NET Core from this phase on.
- The brief also asked for a private repository. It is public.

## Related

[Phase summary](phase-summary.md) · [Developer guide](../development.md) · [Architecture](technical/architecture.md) · Next: [Phase 1](phase-1.md)
