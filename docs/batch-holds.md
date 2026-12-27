# Batches on hold

A hold keeps an open batch as it is. Nobody can finish it, change its files or its revision, so no worker can prepare or load it. Its files, runs, approvals and history stay.

**Status:** live since 26 December 2026 in the database, the API and the website. [Three batches](#batches-on-hold) are on hold.

## How it is enforced

The rule is in the database ([20261228090000_batch_holds.sql](../supabase/migrations/20261228090000_batch_holds.sql)), so it also holds without the website or the API:

- A held batch has to be open (`collecting`). Workers only take finished batches, so they can't take a held one. This binds every role, administrators included.
- While a batch is held, its row and its uploads can't change.
- A hold and a finish at the same moment wait for each other. Only one of them wins.
- Holding and releasing each write an event with the reason, the time and the database login, in the same transaction.
- The API's login can't create, change or remove a hold, and can't write those events. There is no address in the API for it.

The administrator login owns the tables, so it could still remove a hold by hand, without an event. Always use the script below.

Only an open batch can be held. For a finished one, choose **Revise batch** first.

## Hold or release a batch

This uses the administrator login in your local `.env`, so it starts only with `VERITY_ALLOW_HOSTED=yes` in front. Without `--yes` it only shows the batch and changes nothing.

```bash
VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/hold_batch.py hold FULL-BATCH-ID "The reason"
```

```bash
VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/hold_batch.py hold FULL-BATCH-ID "The reason" --yes
```

### Release a hold

Get the owner's approval for this one batch first. Then look at it, and run the second command only if it is the right one:

```bash
VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/hold_batch.py release FULL-BATCH-ID "The reason"
```

```bash
VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/hold_batch.py release FULL-BATCH-ID "The reason" --yes
```

The batch is then open again, with the same revision and files. Releasing doesn't finish it or start a worker, but its owner can finish it from then on. The history keeps the hold and adds a `batch_released` event with both reasons.

### Good to know

Without anything after it, the script lists the batches on hold. The owner of the batch sees the reason, so don't put anything private in it.

The history names the login (`postgres`), not the person, because everybody who runs the script uses the same one.

## What is live

Released on 26 December 2026. The database, the API and the website all have it:

| Part | Live version |
|---|---|
| Database | 12 migrations, the last one `20261228090000_batch_holds.sql` |
| API on Render | Since `12ee7ca`, now `8d4086d` |
| Website on Vercel | Since `12ee7ca`, now `d5864fb` |
| Workers | None hosted, as before |

[Deployment](deployment.md#database-migrations) says what is finished but not in use.

### Batches on hold

As of 26 December 2026. For the current list, run the script without anything after it.

| Batch | Revision | On hold since (UTC) | Why it is parked |
|---|---|---|---|
| `0216fb07-5e62-48ab-8ae4-66685ac0dcb9` | 2, open | 26 December 2026, 06:46:03 | All its rows are already loaded from a newer cleaning of the same files. |
| `e777d4e0-dfe5-437f-a39f-c67e0cf4c3c4` | 3, open | 26 December 2026, 06:46:09 | Replaced by a later batch. Not to be used again. |
| `fc49a9e6-bca0-4c25-9937-2fc7e6aca534` | 3, open | 26 December 2026, 06:46:16 | Synthetic test data that was rejected. Kept as test evidence. |

The reason saved with all three, which the website shows, is: "User-requested operational hold. Do not process or finish without explicit release authorisation." Each has one `batch_held` event with this reason, its revision, the time and the login `postgres`.

**Don't release any of them without the owner's explicit approval.**

### What was checked, and where

| Checked | Where |
|---|---|
| The migration, the three holds with their events, and that no other batch changed | On the live database |
| All three show **On hold** with the reason, and offer no Finish, Revise or upload | On the live website |
| The API and the database refuse to finish a held batch or change its files. The database refuses the finish even with the administrator login | Only on a computer, with invented data |
| The Prepare and Load workers don't take a held batch | Only on a computer, with invented data |
| A hold and a finish at the same moment | Only on a computer, with invented data |
| Releasing a hold, then finishing the batch | Only on a computer, with invented data |

Nobody tried to force a change to a held batch on the live site or in the live database, and no hold has been released there.

## Going back to an older version

Return the website, then the API, and leave the migration. Holds keep working: an older API can't finish a held batch either, it only gives a less helpful message. This has not been practised.
