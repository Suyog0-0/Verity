# Activity and emails

The Activity pages show what the workers, Verity and you did. **They aren't on the live site yet.**

| Page | Shows |
|---|---|
| `/activity` | The three workers, batches that aren't finished, email counts, and everything that happened, with filters |
| `/activity/batches/{id}` | Where one batch is, each stage, its emails and its history. The batch page links here |
| `/activity/emails` | All emails, with search, filters, order and pages |
| `/activity/emails/{id}` | One email, each attempt, and sending it again if that can work |

## Where it comes from

Nothing is written just for these pages, except attempts to send an email. Everything else is read from the records the work itself depends on, so the two can't disagree.

| Shown | Read from |
|---|---|
| Batch created, finished, reopened. Files accepted or rejected | `app.batches`, `app.events`, `app.uploads` |
| Preparation and its stages | `app.runs`, `app.run_steps` |
| Decisions | `app.reviews` |
| Loading | `app.loads` |
| Emails | `app.email_outbox` |
| Each attempt to send | `app.email_attempts`, written by a database trigger in the same transaction that changes the email |
| Workers | `app.workers`, and jobs that a worker is holding now |

The pages ask again every 5 seconds while something is running and every 30 seconds otherwise, and only while someone is looking at them. A refresh, a restart of the API or a missed database notification loses nothing, because the next question reads the same records.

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
| Offline | The worker isn't connected now. It may simply be switched off |
| Unknown | No worker of that name has ever reported to this database |
| Sent | **The mail server accepted the email.** Gmail doesn't report delivery, so Verity never says "delivered" |

There are no percentages, because nothing measures them. The pages show the stage, how long it has taken and the worker's last sign of life.

## Sending an email again

The API decides, and the website only shows the answer:

- Only an email that failed five times can go back in the queue. It then gets five more attempts.
- An email that was sent can't be sent again. Neither can one whose address was refused for good.
- Two presses at once queue it once.
- It goes out only when the email worker runs. Queueing sends nothing by itself.

## Who sees what

Each person sees only their own batches, emails and history. The database enforces that too. Addresses are shortened, such as `o•••@example.com`, unless the address is the reader's own. The text of an email, a worker's computer name and raw error messages are never sent to the browser.

## Not here yet

- **Two approvals**, one before cleaning and one before the final checks. The batch page names them as planned.
- **AI activity.** Nothing calls an AI model while preparing data, so none is shown. When that changes, a call can be one more type of entry: provider, model, kind of task, start, end, result, and whether another model took over. Never store the prompt, the reply, rows, personal details or keys.
- Attempts made before this version. They are in the count, but not one by one.
- Each attempt to load. Only the start and the end are recorded.

## Putting it live

Each step needs the one before it:

1. Back up the database. Apply `20261223200000_worker_status.sql`, then `20261225120000_activity.sql`. Both only add things, and the present API keeps working.
2. Release the API.
3. Release the website.

To go back, do it in the opposite order. The two database files can stay.
