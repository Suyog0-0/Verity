# Phase 3: Uploads and batches

> **In simple words:** People can sign in and upload their files as one set, called a batch. Verity checks each file when it arrives and says clearly if something is wrong.

| | |
|---|---|
| **Status** | Completed |
| **Built** | 22 December 2026, commit `1207d8b`, with security fixes in `0da4b03` |

## Goals and requirements

**Goals**

- Let a person sign in, create a batch, upload files and finish the batch.
- Check every file on arrival and give a clear reason for a refusal.
- Tell the owner by email when a file is accepted.

**Requirements**

- People can only reach their own batches and files.
- A lost connection or a double click must not create anything twice.
- The browser never holds a storage password.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | The database record comes first and the file second. Files go straight to storage through a signed link. Emails wait in an outbox table |
| APIs and integrations | Supabase Auth and Storage, Gmail. The first [batch, upload and email addresses](technical/api.md#batches-and-files) |
| Database changes | The private bucket. Tables `batches`, `uploads`, `events` and `email_outbox`. Logins `verity_api` and `verity_worker` |

## How it was built

In this phase Verity became something you can use. You sign in, create a batch, upload your CSV files, and finish the batch. Verity checks each file and emails you when one is accepted. Cleaning came later, in [Phase 4](phase-4.md).

| Part | Where |
|---|---|
| The rules for batches and uploads | `backend/Verity.Api/Application/BatchService.cs` |
| The CSV checks | `backend/Verity.Api/Application/CsvCheck.cs` |
| Tables and security rules | `supabase/migrations/` |
| The email sender | `worker/verity_worker/notify.py`, with the words in `emails.py` |
| The screens | `frontend/src/app/ingest/` |

## 1. What is event-driven ingestion?

**Ingestion** means getting data into a system. **Event-driven** means that when something happens, the system records it, and that record starts the next step.

Think of a doorbell. You don't open the front door every 30 seconds to see if someone is there. The visitor rings, and then you go.

Verity records four kinds of event in the table `app.events`: `upload_accepted`, `batch_ready`, `batch_revised` and `notification_requeued`. Events are only ever added, never edited, so the table is also a history of what happened.

## 2. Why not check Storage every 30 seconds?

Checking again and again is called **polling**. It was rejected for three reasons:

- Almost every check finds nothing, so it's wasted work.
- It's slow. A file can wait 30 seconds before anyone notices it.
- It needs a program that never stops, and free hosting puts idle programs to sleep.

There's a deeper problem too. A file lying in Storage doesn't say who sent it, which batch it's for, or whether the upload finished. Verity's own database row says all of that, so the row comes first and the file second.

**How the email sender gets woken up.** Postgres can send a small signal to a connected program. The program says `LISTEN`, and a database trigger says `NOTIFY` when an email is queued. In between, the program sleeps. The signal carries no data and may get lost, for example when the program is off. That's fine, because the email is a row in a table, and the program looks at the table every time it starts.

*Why not a Supabase webhook or Edge Function?* Edge Functions block the port used for email (587). Webhooks need a public web address, and Verity had none at the time.

## 3. Private Storage

Files live in a Supabase Storage **bucket** named `verity-data`. A bucket is like a top-level folder. Ours is private: no public links, CSV files only, 50 MB at most.

Every file goes to a path like this:

```text
incoming/<user id>/<batch id>/r1/<upload id>.csv
```

Verity makes up every part of that path. Your own file name is only a label on the screen. If it were part of the path, someone could name a file `../../processed/evil.csv` and try to write somewhere they shouldn't. Prepared results go to a separate folder, `preparation/`.

## 4. How does a signed upload work?

The browser needs to put a file in a private bucket, but it must never hold the Storage password. The answer is a **signed URL**: a link that already contains permission for one action.

1. The browser asks the API: "I want to upload customers.csv, 167 KB, with this fingerprint."
2. The API uses its secret key to sign a link and sends back only the link.
3. The browser sends the file to that link, straight to Storage.

It's like a cloakroom ticket: it works for one coat, tonight only, and nobody gave you the key to the cloakroom. We tried to misuse a real link. A different path, a different size, a different file type, and an expired link were all refused. So was using the same link twice: once a file is stored, the link can't replace it.

## 5. What is a batch?

A set of files that belong together and are processed together. When you create one, you choose which files it should contain: customers, policies, claims, or some of them.

Why not process each file as it arrives? Because a claim refers to a policy, and a policy refers to a customer. You can only check those links when you have the whole set.

## 6. Dependencies

```text
customers  →  policies  →  claims
```

A policy without its customer makes no sense, so policies depend on customers, and claims depend on policies. You can still upload in any order. If claims arrive first, Verity keeps the file and shows "waiting for policies".

To finish a batch, each parent must be **in the same batch** or **already loaded** by an earlier one. Preparation still needs the parent file in the same batch, so include it even if it's already loaded: identical rows are kept as they are ([Phase 5](phase-5.md)).

## 7. What does "sealing" mean?

Pressing **Finish batch** seals it: no more uploads, and the set of files is fixed. Like sealing an envelope, it says "this is complete, go ahead".

Verity can't guess this. After two files it doesn't know whether a third is coming, so you decide. It then checks that every expected file is there, valid, and has its parents. If two requests arrive at the same moment, the database makes one wait for the other (a **row lock**), so a batch is only ever sealed once.

## 8. Why does the revision number go up?

Say you finish a batch and then notice a wrong file. **Revise batch** reopens it and changes revision 1 to revision 2.

The number protects you from old messages. Imagine that Phase 4 is slow and picks up "revision 1 is ready" after you've already moved on. It compares numbers, sees that the batch is now at 2, and ignores the message. Without the number, it would clean the wrong files. A database rule makes sure the revision can never go down.

## 9. What happens when you upload the same dataset twice?

- **A different file:** the new one becomes current, and the old one is marked **superseded**, which means replaced. It stays in the history.
- **Exactly the same file:** nothing new is created.
- **A new file that fails its checks:** it's marked **invalid**, and the earlier good file stays in use.

## 10. What is SHA-256 for?

SHA-256 turns any file into a 64-character **fingerprint**. Change one letter and the fingerprint is completely different.

Your browser calculates it before uploading. The API reads the stored file and calculates it again. If they match, the file arrived whole and unchanged. The same trick is how Verity recognises that you uploaded an identical file.

## 11. The transactional outbox

Accepting a file means doing two things: saving "accepted" in the database, and sending an email. What if the program crashes between them?

- Save first, then crash: the email is never sent.
- Email first, then crash: you're told about a file that was never saved.

A database **transaction** is all or nothing, but it can't include an email. So Verity doesn't send the email there. It writes *"this email needs sending"* into a table, `app.email_outbox`, in the **same transaction** as "accepted". Either both are saved or neither is. The email sender then works through that table, like a post office emptying an outbox tray.

## 12. Idempotency

A long word for a simple idea: **doing it twice has the same result as doing it once.** A lift button is idempotent. Pressing it five times doesn't bring five lifts.

Networks lose replies, so programs ask again. Verity is built for that:

- The browser picks the batch's id, so asking twice creates one batch.
- Each event and email has a unique key, such as `arrival:<upload id>`. The database refuses a second row with the same key.
- "Upload finished" sent eight times at once makes one event and one email. There's a test for exactly that.

## 13. Retries and the dead-letter state

Gmail may be down for a minute, so a failed email is tried again with growing pauses:

| Attempt fails | Wait before the next |
|---|---|
| 1st | 1 minute |
| 2nd | 5 minutes |
| 3rd | 30 minutes |
| 4th | 2 hours |
| 5th | none: it's marked **dead** |

The pauses grow so a struggling server isn't hammered. **Dead** means "stop trying, a person should look". The row and its last error stay. The owner can send it again, and that is recorded as an event together with the old attempt count.

What if the program crashes *while* sending? Each email is claimed for 10 minutes. If nobody reports back by then, the claim expires and it can be tried again.

## 14. Why can't email be "exactly once"?

Because two computers are involved, and the message between them can get lost:

1. Verity sends the email. Gmail accepts it.
2. Verity crashes before writing down "sent".
3. After a restart, the row still says "sending". Did it go out? There's no way to know.

You must choose: maybe send twice, or maybe never send. Verity chooses maybe twice, called **at-least-once**, because a duplicate is annoying but a missing notice is worse. Both copies carry the same `Message-ID`, so they're easy to recognise.

## 15. How Phase 4 uses a finished batch

Sealing saves a `batch_ready` event with the batch id, the revision, and each file's id and SHA-256. Phase 4 does three things before it starts:

1. Check that the event's revision is still the batch's revision, and that the batch is still ready. If not, ignore the event.
2. Read exactly the files listed in the event.
3. Calculate each SHA-256 again. An upload link can't change a stored file, but anything holding the server's Storage key could, and storage can fail. A changed file has a different fingerprint and must be refused.

## How users are kept apart

When you sign in, Supabase gives your browser a signed **token** that says who you are. The API checks the signature and takes your user id only from there, never from the web address or the request.

Then there's a second lock. For each request, the API tells Postgres which user is asking, and **row-level security** hides everyone else's rows. Even if we forgot a filter in our code, the database would still return nothing. The email sender has its own login, which can't read any table at all. It can only call three small functions.

## Checking who you're talking to

Encryption alone isn't enough. It hides your words from others, but it doesn't prove who is listening. Imagine whispering a password to someone in a very convincing costume.

So the API and the email program also check the database server's **certificate**, a kind of ID card signed by Supabase. The file `supabase/prod-ca-2021.crt` holds Supabase's public signature to compare it with. The setting is called `verify-full`. If the ID card is wrong, the program refuses to connect.

## Try it

You need a login first: in the Supabase dashboard, go to **Authentication → Users → Add user**. Start the API and the frontend (see the [developer guide](../development.md#run-it-locally)), open http://localhost:4200, and upload the files from `data/`. To see a rejection, copy one, delete a column, and upload the copy.

Leave the email program off if you don't want real emails. They'll wait in the table.

## Two mistakes the checks caught

- **A progress bar that never moved.** Angular's newest default way of sending requests can't report upload progress. The automatic test passed because it faked the progress. Uploading in a real browser showed the problem.
- **A badly encoded file crashed the check** instead of being rejected with a clear message. A test with deliberately broken bytes found it.

The lesson: tests with fakes are fast and useful, but also try the real thing once.

## Testing and validation

Automated tests cover the API, the database rules and the screens, including eight identical requests at once. Real upload links were also misused on purpose, and all attempts were refused. The project's notes record one approved live email test. It wasn't repeated for this document.

## Outcome

The first version of Verity that a person could use, with the batch rules every later phase builds on.

## Known limitations

- Three file types with fixed columns, 50 MB each.
- An email may arrive twice, but it is never lost silently.
- The email worker isn't hosted, so emails wait until someone starts it.

## What changed later

- The original brief checked the storage every 30 seconds. This phase replaced that with events, as section 2 explains.
- The screens were redesigned several times. See [Phase 7](phase-7.md).
- Emails got their own pages on 25 December 2026, where a failed one can be sent again: [Activity and emails](../activity.md).

## Related

[Phase summary](phase-summary.md) · [Workflows](technical/workflows.md) · [Database](technical/database.md) · Previous: [Phase 2](phase-2.md) · Next: [Phase 4](phase-4.md)
