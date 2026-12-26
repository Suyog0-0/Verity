# Database

What Verity stores, how the tables relate, and which part of the app uses them. The exact definitions are in [`supabase/migrations/`](../../../supabase/migrations), which is the source of truth.

## Schemas

| Schema | Holds | Used by |
|---|---|---|
| `app` | Batches, files, runs, decisions, loads and emails | API, and the workers through functions |
| `analytics` | The approved customers, policies and claims | Written by a load, read by Ask |
| `ask` | Three views of `analytics` and one function | Ask only |
| `worker_api` | Functions that claim work and save its progress | Workers only |

Supabase's own `auth` and `storage` schemas hold the accounts and the file bucket.

## Batches and files

```mermaid
erDiagram
    batches ||--o{ uploads : contains
    batches ||--o{ events : records
    batches ||--o{ email_outbox : announces

    batches {
        uuid id PK
        uuid owner_id
        text status
        int revision
        text_array expected_datasets
        timestamptz sealed_at
    }
    uploads {
        uuid id PK
        uuid batch_id FK
        text dataset
        text status
        text sha256
        text object_path UK
        text reject_reason
    }
    events {
        bigint id PK
        uuid batch_id FK
        text type
        text dedupe_key UK
        jsonb payload
    }
    email_outbox {
        uuid id PK
        uuid batch_id FK
        text status
        int attempts
        timestamptz next_attempt_at
        text dedupe_key UK
    }
```

*What is saved while files are collected, with the main columns.*

## From preparation to loading

```mermaid
erDiagram
    batches ||--o{ runs : "one per revision"
    runs ||--o{ run_steps : logs
    runs ||--o{ questions : asks
    questions ||--o{ answers : "every version kept"
    runs ||--o{ plans : "every version kept"
    plans ||--o| approvals : "decided once"
    runs ||--o| reviews : "decided once"
    reviews ||--o{ loads : allows
    loads ||--o{ staging : fills
    loads ||--o| load_log : writes

    runs {
        uuid id PK
        uuid batch_id FK
        int revision
        text status
        int attempt
        jsonb plan
        text plan_hash
        jsonb report
    }
    run_steps {
        bigint id PK
        uuid run_id FK
        int attempt
        text status
        jsonb detail
    }
    reviews {
        uuid id PK
        uuid run_id FK
        uuid reviewer_id
        text decision
        text comment
        jsonb snapshot
    }
    loads {
        uuid id PK
        uuid review_id FK
        text status
        int attempt
        jsonb counts
    }
    staging {
        uuid load_id PK
        text dataset PK
        int source_row PK
        jsonb data
    }
    load_log {
        uuid batch_id PK
        uuid load_id FK
        jsonb snapshot
        jsonb counts
    }
```

*What is saved after a batch is finished. Reviews, loads and the load log also point to their batch, left out here.*

All these tables are in `app`, except `load_log`, which is in `analytics`. Every one of them except `staging` has an `owner_id`.

Three tables stand alone. `app.approvers` lists who may decide. `app.workers` holds one line for each worker with the time it was last seen. `app.ask_context` holds one user id during a question and never keeps it, because that transaction is rolled back.

## Approved data

```mermaid
erDiagram
    customers ||--o{ policies : holds
    policies ||--o{ claims : "is claimed on"

    customers {
        uuid owner_id PK
        text customer_id PK
        int age
        text gender
        text region
        date join_date
        uuid load_id FK
        int source_row
    }
    policies {
        uuid owner_id PK
        text policy_id PK
        text customer_id FK
        text type
        numeric premium
        date start_date
        date end_date
        uuid load_id FK
        int source_row
    }
    claims {
        uuid owner_id PK
        text claim_id PK
        text policy_id FK
        date claim_date
        numeric amount
        text status
        uuid load_id FK
        int source_row
    }
```

*The three tables that answers come from. `load_id` and `source_row` say which file row each record came from.*

The owner is part of every key and every link here. Two people can both have a customer `C00001`, and a policy can't point at somebody else's customer.

## What each table is for

| Table | Purpose | Feature |
|---|---|---|
| `app.batches` | One set of files. Status is `collecting`, `ready_for_processing` or `loaded` | Batches |
| `app.uploads` | Every file sent, with its fingerprint and result | Uploading |
| `app.events` | What happened, only ever added to | History, starting the prepare worker |
| `app.email_outbox` | Emails to send, with retries | Notices |
| `app.email_attempts` | One line for each attempt to send an email, written by a trigger on `app.email_outbox` | Activity |
| `app.runs`, `app.run_steps` | One preparation for each revision, and its steps | Preparation |
| `app.questions`, `app.answers` | What only a person can know about a file, and each answer they gave. Never overwritten | Preparation |
| `app.plans`, `app.approvals` | Each version of a cleaning plan with its fingerprint, and what was decided about it and its result | Preparation |
| `app.outputs` | Each cleaned result a person was asked about: its counts and fingerprints. Never changed | Preparation |
| `app.approvers` | Who may approve | Both approvals, review |
| `app.reviews` | The decision and what it was made on | Review |
| `app.loads`, `app.staging` | Each load, and rows waiting to be loaded | Loading |
| `app.workers` | When each worker started and was last seen | Worker monitoring |
| `analytics.customers`, `policies`, `claims` | Approved rows | Ask |
| `analytics.load_log` | One line for each loaded batch | Loading |

## Rules the database enforces

