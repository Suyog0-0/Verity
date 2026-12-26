# Batches on hold

A hold keeps an open batch as it is. Nobody can finish it, change its files or its revision, so no worker can prepare or load it. Its files, runs, approvals and history stay.

**Status:** built and tested locally on 26 December 2026. It isn't in the live database, API or website yet.

## How it is enforced

The rule is in the database ([20261228090000_batch_holds.sql](../supabase/migrations/20261228090000_batch_holds.sql)), so it also holds without the website or the API:

- A held batch has to be open (`collecting`). Workers only take finished batches, so they can't take a held one. This binds every role, administrators included.
- While a batch is held, its row and its uploads can't change.
- A hold and a finish at the same moment wait for each other. Only one of them wins.
- Holding and releasing each write an event with the reason, the time and the database login, in the same transaction.
- The API's login can't create, change or remove a hold, and can't write those events. There is no address in the API for it.

Only an open batch can be held. For a finished one, choose **Revise batch** first.

## Hold or release a batch

This uses the administrator login in your local `.env`. Without `--yes` it only shows the batch and changes nothing.

```bash
uv run --project worker python scripts/hold_batch.py hold FULL-BATCH-ID "The reason"
```

```bash
uv run --project worker python scripts/hold_batch.py hold FULL-BATCH-ID "The reason" --yes
```

`release` works the same way and also needs a reason. Without anything after it, the script lists the batches on hold. The owner of the batch sees the reason, so don't put anything private in it.

The history names the login (`postgres`), not the person, because everybody who runs the script uses the same one.

## Release it

1. Back up the database and try the migration on a local copy of it, as in [Database migrations](deployment.md#database-migrations).
2. Apply the migration. The version of the API that is live now keeps working with it.
3. Deploy the API, then the website. The new API needs the migration.
4. Hold the batches that should stay parked, one at a time: first without `--yes`, then with it.

| Batch | Expected first | Reason |
|---|---|---|
| `0216fb07-5e62-48ab-8ae4-66685ac0dcb9` | Revision 2, open | All its rows are already loaded from a newer cleaning of the same files. |
| `e777d4e0-dfe5-437f-a39f-c67e0cf4c3c4` | Revision 3, open | Replaced by a later batch. Not to be used again. |
| `fc49a9e6-bca0-4c25-9937-2fc7e6aca534` | Revision 3, open | Synthetic test data that was rejected. Kept as test evidence. |

To go back, return the website, then the API, and leave the migration. Holds keep working: an older API can't finish a held batch either, it only gives a less helpful message.
