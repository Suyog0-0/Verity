# Release of phases 3 to 5

> [!IMPORTANT]
> **Live since 25 December 2026.** Phases 3, 4 and 5 of [V2](development.md#the-phases-of-v2) are in the live database, API and website. After [the live test](#the-live-test), this page is the plan the release followed.

## What is live

| Part | Before | With this release |
|---|---|---|
| Database | 8 migrations, up to `20261225120000_activity.sql` | All 11, up to `20261227090000_unfamiliar_files.sql` |
| API on Render | `0b74cff` (phase 2) | `350d882` |
| Website on Vercel | `0b74cff` (phase 2) | `350d882` |
| Workers | None hosted | None hosted. Nothing runs by itself, so the owner starts a worker by hand for one batch |

Later releases went further: the API is at `d31f9a1` since 28 December 2026, the website at `d5864fb` since 26 December, and the database has 12 migrations. [Deployment](deployment.md#database-migrations) has the current state.

| Checked | Where |
|---|---|
| Sign-in, older batches, Activity, Emails, Ask, the file types the upload page accepts | On the live site, without changing anything |
| Questions, both approvals, cleaning, Great Expectations and a `Label: value` text file | On the live site, with [one invented batch](#the-live-test) |
| Other separators, JSON and JSON Lines, policies and claims in the new steps, asking for changes, rejecting a plan or a cleaned result, loading a batch prepared this way | Only on a computer, with invented data |
| That one user can't see another's data | Only on a computer. The live project has one account |

Render's settings, the Dockerfile, the packages and the sandbox image are the same as in phase 2. **No setting has to be added or changed.** Their names are in [Deployment](deployment.md). `GEMINI_API_KEY` and `MODEL_CHAIN` are gone from Render.

## The live test

On 25 December 2026, one invented batch went through the new steps on the live site, with the website and the API at `350d882`. The Prepare worker ran by hand on the owner's computer, for this batch only.

- **Batch:** `e6c7de9a-e5d8-4eb4-a206-6b4efb711719`
- **File:** `VERITY_SYNTHETIC_APPROVAL_TEST.txt`, two invented customers written as `Label: value`

| Step | Result |
|---|---|
| Reading the file (phase 5) | Recognised as labels and values, two records |
| Questions (phase 3) | Five about columns and two about values. No choice was made in advance |
| Cleaning plan | Contained the answers as given |
| First approval | Required: the worker cleaned nothing before it |
| Cleaning with PySpark (phase 4) | Ran once. One row clean, one set aside because its age was missing |
| Second approval | Required: Great Expectations didn't start before it |
| Approved result | Matched its stored list of files, and every value pointed to its line in the uploaded file |
| Great Expectations | All 14 checks passed. Nothing was cleaned a second time |
| End | **Awaiting review** |

**What it left behind**

- **Nothing was loaded.** The Load worker didn't run, and the business tables have no invented row.
- **No email was sent.** The Email worker didn't run. The batch added two waiting emails, so the queue went from 17 to 19. The first 17 didn't change.
- **Every file is still there:** the uploaded one and its results. Nothing in the storage was deleted.
- **Leave the batch at its final review.** Approving it would queue an invented customer for loading.

The test also found wrong words on the website. They were corrected in `2a721cd`, and **the corrections are live**: first released on 25 December 2026, and part of every release since.

| Where | Was | Now |
|---|---|---|
| Final review | A person's own answer was called the model's suggestion | "from your answer" |
| Activity page of a batch | The second approval was "not built yet" | "You decide three times", with the cleaned result as the second |
| Activity pages, while the second approval waits or was refused | The wrong title and status | "The cleaned result is waiting for your approval", "Waiting for you to approve the cleaned result", "You rejected this result" |

The new words were found in the files that the live website serves. The case of a refused result was tried only on a computer.

## The three migrations

They go in this order. Each needs the one before it.

| File | Adds | Replaces |
|---|---|---|
| `20261225200000_questions_and_plan_approval.sql` | Tables `questions`, `answers`, `plans`, `approvals`, the column `runs.tries_from`, new run states | The functions a worker calls to take and move a run |
| `20261226090000_output_approval.sql` | Table `outputs`, three run states, `submit_output`, `decide_output` | The same functions, and `review_files` |
| `20261227090000_unfamiliar_files.sql` | The columns `uploads.layout` and `questions.retired_at`, `profile_of` | The same functions, `ask_questions`, `answer_question` |

- No column, table or row is removed, and nothing has to be filled in afterwards. Old rows get `0` or empty in the new columns.
- A migration that fails leaves nothing behind, so it can be run again. One that succeeded is recorded and isn't run twice.
- **There is no way back for a migration.** A mistake is corrected with a new one. Restoring a backup is the last resort, because it loses everything written since.

## What was rehearsed

On two local copies of a backup of the live database, taken on 25 December 2026 at 15:04 with all eight migrations. Every row of all 55 tables was the same as in the live database at that moment, and so were the structure and the roles. The files in the storage aren't in the backup, so previews of older files couldn't be tried.

| Tried | Result |
|---|---|
| All three in order, with the command of step 4 | 2 seconds. Every old row kept its values |
| The same while the live API was in use | 650 requests, none failed, the slowest took 0.2 seconds |
| An error at the end of the first | Nothing left behind |
| The second without the first, the third twice | Refused, nothing changed |
| Live API on the new database | Works. All seven batches open, no errors |
| New API on the new database | Works. All seven batches open, no errors |
| **New API on the old database** | **Batch and Activity pages fail with 503**, so the migrations have to come first |
| Old and new website, each with the old and new API, on the new database | All pages open. The new website with the old API asks for plans that don't exist yet, which shows only in the browser console |
| Questions, both approvals and all file formats, with invented accounts and files | 310 browser checks passed. The copied live rows didn't change |
| The API's image, built from GitHub for Render's kind of computer | Starts in about 3 seconds with 512 MB, answers signed-in requests, stops cleanly |

## Order

1. **Check.** `main` is what you want to release, the tests have passed, and no worker is connected to the live project.
2. **Back up** the database, as below. If the live data changed since the rehearsed backup, take a new one and check that it restores.
3. **Look at what would be applied.** It has to list exactly the three files.

   ```bash
   npx supabase db push --remote --dry-run
   ```

   Without `SUPABASE_DB_PASSWORD`, the Supabase tool renews a temporary login for itself on the live database. With it, nothing changes there.

4. **Apply** them. The live API and website keep working.

   ```bash
   npx supabase db push --remote
   ```

   ```bash
   npx supabase migration list --remote
   ```

5. **API.** Render builds it from `backend/Dockerfile`. In Render, open `verity-api-suyog`, press **Manual Deploy**, then **Deploy latest commit**. Open `/health`, which only shows that it runs: the API also starts with most settings missing. Then sign in and open a batch.
6. **Website.** From `frontend/` in a clean checkout that is linked to the Vercel project:

   ```bash
   vercel build --prod && vercel deploy --prebuilt --prod
   ```

7. **Prepare worker.** Nothing to deploy, because no worker is hosted. See [below](#the-prepare-worker).
8. **Check**, as below. Then update the pages that say what is live.

No planned downtime. Render's free plan can take about a minute to answer the first request. Everything here costs $0.

### Backup

Supabase's free plan keeps no backups. A backup only reads, costs nothing and stays on your computer, readable only by you.

- `pg_dump -Fc` with the schemas `app`, `analytics`, `worker_api`, `ask`, `supabase_migrations`, `auth`, `storage` and `public`
- `pg_dumpall --roles-only --no-role-passwords`

`pg_dump` works inside a transaction that the server itself keeps read-only. A read-only setting in the connection isn't enough, because the connection pooler ignores it.

Restore it into a local container. It has to show eight migrations and the same rows as the live database. It doesn't hold the uploaded files, but the migrations don't touch those. Keep it out of Git: it contains the sign-in records.

### The prepare worker

The live queue isn't empty. **Never start a worker for the live project without `--batch`**: on 25 December 2026, one finished batch waited to be prepared, one approved batch to be loaded, and 17 emails to be sent.

For one new test batch, from the `worker` folder of the released version:

```bash
WORKER_ALLOW_HOSTED=yes uv run python -m verity_worker.prepare --batch BATCH_ID
```

Each run stops as soon as it needs you. Run it again after each round of questions, after the plan is approved, and after the cleaned result is approved. That is at least three times.

## Checks after the release

All of them only read, apart from the last.

| Check | Expected |
|---|---|
| `/health` | 200 |
| Any `/api/` page without signing in | 401 |
| Batch list and each older batch | Opens as before, with no question or new approval |
| Activity and Emails | Same entries as before, 17 emails waiting, none sent |
| One question in Ask | An answer with its explanation |
| Browser console and Render log | No errors |
| With a separate yes: one invented batch with other column names | Questions, both approvals, then **Awaiting review**. Stop there: nothing is loaded |

## Going back

1. Return the **website** in Vercel to the deployment that was live before.
2. Return the **API** in Render to `0b74cff`.
3. **Leave the migrations.** The older API works with them.

The older website can't show a batch that waits for an answer or one of the new approvals. Finish, reject or revise such batches first. An older prepare worker can no longer clean anything. Going back was tried on the local copy, never on the live hosts.

## Known limits of this release

- **Nothing prepares a live batch by itself.** People can upload the new formats, but a batch waits until its owner runs the worker.
- Tested with invented files only.
- No email says that a batch waits for an answer or an approval.
- Supabase may pause a free project after a week without activity.

## Proposal: how long to keep files

**Not decided and not built. Nothing deletes a file today.**

On 25 December 2026 the storage held 31 files, 4.1 MB of the 1 GB in the free plan. All 31 belong to a recorded upload or result. An ordinary batch of 17,000 rows takes about 1.7 MB. Large ones are the risk: a file may have 50 MB, so a few full batches could fill the storage.

| Files | Needed for | Proposal |
|---|---|---|
| Uploads | Tracing each value, the before and after view, preparing again | Keep |
| Results that wait, are approved or are loaded | Loading, and the review page | Keep |
| Results that were rejected or replaced | Only for looking at them again | May go 90 days after the decision |
| Files without a record, left by a crash | Nothing | List them, and delete by hand |

| Option | For | Against |
|---|---|---|
| Keep everything | Full history, nothing to build | Fills up some day |
| Delete at the moment of rejection | Least storage | A mistaken rejection can't be looked at again |
| **Delete rejected and replaced results after 90 days** | Time to look again, and what counts stays | Needs a small tool |

**Recommended:** decide the rule now, and build the tool only when the storage passes 500 MB. It would be started by hand, first list what it would delete, and then:

- take paths only from the database, and skip every run that is active, waiting, approved or loaded, and every batch on a keep list
- record each file with its path, size, fingerprint, reason, person and time before deleting it, and confirm it afterwards. Deleting a file that is already gone counts as done, so it can be repeated safely
- keep the plan, the approvals, the counts and the fingerprints for good, and let the review page say that the files were removed

## Proposal: phase 6

> The first [V3](v3/architecture.md#not-in-v3) leaves this out as well.

Phase 6 of V2, small functions written by an AI, is **optional**: the roadmap allows it only if phase 4 shows a need. It hasn't. The fixed operations and the questions cover every requirement of phases 1 to 5. It would also need phase 0D, an outside AI provider, and an approved security design.

**Recommended:** defer it. Look at it again only when a real file can't be prepared with the fixed operations, and adding one more fixed operation isn't enough.
