# Release plan: phases 3 to 5

> [!IMPORTANT]
> **Prepared on 25 December 2026, not carried out.** Each step that changes the live project needs the owner's approval. This plan belongs to the [next version's](development.md#what-comes-next) phases.

## What is live, and what waits

| Part | Live | Waiting |
|---|---|---|
| Database | 8 migrations, up to `20261225120000_activity.sql` | 3 migrations |
| API on Render | `0b74cff` (phase 2) | `ce5b4c3` or later |
| Website on Vercel | `0b74cff` (phase 2) | `ce5b4c3` or later |
| Workers | None hosted | A new prepare worker. Load and email didn't change |

Render's settings, the Dockerfile, the packages and the sandbox image are the same as in phase 2. **No setting has to be added or changed.** `GEMINI_API_KEY` and `MODEL_CHAIN` are gone from Render.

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

On a local copy. **It didn't come from a backup of today's database:** the newest one is from 25 December 2026, 10:25, just before phase 2, and holds six migrations. The two phase 2 migrations were added to the copy by hand.

Compared with the live database afterwards, the copy had the same tables, columns, functions, rules and rights, and the same rows in every Verity, analytics and storage table. Only sign-in records and the list of applied migrations differed. That makes it a good stand-in, not a full rehearsal. Still to do is the same rehearsal on a new backup, in step 2.


| Tried | Result |
|---|---|
| All three in order | Less than a second each. Every old row kept its values |
| An error at the end of the first | Nothing left behind |
| The second without the first, the third twice | Refused, nothing changed |
| Live API on the new database | Works. All seven batches open, no errors |
| New API on the new database | Works. All seven batches open, no errors |
| **New API on the old database** | **Batch and Activity pages fail with 503**, so the migrations have to come first |

## Order

1. **Check.** `main` is what you want to release, the tests have passed, and no worker is connected to the live project.
2. **Back up** the database and rehearse the three migrations on the restored copy, as below. Stop if anything differs.
3. **Look at what would be applied.** It has to list exactly the three files.

   ```bash
   npx supabase db push --remote --dry-run
   ```

4. **Apply** them. The live API and website keep working.

   ```bash
   npx supabase db push --remote
   ```

   ```bash
   npx supabase migration list --remote
   ```

5. **API.** Render builds it from `backend/Dockerfile`. That image wasn't built on a computer first, only its publish step, so the build on Render is its first full test. In Render, open `verity-api-suyog`, press **Manual Deploy**, then **Deploy latest commit**. Open `/health`, which only shows that it runs, then sign in and open a batch.
6. **Website.** From `frontend/` in a clean checkout that is linked to the Vercel project:

   ```bash
   vercel build --prod && vercel deploy --prebuilt --prod
   ```

7. **Prepare worker.** Nothing to deploy, because no worker is hosted. See [below](#the-prepare-worker).
8. **Check**, as below. Then update the pages that say "not released".

No planned downtime. Render's free plan can take about a minute to answer the first request. Everything here costs $0.

### Backup

Supabase's free plan keeps no backups. The backup of 25 December was taken before the phase 2 migrations, so take a new one right before step 3. It only reads, costs nothing and stays on your computer, readable only by you.

- `pg_dump -Fc` with the schemas `app`, `analytics`, `worker_api`, `ask`, `supabase_migrations`, `auth`, `storage` and `public`
- `pg_dumpall --roles-only --no-role-passwords`

Restore it into a local container. It has to show eight migrations and the same rows as the live database. Apply the three migrations to that copy, and open every batch with both the live and the new API, before going on. It doesn't hold the uploaded files, but the migrations don't touch those.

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

Phase 6 of the next version, small functions written by an AI, is **optional**: the roadmap allows it only if phase 4 shows a need. It hasn't. The fixed operations and the questions cover every requirement of phases 1 to 5. It would also need phase 0D, an outside AI provider, and an approved security design.

**Recommended:** defer it. Look at it again only when a real file can't be prepared with the fixed operations, and adding one more fixed operation isn't enough.
