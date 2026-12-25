# API

Every address the API offers. When you run it on your own computer, Swagger at `http://localhost:5080/swagger` shows the exact fields and lets you try them. The live API has no Swagger page.

## Rules for every request

| Topic | Rule |
|---|---|
| Address | Live: `https://verity-api-suyog.onrender.com`. Local: `http://localhost:5080` |
| Sign-in | `Authorization: Bearer <token>` with a Supabase Auth token, on everything except `/health` and `/api/config` |
| Whose data | Always the token's user. Another user's batch answers 404, as if it didn't exist |
| Format | JSON, at most 64 KB a request. Files go to storage, not through the API |
| Time limit | 30 seconds, 2 minutes for checking a file, 3 minutes for Ask |
| Other sites | Only the website's own address may call it, with `GET`, `POST` or `PUT` |
| Errors | `application/problem+json` with `status`, `code` and a `detail` sentence that is safe to show |

```json
{ "status": 409, "code": "stale_revision", "detail": "A sentence for the person." }
```

## Public

| Method and path | Purpose | Answer |
|---|---|---|
| `GET /health` | Is the API running? It doesn't check the database | 200 `{ status, service, checkedAt }` |
| `GET /api/config` | What the browser needs to sign in | 200 `{ supabaseUrl, supabasePublishableKey }` |

## Batches and files

| Method and path | Purpose | Request | Answer |
|---|---|---|---|
| `GET /api/batches` | The 50 newest batches | | 200, list with files, status and stage |
| `GET /api/batches/{id}` | One batch with all its uploads | | 200 batch, with its status and stage |
| `PUT /api/batches/{id}` | Create a batch under an id the browser chose, or change its files while it's open | `{ expectedDatasets }` | 200 batch |
| `POST /api/batches/{id}/uploads` | Start an upload | `{ dataset, fileName, sizeBytes, sha256 }` | 200 `{ uploadId, uploadUrl, contentType, expiresAt }`. `uploadUrl` is null if that exact file was already accepted |
| `POST /api/batches/{id}/uploads/{uploadId}/complete` | Check the file that was sent | | 200 batch. A bad file is a normal answer with status `invalid` and a reason |
| `POST /api/batches/{id}/seal` | Finish the batch and lock its files | `{ revision }` | 200 batch |
| `POST /api/batches/{id}/revise` | Open it again as the next revision | `{ revision }` | 200 batch |

## Preparation, review and loading

| Method and path | Purpose | Request | Answer |
|---|---|---|---|
| `GET /api/batches/{id}/preparation` | Status, steps, rules and report | | 200, or 409 `not_sealed` |
| `GET /api/batches/{id}/plan` | Questions, answers, the newest plan and all its versions | | 200 `{ runId, status, canDecide, canAnswer, questions, plan, versions, outputs }` |
| `POST /api/batches/{id}/questions/{questionId}/read` | How would Verity read this typed answer? Saves nothing | `{ text }` | 200 `{ decision, says }`. `decision` is null if it isn't certain |
| `POST /api/batches/{id}/questions/{questionId}/answer` | Save an answer, or a new version of it | `{ decision, typed }` | 200 plan state |
| `POST /api/batches/{id}/questions/submit` | Hand the answers over, so the plan is written | `{ runId }` | 200 plan state, or 409 `unanswered` |
| `POST /api/batches/{id}/plan` | Decide on one version: `approved`, `rejected` or `revision_requested` | `{ runId, version, hash, decision, comment }` | 200 plan state, or 403 `not_approver` |
| `POST /api/batches/{id}/output` | Decide on one cleaned result: `approved`, `rejected` or `revision_requested` | `{ runId, hash, decision, comment }` | 200 plan state, or 403 `not_approver` |
| `GET /api/batches/{id}/review` | All results, decisions and loads | | 200 `{ canDecide, runs }` |
| `GET /api/batches/{id}/review/{runId}/{dataset}` | Rows before and after, 50 a page | `?show=unchanged\|changed\|set_aside\|duplicate&page=1` | 200 `{ columns, page, pageSize, total, counts, rows }` |
| `POST /api/batches/{id}/review` | Approve or reject | `{ revision, runId, decision, comment }` | 200 review, or 403 `not_approver` |
| `POST /api/batches/{id}/load/retry` | Try a failed load again | `{ revision }` | 200 review, or 403 `not_approver` |

## Emails

