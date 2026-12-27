# Phase 5: Human review and loading

> **In simple words:** A person looks at the cleaned rows and says yes or no. Only approved rows are saved for use, either all of them or none.

| | |
|---|---|
| **Status** | Completed. The live activity feed from the original brief was postponed |
| **Built** | 22 December 2026, commit `97f0cb6`, with review fixes in `d51ef87` |

## Goals and requirements

**Goals**

- Show a reviewer what happened to every row, and why.
- Record one clear decision for each result.
- Load an approved result completely or not at all.

**Requirements**

- Only listed people may decide, and only about their own batches.
- What is loaded must be exactly what was approved.
- Loaded data is never overwritten.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | The decision stores fingerprints of what was decided on, and the load compares them again. Rows wait in a staging table and are loaded in one transaction |
| APIs and integrations | Supabase Storage. [Review and load addresses](technical/api.md#preparation-review-and-loading) |
| Database changes | Tables `approvers`, `reviews`, `loads` and `staging`, and the `analytics` schema |

## How it was built

Phase 4 stops with a cleaned copy that nobody has approved. In this phase a person looks at that copy and approves or rejects it. Only an approved copy is loaded into the analytics tables, and it's loaded completely or not at all.

| Part | Where |
|---|---|
| Tables, rules and permissions | `supabase/migrations/20261222210000_review_and_load.sql` |
| The loading worker | `worker/verity_worker/load.py` |
| The review endpoints | `backend/Verity.Api/Application/ReviewService.cs` |
| The review screen | `frontend/src/app/ingest/review-panel.ts` |
| Who may decide | `scripts/approvers.py` |
| Tests | `worker/tests/test_load.py`, `backend/Verity.Api.Tests/ReviewTests.cs`, `frontend/src/app/ingest/review-panel.spec.ts` |

## 1. The path of one batch

```
Awaiting review ──approve──▶ Approved ──▶ Loading ──▶ Loaded
       │                         ▲           │
       │                         │           └──▶ Loading failed
       │                         └──try again───────────┘
       └──reject──▶ Rejected
```

**Loaded** and **Rejected** are final for that result. After a rejection, choose **Revise batch**, correct the files and finish it again. That makes a new revision with a new result to decide on.

## 2. What the reviewer sees

- **The row count.** Rows received = clean + set aside + exact copies removed. Nothing disappears without being counted.
- **Every row, before and after.** Each row is marked as unchanged, changed, set aside or copy removed. You can show one kind only. A changed value shows the original beside the new one, with the reason.
- **Cleaning rules.** Every rule of the final frozen plan, with the severity it was given. "Medium" means the model guessed a meaning, such as `Mid → Central`, so look at those first.
- **Fingerprints and history.** Closed at first, one click away.

The number of changed values isn't taken from the rules. The API compares your uploaded file with the prepared one, row by row, so a value that only lost a space counts too. If a row can't be accounted for, it shows an error instead of a guess.

A date that could be read two ways, such as `03/04/2020`, or that doesn't exist, is never guessed. Its row is set aside with its original values.

Rows come 50 at a time. The API reads them from private Storage and never sends a storage address to the browser.

## 3. Who may decide

Two things must both be true: the batch is yours, and your account is on the list in `app.approvers`. The app can't change that list. Only this command can, because it signs in as the database administrator:

```
VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/approvers.py add EMAIL
```

Hiding a button isn't security. The screen hides **Approve** from people who aren't on the list, but the database function `app.decide_review` checks again every time. It learns who is asking from the verified sign-in token, never from something the browser sent.

## 4. What exactly is approved?

"Batch 42 is approved" would be too vague, because a batch can change. So the decision stores a **snapshot**: the revision, the run, the cleaning plan's hash, and the SHA-256 fingerprint of every prepared file. The load compares it again:

| Something changed after approval | What happens |
|---|---|
| The batch was revised | The load is dropped (`superseded`) |
| The run or its fingerprints differ from the snapshot | The load fails |
| A stored file has different contents | The load fails |
| A file has a different number of rows | The load fails |

A decision can't be edited or deleted. No role that the app uses has permission to do it.

## 5. Two people press at the same moment

The function first locks the batch's row. The second request waits, then finds the first decision and gets "already decided". A `unique` rule on the run is a second barrier: the table can't hold two decisions about one result. Pressing the same button twice is harmless.

## 6. How loading works

1. The worker **claims** the load and gets a secret token and 20 minutes. If it stops, another worker can take over, and the old token no longer works.
2. It downloads each clean file and checks its fingerprint and every value against `worker/rules/checks.json`.
3. It sends the rows to a waiting area, `app.staging`. A half-filled waiting area harms nothing.
4. One call, `worker_api.load_batch`, does the rest in **one transaction**: it checks the approval, adds customers, then policies, then claims, writes the log and marks the batch as loaded.

A transaction is all or nothing. If the last claim is refused, the first customer disappears too. That's why a partly loaded batch can't exist, and why it can't look successful.

## 7. The same row again

Files often overlap. If a customer is already loaded:

- and **every value is the same**, the loaded row stays as it is and counts as "already there";
- and **anything is different**, the whole load stops. The screen says how many rows differ, and nothing is saved.

Verity never overwrites loaded data. The loading role has no `update` or `delete` permission on those tables, so even a mistake in the code couldn't do it.

## 8. When a load fails

A short problem, such as Storage not answering, is tried again by itself, three times at most. After that, or when the data is refused, the screen shows the reason and a **Try the load again** button. It uses the same approval and doesn't prepare anything again. Each try stays in the history.

If the reason is in the files, trying again won't help. Revise the batch instead.

## 9. Keeping users apart

Every row in `analytics` has an `owner_id`, and it's part of every key. Two users can both have a customer `C00001`, and a policy can't point at somebody else's customer. Row-level security allows a load to touch only the rows of the batch's owner. The API's and the worker's logins can't read the `analytics` tables at all. Ask has a separate login that can read three views ([Phase 6](phase-6.md)).

## Run it

```
cd worker && WORKER_ALLOW_HOSTED=yes uv run python -m verity_worker.load --batch BATCH_ID
```

| Command | Loads | Stops |
|---|---|---|
| `python -m verity_worker.load` | Every approved batch, now and later | When you stop it |
| `python -m verity_worker.load --once` | Every approved batch that's waiting now | When none are left |
| `python -m verity_worker.load --batch BATCH_ID` | Only the batch you name | After one attempt at it |

Against a Supabase project, each of these needs `WORKER_ALLOW_HOSTED=yes` in front. See [Workers and the live data](../development.md#workers-and-the-live-data).

The database must have the Phase 5 migration first. Without it, the batch list and the review can't be read.

## Check yourself

1. Why does the decision store fingerprints, and not only the batch number?
2. Why is it safe that the waiting area can be half full?
3. The **Approve** button is hidden for some people. Why does the database check anyway?

## Testing and validation

Tests cover permissions, two decisions at once, changed files, conflicts and failed loads. On 22 December 2026 the full invented dataset was approved and loaded on the hosted database: 4,935 customers, 7,725 policies and 4,429 claims, checked row by row.

## Outcome

Approval is the only way for data to become usable, and every loaded row can be traced to a file, a rule and a decision.

## Known limitations

- A policies file still needs its customers file in the same batch, and claims need policies, because preparation checks them against each other. Send the parent file along again: identical rows are simply kept.
- After a conflict, the screen says how many rows differ in each file, but not which ones.
- Each page of rows reads the whole file again. A file with 320,000 rows takes about 0.6 seconds on a laptop, and longer on the small server.
- There is no undo for a loaded batch.
- Someone has to start the load worker. It isn't hosted.

## What changed later

- The original brief wanted a rejected result to go back to the AI with the comment. Here a rejection is final for that result, and the person revises the batch.
- The brief's live activity screen became a status list that asks for news every 4 seconds. Live progress was built for Ask in [Phase 7](phase-7.md). The [Activity pages](../activity.md) followed on 25 December 2026.

## Related

[Phase summary](phase-summary.md) · [Database](technical/database.md) · [User manual: reviewing a batch](user-manual/reviewing-a-batch.md) · Previous: [Phase 4](phase-4.md) · Next: [Phase 6](phase-6.md)
