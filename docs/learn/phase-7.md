# Phase 7: Deployment and finishing touches

> **In simple words:** We put Verity on the internet, made it easier to use, faster and safer, and wrote its guides. The workers that clean, load and send emails run on our own computer with test data, because we chose not to pay for hosting.

| | |
|---|---|
| **Status** | Completed on 26 December 2026: everything the brief asked for in this phase is done. The website and API are live. The workers are finished and run on a computer with test data. Hosting them is on hold by choice |
| **Built** | 22 and 23 December 2026, from commit `280fd03` on, side by side with [Phase 6](phase-6.md) |
| **Workers** | [On your own computer, at no cost](#the-workers-on-your-own-computer) |

## Goals and requirements

**Goals**

- Put Verity online at no cost.
- Make the prepare, load and email workers easy to run and safe to leave alone.
- Give it a design of its own that a person understands without training.
- Find and close security gaps, and shorten waiting times.
- Finish the README, the guides and the project documentation.

**Requirements**

- No extra hosting, paid or free, for the workers.
- The workers on a computer must not touch the live data.
- No secret in the repository, a log or the browser.
- Every release needs the owner's approval. A push deploys no new code.
- Progress on screen must be real, never a timed animation.
- Usable with a keyboard, on a phone and with reduced motion.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | Website and API on separate free hosts. One Supabase project for development and the live site. The workers run in Docker on the owner's computer, apart from the live project |
| APIs and integrations | Vercel and Render. [`POST /api/ask/stream`](technical/api.md#ask) for live progress |
| Database changes | One table and two functions that show whether the workers are alive. In the live database since 25 December 2026, and shown on the [Activity page](../activity.md#workers) |

The [deployment guide](../deployment.md) has a diagram of the hosts and the steps for a release.

## The workers on your own computer

**Why they are needed.** Cleaning takes a minute or more and needs a sandbox, loading must never stop halfway, and an email can fail and need another try. None of that fits into a web request, so three programs do it in the background.

| Worker | What it does | Starts when |
|---|---|---|
| Prepare | Cleans and checks a copy of a finished batch | Someone finishes a batch |
| Load | Saves the clean rows of an approved batch | An approver approves |
| Email | Sends the waiting notices | A notice is queued |

**Why there is no hosting.** A server would cost money every month, and the owner decided on 23 December 2026 to spend nothing for now. The [plan for a server](../deployment.md#workers) is kept, and is only used if the owner asks for it.

### Where it stands

| | State |
|---|---|
| The three workers | Completed |
| Running them on a computer | Completed. Checked on a MacBook Air M2 with 16 GB on 23 December 2026 |
| Docker Desktop on macOS | Verified, including the sandbox, stopping and cleaning up |
| Hosting them | On hold, by choice |
| Working on the live data | **Only by hand, for one batch, with the owner's approval each time.** `scripts/workers.sh` never touches it |
| Proof from the live system | The prepare worker cleaned several batches and the load worker loaded one, the last on [25 December 2026](../release-phases-3-5.md#the-live-test). One email was sent through the queue. No worker has run unattended |

### How it works

[Run the workers on your computer](../development.md#5-run-the-workers-on-your-computer) has every command, the memory they need and a diagram.

| Question | Answer |
|---|---|
| How do they start? | Only with `./scripts/workers.sh start`. Not with macOS or Docker Desktop |
| What do they work on? | A test database, test storage and a mailbox that sends nothing, all in Docker |
| What protects the live data? | Three things. The script uses fixed test addresses. The workers' network has no way out. And every worker refuses an address that isn't on the computer, unless one command allows it |
| How do they find work? | The jobs stay in PostgreSQL, which wakes the worker. It also looks once a minute. [How a worker takes a job](technical/workflows.md#how-a-worker-takes-a-job) |
| What if something fails? | Passing problems are tried again with growing pauses, three times for a batch and five for an email. Others end at once with a reason |
| What if a worker stops? | If it is asked to stop, it puts its job back. If it is killed, Docker starts it again, and the job is taken again once its claim runs out, within 20 minutes. Nothing is loaded twice |
| How do we know they are alive? | Each reports to the test database every minute. `./scripts/workers.sh status` shows that, the queue, the current job and recent problems |

### What had to change

The jobs, claims and tries from Phases 3 to 5 were already safe, so they stayed as they were. These gaps mattered only for a worker that nobody watches:

| Gap | Now |
|---|---|
| Stopping a worker left its sandbox running and its batch blocked for up to 20 minutes | It cleans up and puts the batch back within seconds |
| A killed worker left copies of the files on the disk | They are removed at the next start |
| A lost wake-up call could leave a job waiting without end | It is found within a minute |
| Nobody could see whether a worker was alive or what was waiting | A sign of life and one status command |
| A worker started by hand read the live address from `.env` and would have begun with everything that waits there | It refuses, unless that one command allows it |
| On Linux, the worker couldn't delete the folders the sandbox wrote | Both run as the same user |
| Loading kept a whole file's rows in memory | Rows are read one by one. A 50 MB file needs about 400 MB |

## How it was built

| Work | What changed | Commits |
|---|---|---|
| Hosting | Website on Vercel, API in a container on Render. The API answers only the website's own address | `280fd03`, `738af54` |
| Design | First the app was redrawn as an audited page. Then came the tally, where every mark stands for rows. In the current design, each page's colour shows whose turn it is | `7e4d3ce`, `c65a6f9`, `8de0e3a` |
| Security review | Closed gaps in the SQL checker, limited the size of answers and CSV rows, added a full content security policy | `58b51ab` |
| Speed | Faster file reading, reviews opened with fewer waits, API compiled ahead of time, files kept in the browser | `0da07c0` |
| Reliability | Fewer database connections for each copy of the API, so two copies fit during a release | `22355bb` |
| First impression | A loading screen that works before any script, and one logo everywhere | `d989853`, `e624afd` |
| Ask | Real progress step by step, new charts, one number format for sentence, chart and table | `17f8951`, `acad089`, `d00a6e2` |
| Workers | One shared loop, a clean stop, a sign of life, the image and the Compose file | `c775490` |
| Workers on a computer | One script, a closed test setup and a guard for the live data | The commit that adds `scripts/workers.sh` |
| Last clean-up | The Ask page loads its chart code only after a question is asked, so opening it needs 131 KB of code instead of 311 KB. Two unused or barely used packages went, the worker image is 55 MB smaller, and the email worker refuses arguments it doesn't know | The commit that adds `docs/technical-debt.md` |
| Waiting | Pages open without asking the server first, the last list is shown at once, buttons say what they do, Ask names what is going on, and a failed check no longer ends the updates. See [every waiting state](../loading.md) | The commit that adds `docs/loading.md` |
| Batches on hold | A parked batch can't be finished, prepared or loaded: see [Batches on hold](../batch-holds.md) | `12ee7ca` |
| Clearer pages | The eight steps of a batch, one dialog for every decision, and compared rows that are kept, so a page turns without reading three files again. Any page can be opened by its number. Live since 26 December 2026 | `277c52b`, `ed705b5`, `d119be1` |
| Emails | A new look and a link to the batch. Used only when the Email worker runs | `37b40c0` |
| Automatic tests | GitHub runs every test after each push | `e1b1ead` |
| Several files and a question | The prepare worker crashed on such a batch, because it cleaned claims before policies. It now always cleans parent files first | `52c058e` |
| Documentation | README for users, developer guide, and this set of guides | `e4ca242`, `092c849`, and the closeout |

### Decisions worth knowing

| Decision | Why |
|---|---|
| The API sends progress, and the website never guesses it | A step that moves on a timer would be a lie |
| At most 5 and 2 database connections for each API copy | A release runs two copies, and the logins allow 15 and 5 |
| Keep the jobs in PostgreSQL, without a separate queue | Claims, tries and approval are already checked there, in one transaction |
| No worker starts by default | It would begin at once with whatever is waiting |
| Release the API before the website | The older website works with the newer API, but not the other way round |
| The reasons behind the design are written down | See the [design notes](../design.md) |

### What the original brief asked for

| Asked for | Result |
|---|---|
| Design polish and error handling | Done |
| Final README with screenshots | Done |
| A demo script | Done on 24 December 2026: a [five-minute tour](../demo.md) |
| Running the workers without a person | On a computer with test data. Hosting is on hold, so nothing works on live batches by itself |
| Dark mode | Not built. The current design uses fields of colour with one meaning each |

## Testing and validation

- The automated tests of all parts were extended with each change. The latest results are in the [verification record](phase-summary.md#verification-record).
- Since 26 December 2026, [GitHub runs them all](../development.md#testing) after every merge. It only tests: it deploys nothing, and it isn't a host for the workers.
- The workers have tests for waking up, stopping in the middle of each kind of job, being killed, and all three carrying one batch from finished to loaded with five connections open.
- `./scripts/workers.sh try` sends a made-up batch through the real containers. It checks the cleaned counts, that nothing loads before approval, that every row is loaded once, and that each email arrives once in the test mailbox.
- On the MacBook, a killed prepare worker was started again by Docker and finished its batch on the second try. The test moved the 20-minute wait forward by hand. A stop in the middle of a job took about two seconds, and the other two workers carried on. All three came back after the database cut them off.
- From inside each worker, the live database's host, Gmail and the internet couldn't be reached.
- After a stop, no container and no network was left, and the test data was still there at the next start.
- The waiting states were photographed twice while they were improved, and checked at eight widths, by keyboard and with reduced motion. It has been on the live site since the evening of 23 December 2026 (`16e96e8`). Renewing a session, the list, a loaded batch with its rows and the Ask page were looked at there, without asking a question.
- After the release on 23 December 2026, sign-in, batches, review and Ask were checked on the live site. One question met an overloaded model, and the next model answered it.
- The live site and API answered again during this closeout, and the API refused requests without a token.

## Outcome

Verity can be opened by anyone with an account, at [verity-suyog.vercel.app](https://verity-suyog.vercel.app). Uploading, finishing, reviewing, approving and asking work there. The workers are finished and run on a computer with test data. Batches on the live site are prepared and loaded only when the owner runs a worker for them.

## Known limitations

- No worker watches the live site, so a batch finished there waits. That is a choice, not a fault.
- The workers run only while the computer is awake and Docker Desktop is open.
- Prepare asks no model. A batch with unknown spellings waits until a person [answers its questions](phase-3-approvals.md).
- All three workers share one database login, so each could call the others' functions.
- The API sleeps after 15 minutes without visitors, and the next request waits about a minute.
- Development and the live site share one database.
- Going back to an earlier release has never been practised.
- A failed test on GitHub shows beside the commit, but doesn't block a push.

## Related

[Phase summary](phase-summary.md) · [Deployment guide](../deployment.md) · [Design notes](../design.md) · [Technical debt](../technical-debt.md) · [User manual](user-manual/README.md) · Previous: [Phase 6](phase-6.md)
