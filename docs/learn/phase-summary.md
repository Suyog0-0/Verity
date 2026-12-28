# Phase summary

The whole project in one place: what each phase added, what works today, and what is still open.

[Overview](#overview) · [Timeline](#timeline) · [Phases](#phases) · [Final outcome](#final-outcome) · [Verification record](#verification-record)

## Overview

**What Verity is.** A web app for insurance files. It cleans a copy of customer, policy and claim files, shows a person what happened to every row, and answers questions about the rows that person approved.

**The problem.** Such files contain missing values, impossible numbers, mixed date formats and links that lead nowhere. Fixing them by hand is slow, and automatic fixes are hard to trust when nobody can see what changed.

**The objectives.** Account for every row. Let AI help without letting it decide. Let nothing through without a person's approval. Make the approved data easy to question.

**The journey.** The first phases built the tools, test data and the connection to AI models. The next three built the way of a batch: upload, preparation, review and loading. The last two added Ask, put Verity online and finished the design and the guides. Some plans changed on the way, and each phase says which and why. That was [V1](../versions.md#v1-ai-assisted-original). [V2](#version-2) then took the AI models out and added two more approvals.

Verity is a learning project, and all its data is invented.

## Timeline

```mermaid
timeline
    title Verity, December 2026
    21 December : Phase 0 Foundation
                : Phase 1 Invented data
                : Phase 2 AI model connection
    22 December : Phase 3 Uploads and batches
                : Phase 4 Data preparation
                : Phase 5 Human review and loading
                : Phase 7 Website and API go online
                : Phase 6 Ask in plain English
    23 December : Phase 6 Ask live on the website
                : Phase 7 New design, live progress, guides
```

*When each phase was committed. Phases 6 and 7 overlapped.*

| Phase | Name | Status |
|---|---|---|
| [0](phase-0.md) | Foundation | Completed |
| [1](phase-1.md) | Invented data | Completed |
| [2](phase-2.md) | AI model connection | Completed |
| [3](phase-3.md) | Uploads and batches | Completed |
| [4](phase-4.md) | Data preparation | Completed |
| [5](phase-5.md) | Human review and loading | Completed. The live activity feed came later, as the [Activity pages](../activity.md) |
| [6](phase-6.md) | Ask questions in plain English | Completed. Works without an AI model since 25 December 2026 |
| [7](phase-7.md) | Deployment and finishing touches | Completed. Hosting the workers is on hold by choice |

### Version 2

The phases above built [V1](../versions.md). V2 has a second list of phases, built from 24 December 2026 on. Its numbers have nothing to do with the ones above. The [developer guide](../development.md#the-phases-of-v2) says what each contains.

| Phase | What it brought | State |
|---|---|---|
| 0B and 0C | Ask without an AI model | Live |
| 1 | More kinds of questions, and answers that explain themselves | Live |
| 2 | [Activity and email pages](../activity.md) | Live |
| 3 | [Questions and the first approval](phase-3-approvals.md), before anything is cleaned | Live |
| 4 | [Unfamiliar columns](phase-4-columns.md) and the [second approval](phase-4-output-approval.md), before the final checks | Live |
| 5 | [Text files](phase-5-text-files.md): other separators, JSON, JSON Lines and `Label: value` | Live |
| 0D | Several AI providers | Not part of V2. Replaced by the [V3 plan](../v3/roadmap.md) |
| 6 | Small functions written by AI | [Deferred](../release-phases-3-5.md#proposal-phase-6): nothing has shown a need for it. Not planned for V3 either |

[Batches on hold](../batch-holds.md), automatic tests and the clearer pages of 26 December 2026 belong to Phase 7. "Live" means the database, API and website. The workers aren't hosted, so the owner starts one by hand for one batch at a time.

## Phases

### Phase 0 — Foundation

**In simple words:** We set up all the tools Verity needs and checked that they work together. This gave us a safe place to build everything else.

**Technical explanation**

- **Purpose:** make sure every tool works together before any feature is written.
- **Implementation:** three projects in one repository: Angular, ASP.NET Core and Python, each with pinned versions. A Docker sandbox without network or special rights.
- **Integrations:** read-only checks of Supabase, Gemini, Ollama and Gmail.
- **Database changes:** none.
- **Design decision:** untrusted code and trusted checks run in separate containers.
- **Validation:** a small test suite for each project, a sandbox self-test on two processor types, a setup check and a secret scan.
- **Outcome:** a tested base. Google's overload left one Gemini model unconfirmed.

**Key deliverables:** Project skeletons, `worker/sandbox/`, `scripts/check_setup.py`, `scripts/sandbox_selftest.sh`, `scripts/secret_scan.sh`

**Status:** Completed. Built 21 December 2026, commit `33a9694`.

**Read more:** [Phase 0](phase-0.md) · [Architecture](technical/architecture.md) · [Developer guide](../development.md)

### Phase 1 — Invented data

**In simple words:** We made pretend insurance files and hid known mistakes in them. That lets us measure how well Verity finds and fixes problems.

**Technical explanation**

- **Purpose:** have files whose every mistake is known, so results can be measured.
- **Implementation:** `data_gen/generate.py` builds correct data and then plants 745 mistakes, one for each row it touches.
- **Integrations and database changes:** none.
- **Design decision:** a private seed and a strong generator, so the public code can't reveal the answer key.
- **Validation:** the tests prove that every row outside the key is clean and that the same seed gives the same files.
- **Outcome:** about 17,600 rows in three files, with an answer key outside the repository.

**Key deliverables:** `data_gen/generate.py`, its tests, and the scorer `data_gen/score.py` added in Phase 4

**Status:** Completed. Built 21 December 2026, commit `7587177`.

**Read more:** [Phase 1](phase-1.md) · [Phase 4: keeping the answer key secret](phase-4.md#15-keeping-the-answer-key-secret)

### Phase 2 — AI model connection

**In simple words:** We connected Verity to AI models that can help it understand text. If one model is busy, Verity asks the next one.

**Technical explanation**

- **Purpose:** one dependable way to call AI models.
- **Implementation:** `worker/verity_worker/llm/` with one adapter for each provider. `MODEL_CHAIN` sets the order.
- **Integrations:** Gemini and Ollama.
- **Database changes:** none.
- **Design decisions:** one call for each model, one correction for a badly formed reply, then the next model. Replies must match a Pydantic schema.
- **Validation:** tests with faked providers, plus a few live calls.
- **Outcome:** a busy or broken model no longer stops the work while another one is left.

**Key deliverables:** `errors.py`, `providers.py`, `service.py` and their tests

**Status:** Completed. Built 21 December 2026, commit `5da1ff0`.

**Read more:** [Phase 2](phase-2.md) · [Where AI is used](technical/architecture.md#where-ai-is-used)

### Phase 3 — Uploads and batches

**In simple words:** People can sign in and upload their files as one set, called a batch. Verity checks each file when it arrives and says clearly if something is wrong.

**Technical explanation**

- **Purpose:** let people sign in and bring files in safely.
- **Implementation:** batches with revisions, direct uploads through signed links, file checks in the API, and an outbox for emails.
- **Components:** `BatchService`, `CsvCheck`, `notify.py` and the first screens.
- **Integrations:** Supabase Auth and Storage, Gmail.
- **Database changes:** the private bucket, four tables, two limited logins and row-level security.
- **Design decisions:** events instead of asking the storage every 30 seconds. Every action can be repeated without harm.
- **Validation:** API, database and screen tests, misuse of real upload links, and one approved live email.
- **Outcome:** a complete, checked set of files with a history.

**Key deliverables:** Batch and upload addresses, two migrations, the email worker, the sign-in and batch pages

**Status:** Completed. Built 22 December 2026, commit `1207d8b`, with security fixes in `0da4b03`.

**Read more:** [Phase 3](phase-3.md) · [Workflows](technical/workflows.md) · [Database](technical/database.md) · [API](technical/api.md#batches-and-files)

### Phase 4 — Data preparation

**In simple words:** Verity makes a cleaned copy of the files and checks every row of it. Rows it can't fix safely are put aside with a reason, never thrown away.

**Technical explanation**

- **Purpose:** clean a finished batch and prove that no row was lost.
- **Implementation:** a LangGraph workflow measures the data, freezes a plan, cleans a copy in the sandbox and checks it in a second container.
- **Components:** `engine.py`, `plan.py`, `sandbox.py`, the PySpark jobs and `checks.json`.
- **Integrations:** Gemini or Ollama, Docker, Great Expectations.
- **Database changes:** `runs`, `run_steps` and the functions to claim a run.
- **Design decisions:** the model only suggests meanings. Verity's own code can do seven known operations. Two repairs at most.
- **Validation:** engine, sandbox and database tests, then hosted runs with invented data.
- **Outcome:** of 17,631 rows, 17,089 clean, 472 set aside and 70 copies removed.

**Key deliverables:** The prepare worker, two migrations, approved lists for the invented files, the preparation panel

**Status:** Completed. Built 22 December 2026, commit `a4af53b`, with one-batch runs in `733233d` and approved lists up to `f1d4af8`.

**Read more:** [Phase 4](phase-4.md) · [The life of a batch](technical/workflows.md#the-life-of-a-batch)

### Phase 5 — Human review and loading

**In simple words:** A person looks at the cleaned rows and says yes or no. Only approved rows are saved for use, either all of them or none.

**Technical explanation**

- **Purpose:** make a person's approval the only way for data to be used.
- **Implementation:** a review screen for every row, a decision with fingerprints, and a load in one transaction.
- **Components:** `ReviewService`, `load.py`, `review-panel.ts` and `scripts/approvers.py`.
- **Integrations:** Supabase Storage.
- **Database changes:** `approvers`, `reviews`, `loads`, `staging` and the `analytics` tables.
- **Design decisions:** only listed people decide. Loaded rows are never overwritten. A rejection is final for that result.
- **Validation:** tests for permissions, two decisions at once, changed files and conflicts, then one hosted load checked row by row.
- **Outcome:** 17,089 approved rows loaded. The brief's live activity feed was postponed.

**Key deliverables:** The review screen, the load worker, one migration, the approver list

**Status:** Completed. The live activity feed from the original brief was postponed. Built 22 December 2026, commit `97f0cb6`, with review fixes in `d51ef87`.

**Read more:** [Phase 5](phase-5.md) · [Database](technical/database.md) · [Reviewing a batch](user-manual/reviewing-a-batch.md)

### Phase 6 — Ask questions in plain English

**In simple words:** People can type a question about their approved data and get an answer with a table and often a chart. The AI writes the search, but the numbers always come from the data itself.

**Technical explanation**

- **Purpose:** let people question their approved data in plain English.
- **Implementation:** a model writes one SQL query. Verity checks it, runs it read-only, and works out the sentence, chart and table itself.
- **Components:** `AskService`, `SqlCheck`, `AskDb`, `ModelService` and the Ask page.
- **Integrations:** Gemini.
- **Database changes:** the `ask` views, a tenant function and a read-only login.
- **Design decisions:** the model never sees rows. Several layers must all agree before a query runs.
- **Validation:** hostile SQL in the tests, and ten questions compared with separate calculations on two days, all correct.
- **Outcome:** live since 23 December 2026.
- **Changed since:** no model takes part any more. Fixed rules read the question and trusted code writes the SQL. `ModelService` is gone.

**Key deliverables:** The Ask page, `/api/ask` and `/api/ask/stream`, the SQL checker, one migration

**Status:** Completed. Built 22 December 2026, commits `955a4b1` to `63704f8`. Fully live since 23 December 2026.

**Read more:** [Phase 6](phase-6.md) · [How Ask works](technical/ask.md) · [Asking questions](user-manual/asking-questions.md)

### Phase 7 — Deployment and finishing touches

**In simple words:** We put Verity on the internet, made it easier to use, faster and safer, and wrote its guides. The workers that clean, load and send emails run on our own computer with test data, because we chose not to pay for hosting.

**Technical explanation**

- **Purpose:** put Verity online and finish it.
- **Implementation:** website on Vercel, API on Render, a new design, live progress for Ask, a security review, speed work and [clear waiting states](../loading.md).
- **Workers:** one script runs prepare, load and email in Docker on the owner's computer, with test data and no way to reach the live project. Hosting them is on hold, to spend nothing.
- **Integrations:** Vercel and Render.
- **Database changes:** one table and two functions for the workers' sign of life, in the live database since 25 December 2026 and shown on the [Activity page](../activity.md#workers).
- **Design decisions:** progress is only shown when it really happens. The API is released before the website.
- **Validation:** all automated tests, checks on the live site after the release, and the worker containers on a MacBook with crashes, stops and lost connections.
- **Outcome:** website and API are live. The workers run on a computer. The [demo script](../demo.md) followed on 24 December 2026.

**Key deliverables:** Hosting setup, `scripts/workers.sh`, the current design, README, developer guide, user manual and this documentation

**Status:** Completed on 26 December 2026, when the [automatic tests](../development.md#testing) were added. The website and API are live. The workers are finished and run on a computer with test data. Hosting them is on hold by choice. Built 22 and 23 December 2026, from commit `280fd03` on, side by side with [Phase 6](phase-6.md).

**Read more:** [Phase 7](phase-7.md) · [Deployment](../deployment.md) · [Design notes](../design.md)

## Final outcome

**What Verity can do today**

- Take in a set of up to three linked files and refuse a bad one with a clear reason.
- Clean a copy, account for every row, and set aside what it can't fix safely.
- Ask about what only a person can know, and wait for an approval of the plan, of the cleaned files and of the final result.
- Show every row before and after.
- Load approved rows completely or not at all.
- Answer questions in plain English with a sentence, a table and often a chart.

**Main objectives**

| Objective | Achieved? |
|---|---|
| Every row is accounted for | Yes. The counts must add up, or the run fails |
| AI helps but doesn't decide | It never decided. Since 25 December 2026 it isn't used at all: fixed rules do its work |
| Human approval | Yes, three times: the plan, the cleaned files and the final result. The database refuses to go on without each |
| Approved data is easy to question | Yes |
| Runs online at no cost | Yes for the website and the API. The workers run at no cost on a computer instead, with test data |

**What is still open**

- [V3](../v3/roadmap.md), which would bring AI back under strict rules. It is in development, without an AI provider, and isn't released.
- Workers for the live data. Hosting them is [on hold by choice](../deployment.md#workers), and comes back only if the owner asks for it.
- The items in the list of [technical debt](../technical-debt.md). None of them blocks closing the project.

**Decisions the owner still has to make**

- What happens to the 19 emails that wait in the live queue. None is sent until then.
- How long to [keep files](../release-phases-3-5.md#proposal-how-long-to-keep-files). Nothing deletes one today.
- The final review of the invented batch `e6c7de9a`, which waits on the live site.
- When the Email worker may run. The new [emails](../activity.md#what-an-email-says) are finished, but nobody receives one until then, and the worker would send all 19 waiting emails.

**A small mismatch in the code.** It doesn't change what Verity does.

| Where | It says | What happens |
|---|---|---|
| `supabase/migrations/20261222230000_ask.sql` | The API uses 3 reader connections | It uses 2. An applied migration is never edited |

## Verification record

**Automatic tests, 26 December 2026.** GitHub ran them for commit `8d4086d`, then the live API, on its own computers and with invented data ([run](https://github.com/Suyog0-0/Verity/actions/runs/51973378859)). Nothing failed or was skipped. The run deploys nothing. The live website, `d5864fb`, has two more tests, so 156. GitHub tests every later commit too: see [its list of runs](https://github.com/Suyog0-0/Verity/actions).

| Check | Result |
|---|---|
| API and database tests | 852 passed |
| Worker tests, with Spark and the real sandbox | 466 passed |
| Website tests, then a production build | 154 passed, build succeeded |
| Invented data tests | 10 passed |
| Search for passwords and keys | Nothing found |

**Security review, 26 December 2026.** Read-only on the live database and settings, everything else on a computer. It found nothing critical, high or medium in the code. That is no promise that Verity has no weakness.

| Looked at | Result |
|---|---|
| Known weaknesses in the packages of the website, API, tests, workers and sandbox | None reported |
| Live database: row-level security, functions, logins, storage rules | Forced on every table. The browser's logins can read no table. Storage is private |
| One person reaching another's data, old or changed approvals, held batches, two decisions at once | Refused in the automatic tests. The live site has one account, so this can't be tried there |
| Uploaded files, website, emails | Files are data and are never run. No raw HTML, and a strict content security policy. Text in emails is escaped |
| GitHub | The tests can only read the code, and no password or key is stored there |
| Known and accepted | The medium and low items in [technical debt](../technical-debt.md) |

**Results of 23 December 2026, from the final audit, the clean-up after it and the work on waiting**

| Check | Result |
|---|---|
| API and database tests, on a temporary database | 210 of 210 passed |
| Worker tests | 256 of 256 passed |
| Tests with the real sandbox and Spark | 16 of 16 passed |
| The three workers in Docker Desktop on a MacBook Air M2, with test data | Passed, including a killed worker, a stop in the middle of a job, lost connections and cleaning up |
| Reaching the live database's host, Gmail or the internet from a worker | Not possible, as intended |
| Website tests | 86 of 86 passed |
| 24 pages and states of the website, each at 320, 375, 390, 768, 1024, 1280, 1440 and 1920 pixels, with invented data | Nothing cut off or wider than the screen, and no unexpected browser errors |
| 24 waiting and failing states of the website, 12 of them at all eight widths | Nothing covered, cut off or wider than the screen after two fixes |
| Opening the Ask page on a slow phone connection, simulated | Ready in 1.5 seconds, before the clean-up 3.0. [More measurements](../loading.md#measured) |
| The main database queries with 10,000 invented batches | Each under 4 milliseconds |
| Invented data tests | 10 of 10 passed |
| Production builds of the website and the API | Both succeeded |
| Search for passwords and keys in the repository | Nothing found |
| Known weaknesses in the packages of the website, the API and the workers | None reported |
| Live website and API | Both answered. The API refused requests without a token |
| API page against the source code | Every address is listed, and every error code exists |

**Done earlier and not repeated**

| Check | Result then |
|---|---|
| Sandbox self-test on ARM64 and AMD64, 21 December | All limits held |
| Setup check against the real services, 21 December | Passed, except one overloaded Gemini model |
| Misusing real upload links, 22 December | Every attempt refused |
| Preparing and loading the full invented dataset, 22 December | 17,089 of 17,631 rows clean and loaded, compared row by row |
| Ten questions against separate calculations, 22 and 23 December | 10 of 10 on both days |
| Production builds and checks on the live site after the release, 23 December | Passed |

**Not performed by 23 December 2026**

- Running the workers on a server. The owner hasn't approved it. On the live database, single batches were prepared and one was loaded, each by hand and with the owner's approval.
- Restarting Docker Desktop or the MacBook while the workers run. Docker's documentation says that their setting, `on-failure`, doesn't start them again.
- Uploading, preparing, approving or loading on the live site during this closeout, because that would change real records.
- An upload on the live site under the current content security policy. Done since, with [one invented batch](../release-phases-3-5.md#the-live-test) on 25 December.
- A practice run of going back to an earlier release.
- A test with many people at once.

**Known limitations**

- No worker watches the live site. A batch finished there waits until the owner starts a worker for it by hand.
- The API sleeps when idle, and the next request waits about a minute.
- Ask understands only the kinds of questions its rules know. It says so when it doesn't understand one.
- A loaded batch can't be undone in the app.
- Development and the live site share one database.

## Related

[Documentation index](README.md) · [User manual](user-manual/README.md) · [Architecture](technical/architecture.md) · [Deployment](../deployment.md)
