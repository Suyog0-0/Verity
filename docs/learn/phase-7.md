# Phase 7: Deployment and finishing touches

> **In simple words:** We put Verity on the internet, made it easier to use, faster and safer, and wrote its guides. Cleaning, loading and emails still have to be started by hand.

| | |
|---|---|
| **Status** | Partially completed. The website and API are live. Hosting the workers, the top priority, is built and tested locally and waits for approval to go live |
| **Built** | 22 and 23 December 2026, from commit `280fd03` on, side by side with [Phase 6](phase-6.md) |
| **Priority** | [Run the three workers without a person](#priority-hosting-the-workers) |

## Goals and requirements

**Goals**

- Put Verity online at no cost.
- Run the prepare, load and email workers without a person.
- Give it a design of its own that a person understands without training.
- Find and close security gaps, and shorten waiting times.
- Finish the README, the guides and the project documentation.

**Requirements**

- No secret in the repository, a log or the browser.
- Every release needs the owner's approval. A push deploys no new code.
- Progress on screen must be real, never a timed animation.
- Usable with a keyboard, on a phone and with reduced motion.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | Website and API on separate free hosts. One Supabase project for development and the live site. The workers get one small server, because the sandbox needs Docker |
| APIs and integrations | Vercel and Render. [`POST /api/ask/stream`](technical/api.md#ask) for live progress |
| Database changes | One table and two functions that show whether the workers are alive. Not applied to the live database yet |

The [deployment guide](../deployment.md) has a diagram of the hosts and the steps for a release.

## Priority: hosting the workers

**Why they are needed.** Cleaning takes a minute or more and needs a sandbox, loading must never stop halfway, and an email can fail and need another try. None of that fits into a web request, so three programs do it in the background. As long as someone must start them, a finished batch just waits.

| Worker | What it does | Starts when |
|---|---|---|
| Prepare | Cleans and checks a copy of a finished batch | Someone finishes a batch |
| Load | Saves the clean rows of an approved batch | An approver approves |
| Email | Sends the waiting notices | A notice is queued |

### Where it stands

| | Prepare | Load | Email |
|---|---|---|---|
| Implemented | Yes | Yes | Yes |
| Tested locally | Yes | Yes | Yes, to a test inbox |
| Ready to deploy | Yes | Yes | Yes |
| Deployed | **No** | **No** | **No** |
| Verified in production | **No** | **No** | **No** |

Going live needs the owner's approval, because it starts a monthly cost and works on real records.

### How it works

| Question | Answer |
|---|---|
| Where will they run? | In three containers on one small Linux server, about €4.49 a month. [Why not Render](../deployment.md#why-a-server-and-not-render) |
| How do they start? | Docker starts them with the server and again after a crash. None starts until it is named in the settings |
| How do they find work? | The jobs stay in PostgreSQL, which wakes the worker. It also looks once a minute. [How a worker takes a job](technical/workflows.md#how-a-worker-takes-a-job) |
| What if something fails? | Passing problems are tried again with growing pauses, three times for a batch and five for an email. Others end at once with a reason |
| What if the server restarts? | A worker that is asked to stop puts its job back. If it is killed, its claim runs out within 20 minutes and the job is taken again. Nothing is loaded twice |
| How do we know they are alive? | Each reports to the database every minute, and can ping a monitor that sends a warning when the pings stop. [Is it working](../deployment.md#is-it-working) |

### What had to change

The jobs, claims and tries from Phases 3 to 5 were already safe, so they stayed as they were. These gaps mattered only for a worker that nobody watches:

| Gap | Now |
|---|---|
| Stopping a worker left its sandbox running and its batch blocked for up to 20 minutes | It cleans up and puts the batch back within seconds |
| A killed worker left copies of the files on the disk | They are removed at the next start |
| A lost wake-up call could leave a job waiting without end | It is found within a minute |
| Nobody could see whether a worker was alive or what was waiting | A sign of life and one status command |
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
| Worker hosting | One shared loop, a clean stop, a sign of life, the image and the Compose file | The commit that adds `worker/compose.yaml` |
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
| A demo script | Not done. There is none in the repository |
| Running the workers without a person | Built and tested, not live. A server replaced the brief's idea of GitHub Actions |
| Dark mode | Not built. The current design uses fields of colour with one meaning each |

## Testing and validation

- The automated tests of all parts were extended with each change. The latest results are in the [verification record](phase-summary.md#verification-record).
- The workers have tests for waking up, stopping in the middle of each kind of job, being killed, and all three carrying one batch from finished to loaded with five connections open.
- The real containers were rehearsed on a computer, with a temporary database, storage and inbox. One batch went from finished to loaded. A killed prepare worker was started again by Docker and finished the batch on its second try, a stop took about a second, and every worker reconnected after the database cut it off. Each email went out once.
- After the release on 23 December 2026, sign-in, batches, review and Ask were checked on the live site. One question met an overloaded model, and the next model answered it.
- The live site and API answered again during this closeout, and the API refused requests without a token.

## Outcome

Verity can be opened by anyone with an account, at [verity-suyog.vercel.app](https://verity-suyog.vercel.app). Uploading, finishing, reviewing, approving and asking work there. Preparing, loading and emails wait for a person to start them, until the workers' server is approved.

## Known limitations

- The workers aren't hosted yet. All that is missing is approval, a server and [switching them on](../deployment.md#switch-the-workers-on).
- All three workers share one database login, so each could call the others' functions.
- The API sleeps after 15 minutes without visitors, and the next request waits about a minute.
- Development and the live site share one database.
- No upload has been tested on the live site since the stricter content security policy, because that would write to the live data.
- Going back to an earlier release has never been practised.
- `.github/workflows/` is empty, so tests run only when someone starts them.

## Related

[Phase summary](phase-summary.md) · [Deployment guide](../deployment.md) · [Design notes](../design.md) · [User manual](user-manual/README.md) · Previous: [Phase 6](phase-6.md)
