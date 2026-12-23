# System architecture

Which parts Verity is made of, what each one is responsible for, and how they talk to each other. For the steps a batch or a question goes through, see [Workflows](workflows.md) and [How Ask works](ask.md).

## The whole system

```mermaid
flowchart TB
    U(["Person with a browser"]) --> W["Website<br/>Angular, on Vercel"]
    W -->|"requests with a token"| A["API<br/>ASP.NET Core, on Render"]
    W -->|"email and password"| I
    W -->|"file, with a 10-minute link"| S
    A -->|"question for Ask"| G["Gemini"]
    A --> D
    A --> S

    subgraph supa["Supabase"]
        I["Auth<br/>sign-in"]
        S[("Private file storage")]
        D[("PostgreSQL 17")]
    end

    K["Python workers<br/>on the owner's computer"]
    T[("Test database,<br/>storage and mailbox")]
    K <--> T
    D <-.->|"only one approved command at a time"| K
```

*Every part of Verity and what it connects to. The website never talks to the database. The workers normally use test data, and reach Supabase only when the owner allows it for one command.*

### The workers

```mermaid
flowchart TB
    Q[("PostgreSQL")] -->|"finished batch"| P["Prepare worker"]
    Q -->|"approved result"| L["Load worker"]
    Q -->|"waiting email"| N["Email worker"]
    P --> X["Docker sandbox<br/>no network"]
    P -->|"unknown spellings"| G["Gemini"]
    G -.->|"if it fails"| O["Ollama<br/>local model"]
    L --> Z[("Approved data")]
    N --> M["Gmail"]
```

*What each worker waits for and what it uses. On your computer, test storage and a test mailbox take the place of Supabase and Gmail, and prepare can't ask a model.*

Each worker is a container of its own from one shared image, on the owner's computer. Only the prepare worker may start sandbox containers. The [developer guide](../../development.md#5-run-the-workers-on-your-computer) has the commands and a diagram of this setup. Hosting them on a server is [on hold](../../deployment.md#workers).

## Parts and responsibilities

| Part | Built with | Responsible for | Code |
|---|---|---|---|
| Website | Angular 22, TypeScript, Tailwind CSS 4, ECharts 6 | Every screen, uploading files, showing progress | `frontend/src/app/` |
| API | ASP.NET Core on .NET 10, Npgsql | Who may do what, batches, file checks, reviews, Ask | `backend/Verity.Api/` |
| Database | PostgreSQL 17 on Supabase | All records, and the last word on every rule | `supabase/migrations/` |
| File storage | Supabase Storage, S3-compatible | Uploaded files and prepared results, in one private bucket | `verity-data` bucket |
| Prepare worker | Python 3.12, LangGraph, Pydantic | Measuring, planning, cleaning and checking a finished batch | `worker/verity_worker/prepare/` |
| Sandbox | Docker, PySpark 4.1, Great Expectations 1.25 | Running cleaning and checks without network or passwords | `worker/sandbox/` |
| Load worker | Python, psycopg | Loading one approved result, all or nothing | `worker/verity_worker/load.py` |
| Email worker | Python, SMTP | Sending the notices waiting in the outbox | `worker/verity_worker/notify.py` |
| What all three share | Python, psycopg | Waking up, showing a sign of life, stopping cleanly | `worker/verity_worker/service.py` |
| Running the workers | Docker Compose | Starting, stopping and checking them on a computer, with test data | `scripts/workers.sh`, `worker/compose.yaml`, `worker/compose.local.yaml` |

### Inside the API

```mermaid
flowchart LR
    E["Endpoints<br/>routes and sign-in check"] --> P["Application<br/>BatchService, ReviewService,<br/>AskService, SqlCheck, CsvCheck"]
    P --> T["Infrastructure<br/>TenantDb, AskDb,<br/>ModelService, object store"]
    P --> O["Domain<br/>datasets, errors"]
    T --> DB[("PostgreSQL")]
    T --> ST[("Storage")]
    T --> AI["Gemini"]
```

*The API's layers. A request enters on the left, and only the infrastructure layer talks to other systems.*

## Sign-in and access

1. The website asks the API's `GET /api/config` for Supabase's address and public key.
2. The person signs in with Supabase Auth, which returns a signed token.
3. The website sends that token with its `/api/` requests. `/api/config` is public and gets none.
4. The API checks the signature (ES256), the audience, the role and the expiry. The user's id comes only from the token, never from the address or the body.
5. Each database transaction is told which user it is for, and row-level security hides everyone else's rows.

There is no sign-up page: the administrator creates accounts. Approving results needs a second permission, a place in `app.approvers`, which the app itself can't change.

## Database logins

| Login | Used by | Can do | Connections allowed |
|---|---|---|---|
| `verity_api` | API | Read and write one user's `app` rows. No deletes, no access to loaded data | 15 |
| `verity_reader` | Ask, inside the API | Read three views of one user's approved data | 5 |
| `verity_worker` | All three workers | Call the functions in `worker_api`. It can't read any table | 5 |

The API opens at most 5 and 2 of these for each running copy, because a deployment runs two copies for a short time. Each running worker holds one.

## Where AI is used

| | Preparing a batch | Ask |
|---|---|---|
| Runs in | Prepare worker | API |
| The model's job | Suggest what unknown spellings and date formats mean | Write one SQL query |
| It receives | Column names, allowed values, spellings that occur at least twice, date shapes, counts | The question, the names of the columns it may use, and any refused query with the reason |
| It never receives | Rows, ids, real dates or amounts | Rows or results |
| What checks its reply | Pydantic, then `review()` in `plan.py` | A JSON schema, then the checks in [How Ask works](ask.md) |
| If no model answers | The run stops as `blocked` | The person is told that no model is available |

`MODEL_CHAIN` lists the models in order, separately for the worker and the live API. Each model gets one call, plus one correction if its reply had the wrong shape. An overloaded model isn't called again; the next one is asked.

## How the parts communicate

| From | To | How |
|---|---|---|
| Website | API | HTTPS and JSON. Ask's progress arrives as server-sent events |
| Website | Storage | `PUT` with a signed link that is valid for 10 minutes and one file |
| Database | Workers | `NOTIFY` as a wake-up call. The saved row is the truth, and each worker also looks once a minute, so a missed call loses nothing |
| Workers | Database | Functions that hand out a claim with a secret token and a time limit |
| Batch page | API | Asks again every 4 seconds, only while work is running and the page is visible |

## Security boundaries

- Only the website's exact address may call the API from another site.
- Uploaded text is data. It is never run or followed as an instruction.
- A worker refuses a database, storage or mail server that isn't on the same computer, unless `WORKER_ALLOW_HOSTED=yes` is set for that command.
- Each worker gets only its own settings, and runs without special rights on a read-only file system. The prepare worker can control Docker, so a server for it must do nothing else.
- Cleaning runs in a container without network, passwords or a writable system. The checks run in a second container that the cleaning code can't reach.
- AI-written SQL passes several independent layers, described in [How Ask works](ask.md#what-keeps-it-safe).
- Connections to the database check the server's certificate (`verify-full`).

## Related

[Workflows](workflows.md) · [Database](database.md) · [API](api.md) · [Deployment](../../deployment.md) · [Design notes](../../design.md)