| Rule | How |
|---|---|
| People see only their own rows | Row-level security, forced on every table |
| A file belongs to a batch of the same owner | Links on `(owner_id, batch_id)` |
| One valid file, and one upload in progress, for each dataset in a batch | Two partial unique indexes on `uploads` |
| One run for each revision, one decision for each run | `unique (batch_id, revision)` and `unique (run_id)` |
| One active or finished load for each batch | Partial unique index on `loads` |
| A rejection has a comment | `check` on `reviews` and `approvals` |
| No cleaning without an approval of exactly that plan and those files | `worker_api.advance_run`, in the transaction that starts it |
| Questions, answers and plans never change | No role the app uses may update them |
| No event or email is saved twice | Unique `dedupe_key` |
| A revision number never goes down, and a loaded batch never changes | Triggers on `batches` |
| Only valid values are loaded | `check` rules on age, gender, region, type, amounts, status and dates |
| Nothing the app does can change or delete loaded rows | No role it uses has that permission |

## Indexes

| Index on | Makes this quick |
|---|---|
| `batches (owner_id, created_at desc)` | The list of batches |
| `uploads (owner_id, batch_id, created_at desc)` | A batch's files and history |
| `events (owner_id, batch_id, id)` | A batch's events |
| `email_outbox (next_attempt_at)`, open emails only | Finding the next email |
| `email_outbox (owner_id, batch_id)` | A batch's emails |
| `email_attempts (email_id, id)` | The attempts of an email |
| `runs (created_at)`, unfinished only | Finding the next run |
| `run_steps (run_id, id)` | The steps of a run |
| `reviews (owner_id, batch_id)`, `loads (owner_id, batch_id, created_at)` | The review and its loads |
| `policies (owner_id, customer_id)`, `claims (owner_id, policy_id)` | Joining the three tables in Ask |

Primary keys and unique rules add their own indexes.

## Views and functions

`ask.customers`, `ask.policies` and `ask.claims` show the business columns without owner, load or row number. `ask.customers` adds `age_group`: 0-17, 18-29, 30-39, 40-49, 50-59, 60-69 and 70+.

| Functions | Called by | Do |
|---|---|---|
| `app.review_files`, `decide_review`, `retry_load` | API | Read what to review, decide, try a load again |
| `app.answer_question`, `submit_answers`, `decide_plan`, `decide_output` | API | Save an answer, hand the answers over, decide on one version of a plan or on its result |
| `app.worker_status`, `email_subject` | API | Read whether the workers are there, write an email's subject for a list |
| `worker_api.claim_…`, `finish_…`, `next_…_at` | Workers | Take a piece of work, end it, say when the next is due |
| `worker_api.heartbeat_run`, `advance_run` | Prepare worker | Keep the claim, save a step. Cleaning, and the checks after it, are refused without an approval that counts |
| `worker_api.ask_questions`, `propose_plan`, `submit_output` | Prepare worker | Hand a run to a person |
| `worker_api.stage_rows`, `load_batch` | Load worker | Send rows, then load them in one transaction |
| `worker_api.report_alive`, `overview` | Workers | Save a sign of life, count the jobs that wait, run, failed or are done |
| `ask.set_tenant`, `analytics.current_tenant` | Ask | Fix whose data one question may read |

Claims last 20 minutes for a run or a load and 10 minutes for an email. A run or load is tried three times at most, an email five times.

Three wake-up channels connect the tables to the workers: `verity_prepare`, `verity_load` and `verity_outbox`.

## Migrations

| File | Adds | Phase |
|---|---|---|
| `20261222090000_private_bucket.sql` | The private file bucket | [3](../phase-3.md) |
| `20261222090100_ingestion.sql` | Batches, uploads, events, outbox, the API and worker logins | [3](../phase-3.md) |
| `20261222180000_preparation.sql` | Runs and steps | [4](../phase-4.md) |
| `20261222190000_batch_scoped_claim.sql` | Preparing exactly one batch | [4](../phase-4.md) |
| `20261222210000_review_and_load.sql` | Approvers, reviews, loads, `analytics` | [5](../phase-5.md) |
| `20261222230000_ask.sql` | Views, the tenant function, the read-only login | [6](../phase-6.md) |
| `20261223200000_worker_status.sql` | `app.workers`, the workers' sign of life and the overview of their jobs | [7](../phase-7.md) |
| `20261225120000_activity.sql` | `app.email_attempts` with its trigger, and what the API may read about workers and emails. Needs the file above | [Activity](../../activity.md) |
| `20261225200000_questions_and_plan_approval.sql` | Questions, answers, plans and approvals, and the functions that enforce them. | [Next version, 3](../phase-3-approvals.md) |
| `20261226090000_output_approval.sql` | Cleaned results and their approval. Needs the file above. | [Next version, 4](../phase-4-output-approval.md) |
| `20261227090000_unfamiliar_files.sql` | How an upload was read, and questions about columns that later ones follow from. Needs the file above. | [Next version, 4](../phase-4-columns.md) |
| `20261228090000_batch_holds.sql` | Holds: an open batch that nobody can finish or change. Not applied to the live database yet. | [Batches on hold](../../batch-holds.md) |

The first eight are applied to the live database, the last two of them on 25 December 2026. A file that has been applied is never edited. A change gets a new file, and the [deployment guide](../../deployment.md#database-migrations) says how to apply it.

## Related

[Architecture](architecture.md) · [Workflows](workflows.md) · [API](api.md)