| Method and path | Purpose | Answer |
|---|---|---|
| `GET /api/batches/{id}/notifications` | The batch's emails and their state | 200 list |
| `GET /api/emails` | All your emails, 25 a page, with a count for each status. Takes `search`, `status`, `type`, `batch`, `sort` and `page` | 200 `{ emails, total, page, pageSize, counts }` |
| `GET /api/emails/{id}` | One email with its attempts, the last problem, and whether it can be sent again | 200 |
| `POST /api/notifications/{id}/requeue` | Send a failed email again | 204, or 409 `already_sent`, `not_dead` or `refused_for_good` |

"Sent" means that the mail server accepted the email. [Activity and emails](../../activity.md#emails) explains each status and when an email can be sent again.

## Activity

[Activity and emails](../../activity.md) explains where each entry comes from. A worker's `state` is `running`, `idle`, `offline` or `unknown`.

| Method and path | Purpose | Answer |
|---|---|---|
| `GET /api/activity` | What happened, newest first, 25 at a time. Takes `batch`, `worker`, `type`, `status`, `from`, `to` and `before` | 200 `{ entries, next }` |
| `GET /api/activity/overview` | The three workers, batches that aren't finished, and email counts | 200 `{ workers, tasks, emails }` |
| `GET /api/batches/{id}/activity` | Where a batch is, each stage, its emails and its newest history | 200 `{ now, stages, emails, history }` |

## Ask

| Method and path | Purpose | Request | Answer |
|---|---|---|---|
| `POST /api/ask` | Answer a question | `{ question }`, 3 to 500 characters | 200 answer |
| `POST /api/ask/stream` | The same, with progress. The website uses this one | The same | 200 `text/event-stream` |

An answer holds:

| Field | Meaning |
|---|---|
| `question`, `answered`, `unclear` | The question, whether a query answered it, and whether it had several meanings |
| `headline`, `keyNumbers`, `chart` | Worked out by the API from the rows. `chart` is `line`, `bar` or null |
| `columns`, `rows`, `truncated` | The result, at most 1,000 rows, and how each column's numbers are written |
| `explanation`, `sql` | How the question was read, and the query with its values |
| `detail` | The explanation in parts: `read`, `calculation` (label and text), `how` and `limits`. Null without an answer |
| `reason` | Why there is no answer: `unclear`, `word`, `missing`, `records`, `calculation`, `conflict` or `several`. Null with an answer |
| `followUps` | More questions. With `unclear`, the meanings to choose from |

The stream sends these events:

| Event | Data |
|---|---|
| `step` | `{ stage, state }`. Stage is `read`, `check`, `plan` or `run`. State is `active`, `done` or `failed` |
| `answer` | The answer above. Ends the stream |
| `problem` | `{ status, code, detail }`. Ends the stream |

Closing the connection stops the work. Both addresses share a limit of 20 questions a minute for each person.

## Errors

| Status | Codes | Meaning |
|---|---|---|
| 400 | `invalid_datasets`, `unknown_dataset`, `file_type`, `file_size`, `invalid_sha256`, `invalid_decision`, `comment_required`, `comment_too_long`, `invalid_comment`, `invalid_page`, `invalid_question`, `invalid_answer`, `bad_cursor` | The request itself is wrong |
| 400 | `question_refused` | The question seems to hold an id, a contact detail or an exact day |
| 401 | | No token, or it has expired |
| 403 | `not_approver` | The account may not decide |
| 404 | `not_found` | It doesn't exist or belongs to someone else |
| 409 | `missing_files`, `missing_dependencies`, `dataset_not_expected`, `file_not_arrived`, `upload_superseded` | The batch's files aren't ready for this |
| 409 | `batch_sealed`, `not_sealed`, `stale_revision`, `stale`, `already_decided`, `not_ready`, `unanswered`, `too_late`, `nothing_to_change`, `not_failed`, `not_dead`, `already_sent`, `refused_for_good` | Something changed first, or the step doesn't fit the current state |
| 409 | `result_missing`, `result_inconsistent` | A prepared file is missing or can't be accounted for |
| 422 | `no_valid_query` | The database refused or stopped the query |
| 429 | `too_many_questions` | More than 20 questions in a minute |
| 500 | `internal_error` | A fault in Verity |
| 503 | `service_unavailable` | The database or the storage can't be reached |
| 504 | `ask_timeout` | The question took longer than 30 seconds |

## Services the API calls

| Service | For |
|---|---|
| Supabase Auth | The public keys that check a token's signature |
| PostgreSQL | All records, through two limited logins |
| Supabase Storage | Signing upload links, reading files to check and review them |

It calls no AI model: see [How Ask works](ask.md#privacy).

## Related

[Architecture](architecture.md) · [How Ask works](ask.md) · [Database](database.md)
