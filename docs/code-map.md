# Code map

A graph of the whole codebase, made with [Graphify](https://github.com/safishamsi/graphify), so that people and coding assistants can look up one thing instead of reading everything. It finds the lines to read. The source is still what counts: open the line it names before you rely on it, and for the database, the newest migration that defines the function.

[Use it](#use-it) · [Refresh it](#refresh-it) · [Where things are](#where-things-are) · [Preparation and approval](#preparation-and-approval) · [Limits](#limits)

## Use it

The graph is in `graphify-out/` (`graph.json` for queries, `graph.html` to look at, `GRAPH_REPORT.md` for an overview). It is made on your own computer. Git ignores it, because it is large, changes completely each time and takes seconds to rebuild. After a fresh clone, [refresh](#refresh-it) once. Ask it from the repository folder:

| Question | Command |
|---|---|
| Where is it? | `python3 scripts/graph.py def app.plan_approval` |
| Who uses it, and what does it use? | `python3 scripts/graph.py callers app.plan_approval`, or `callees` |
| How does one thing reach another? | `python3 scripts/graph.py chain PlanApi.decide app.decide_plan` |
| What touches a table, route or file? | `python3 scripts/graph.py explain app.approvals` |
| What could break? | `python3 scripts/graph.py affected app.runs --depth 2` |
| What is in a file? | `python3 scripts/graph.py outline worker/verity_worker/prepare/engine.py` |
| One section of a guide | `python3 scripts/graph.py section "The second approval"` |

Names look like `BatchService.SealAsync`, `app.runs`, `worker_api.advance_run`, `"POST /api/batches/{}/plan"`, `"channel verity_prepare"`. Prefer these commands to `query "<question>"`, which matches words and returns much more.

## Refresh it

```bash
python3 scripts/graph.py refresh
```

It takes seconds, always starts from nothing, and uses no AI, network or paid service. Refresh after a change to the structure: new files, routes, tables, functions or links between parts. Small edits and text changes don't need it. `built_at_commit` in `graph.json` says which commit it was made from.

[`scripts/graph.py`](../scripts/graph.py) runs Graphify, then adds what joins the parts, read from the source text: tables and functions, API routes, wake-up channels and sandbox jobs. It lists any name it can't match and never guesses. [`.graphifyignore`](../.graphifyignore) keeps out secrets, data, test files with rows, and generated files.

**What it needs:** any Python from 3.9, such as the one that comes with macOS, and Graphify already installed (made with 0.9.131). If the `graphify` command doesn't start, the script runs the copy that `uv` installed, with a Python of the same version from `uv` (3.12 here). It installs nothing, and says what it looked for if it finds neither.

## Where things are

| Part | Start here |
|---|---|
| Website | `frontend/src/app/app.routes.ts`. Pages in `ingest/` (batches), `activity/` (activity and emails) and `ask/`. Only the `*-api.ts` files call the API |
| Sign-in | `frontend/src/app/core/auth.ts`, then `Program.cs` |
| API | `backend/Verity.Api/Program.cs`, routes in `Endpoints/`, one service for each area in `Application/` |
| Ask | `ask-api.ts` → `AskEndpoints` → `AskService` → `AskReader`, `AskSql`, `SqlCheck` → the `ask.*` views. No AI |
| Prepare worker | `worker/verity_worker/prepare/__main__.py`, `engine.py`. Woken by `verity_prepare` |
| Load worker | `worker/verity_worker/load.py`. Woken by `verity_load` |
| Email worker | `worker/verity_worker/notify.py`. Woken by `verity_outbox` |
| Database | `supabase/migrations/`, explained in the [database guide](learn/technical/database.md) |

The API and the workers never call each other. They meet only in the database: the API uses `app.*`, the workers use `worker_api.*` functions. The workers aren't hosted. Local ones use a separate test database, so they never appear on the live Activity page.

## Preparation and approval

| Step | Code | Database |
|---|---|---|
| 1. Finish the batch | `BatchService.SealAsync` | `app.events` → `verity_prepare` |
| 2. Claim, check and measure the files | `drain`, then `verify` and `profile` in `engine.py` | `claim_run`, `advance_run` |
| 2b. Only for a file with other columns: or another format: make a table, ask how it is laid out and which column is which | `profile` → `jobs/read_job.py`, `columns.py` `ask_formats()`, `ask()` | `ask_questions`, `app.question_round`, `profile_of` |
| 3. Ask what only a person knows | `questions.py` `ask()` | `ask_questions` → `app.questions` |
| 4. Read and check the answers | `PlanService`, `AnswerReader` | `answer_question`, `valid_answer`, `submit_answers` |
| 5. Write the plan, with version and fingerprint | `propose` in `engine.py`, `build()` in `plan.py` | `propose_plan` → `app.plans` |
| 6. **First approval: enforced** | `PlanService.DecideAsync` | `decide_plan` → `app.approvals` |
| 7. Check it twice | `write_code` in `engine.py` | `advance_run` calls `plan_approval` before `executing` |
| 8. Clean with PySpark | `execute` → `clean.py`, which uses `jobs/cleaning.py` | `advance_run` |
| 9. Count, check and store the cleaned files | `review` in `engine.py` → `jobs/audit_job.py` | `submit_output` → `app.outputs`, `awaiting_output_review` |
| 10. **Second approval: enforced** | `output-panel.ts` → `PlanService.DecideOutputAsync` | `decide_output` → `app.approvals` |
| 11. Compare the stored files with the approval | `reopen` in `engine.py`. Never cleans | `claim_run` starts at `checking_output`, `advance_run` calls `output_approval` |
| 12. Great Expectations | `validate` → `jobs/validate_job.py` | `advance_run`. A repair goes back to step 5 |
| 13. Keep the result, then the final review | `store`, `ReviewService.DecideAsync` | `finish_run` accepts only the approved files, `decide_review` |
| 14. Load | `load.py` | `claim_load`, `review_snapshot`, `load_batch` |

More about steps 9 to 13: [The second approval](learn/phase-4-output-approval.md). About step 2b: [Files with other columns](learn/phase-4-columns.md) and [text files in other formats](learn/phase-5-text-files.md). `FileCheck.cs` decides at upload how a file is read, and `app.uploads.layout` holds it.

**A new state** must be added everywhere the states are listed: the check on `app.runs`, `claim_run`, `ActivityService`, and `gate.ts`, `status-chip.ts`, `preparation-panel.ts`, `batch-api.ts`, `batches-page.ts`, `batch-page.ts`, `activity-api.ts` and `batch-activity-page.ts`.

**A new cleaning operation** starts in `worker/rules/operations.json`, and [these steps](v3/transformations.md#a-new-step) follow. It touches `Rule`, `build()`, `render()` and `inspect()` in `plan.py`, `Job` in `cleaning.py`, the matching check in `audit_job.py`, and the wording in `rules.ts`.

**A new file format** touches `FileCheck.cs`, `READERS` in `read_job.py`, `AS_WRITTEN` in `audit_job.py`, `described()` in `columns.py`, `readAs` in `rules.ts` and the shared examples in `worker/tests/formats.json`.

**Limits that must hold:** the database decides, not the worker. The cleaning job never sees the checks. Only `render()` writes cleaning code, and `inspect()` refuses anything else. An approval fits one exact plan or output. The final review before loading stays.

## Limits

- Calls made only at run time are missing: the upload address the API hands out, `format()` in SQL (such as the access policies made in a loop) and Angular templates.
- A test that calls the API over HTTP isn't linked to the service behind it. Search `backend/Verity.Api.Tests` for the route.
- `callers` says it skipped a check when `ripgrep` isn't installed. "No callers" isn't proof, so search for the name as well.
- Community names in the report are made from file and function names.
