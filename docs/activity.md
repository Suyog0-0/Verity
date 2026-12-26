# Activity and emails

The Activity pages show what the workers, Verity and you did. They have been live since 25 December 2026. **The workers themselves aren't hosted:** the pages show work, they don't start any.

| Page | Shows |
|---|---|
| `/activity` | The three workers, batches that aren't finished, email counts, and everything that happened, with filters |
| `/activity/batches/{id}` | Where one batch is, each stage, its emails and its history. The batch page links here |
| `/activity/emails` | All emails, with search by subject or batch, filters, order and pages |
| `/activity/emails/{id}` | One email, each attempt, and sending it again if that can work |

<img src="assets/verity-activity.webp" width="100%" alt="The activity of a loaded batch: who did each stage, whether it is done, and how long it took.">

*The activity of one batch, on a test system with invented data.*

An email links to its batch's activity, and that page links back to the batch's emails and to the batch itself.

## Where it comes from

Nothing is written just for these pages, except attempts to send an email. Everything else is read from the records the work itself depends on, so the two can't disagree.

| Shown | Read from |
|---|---|
| Batch created, finished, reopened. Files accepted or rejected | `app.batches`, `app.events`, `app.uploads` |
| Preparation and its stages | `app.runs`, `app.run_steps` |
| Questions asked, answered and changed. Only the file and column are named, never a value or an answer | `app.questions`, `app.answers` |
| Plans written, revised, approved, rejected or sent back, and approvals that stopped counting | `app.plans`, `app.approvals` |
| Decisions | `app.reviews` |
| Loading | `app.loads` |
| Emails | `app.email_outbox` |
| Each attempt to send | `app.email_attempts`, written by a database trigger in the same transaction that changes the email |
| Workers | `app.workers`, and jobs that a worker is holding now |

The pages ask again every 5 seconds while something is running or will be tried again, and every 30 seconds otherwise. They stop while the tab is hidden. A refresh, a restart of the API or a missed database notification loses nothing, because the next question reads the same records.

## What the words mean

| Word | Meaning |
|---|---|
| Waiting for a worker | The job is saved and no worker has taken it |
| Your turn | A person must act. This is not a failure |
| Will try again | A worker stopped in the middle, and another attempt is allowed |
| Stopped | Verity refused to go on, and says why |
| Failed | It broke, or every attempt was used |
| Not needed | This batch didn't need that stage, such as a repair |
| Not reached | An earlier stage ended the work |

There are no percentages, because nothing measures them. The pages show the stage, how long it has taken and the worker's last sign of life.

## Workers

| Worker | Does |
|---|---|
| Prepare worker | Cleans and checks a finished batch |
| Load worker | Saves the approved rows for Ask |
| Email worker | Sends the waiting notices |

A worker that is waiting for work reports a sign of life about once a minute. A busy one can't, so the job it holds counts instead.

| Status | Meaning |
|---|---|
| Running | It is working on a job now |
| Idle | It reported in the last 3 minutes and waits for work |
| Offline | It reported before, but not in the last 3 minutes. It may simply be switched off |
| Unknown | No worker of that name has ever reported to this database |
| Unavailable | The page couldn't read the status, for example because the API didn't answer |

None of them says why a worker isn't there.

**What to expect on the live site:** no worker is hosted, so Unknown or Offline is normal, and a finished batch or an email waits. The workers that [`scripts/workers.sh`](development.md#5-run-the-workers-on-your-computer) starts use a test database of their own, so they never appear on the live site. See them with `./scripts/workers.sh status`. A worker that the owner [allows for one live batch](development.md#workers-and-the-live-data) shows as Running while it holds that batch. It sends no sign of life, so the status goes back afterwards.

## Emails

| Status | Meaning |
|---|---|
| Queued | Saved, and waiting for the email worker. Nothing has been tried yet |
| Sending | The email worker holds it now |
| Will try again | An attempt failed or was cut off. The next one is due after a pause of 1, 5, 30, then 120 minutes, once the worker runs |
| Sent | **The mail server accepted the email.** Gmail doesn't report delivery, so Verity never says "delivered" |
| Failed | All five attempts were used. Verity doesn't try again by itself |

<img src="assets/verity-emails.webp" width="100%" alt="The Emails page with three queued emails, a search box and filters. The address is shortened.">

*Three emails that wait, because no email worker is running.*

### What an email says

Each has whose turn it is, what happened, the facts, what to do next and one button, as HTML and as plain text. The words are in `worker/verity_worker/emails.py`, which can't send anything. The button needs the website's address in `FRONTEND_ORIGIN`; without it the email has no link. An email is written when it is sent, from the facts saved with it, so one that is still queued gets the current design.

| Email | Sent today? |
|---|---|
| File received, preparation result, loading result | Yes, when the email worker runs |
| Questions waiting, first approval, second approval, batch reopened, batch on hold | **No.** They are written and tested, but the database doesn't queue them. That needs a migration and a decision |

**Tried for real:** on 26 December 2026, test emails with invented facts and "[TEST]" in the subject were sent to the project's own address, straight from this repository and outside the queue. The mail server accepted them. That checks the design and the mail account. It doesn't check a running email worker, and it changed none of the waiting emails.

### Sending an email again

The API decides, and the website only shows the answer:

- Only an email that failed five times can go back in the queue. It then gets five more attempts.
- An email that was sent can't be sent again, because the mail server already has it.
- An email that the mail server refused for good can't either, because the same email would be refused again.
- An email that is queued, being sent or due for another attempt is still on its way, so there is nothing to press.
- Two presses at once queue it once.
- It goes out only when the email worker runs. Queueing sends nothing by itself.

## Questions and approvals

For a batch prepared with the [two approvals](learn/phase-4-output-approval.md), Activity shows separately when a result was cleaned, when it waits for you, what you decided, and when the final checks ran. Older batches don't have these entries.

## Who sees what

Each person sees only their own batches, emails and history. The database enforces that too. Addresses are shortened, such as `o•••@example.com`, unless the address is the reader's own. The text of an email, a worker's computer name and raw error messages are never sent to the browser.

## Not here yet

- **AI activity.** Nothing calls an AI model while preparing data, so none is shown. When that changes, a call can be one more type of entry: provider, model, kind of task, start, end, result, and whether another model took over. Never store the prompt, the reply, rows, personal details or keys.
- Attempts made before 25 December 2026. They are in the count, but not one by one.
- Each attempt to load. Only the start and the end are recorded.

## Going back

Return the website to its earlier version first, then the API. The two [migrations](learn/technical/database.md#migrations) stay: they only added things, and the earlier API works with them.
