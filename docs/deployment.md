# Deployment

This is how [V2](versions.md), the live version, is hosted. [V3](v3/roadmap.md) is in development, and nothing is released from its branch.

| Part | Where | Address |
|---|---|---|
| Website (Angular, static files) | Vercel Hobby, project `verity-suyog` | https://verity-suyog.vercel.app |
| API (.NET 10, in a container) | Render Free, Frankfurt, service `verity-api-suyog` | https://verity-api-suyog.onrender.com |
| Database, sign-in, file storage | The existing Supabase project | Not copied or replaced |
| Python workers | **Not hosted, by choice** | On your own computer, [with test data](development.md#5-run-the-workers-on-your-computer). [Hosting is on hold](#workers) |

```mermaid
flowchart LR
    subgraph local["Your computer"]
        R["Repository"]
        K["Workers"]
        T[("Test database,<br/>storage and mailbox")]
    end
    B(["Browser"])
    V["Vercel<br/>website files"]
    N["Render<br/>API in a container"]
    H["GitHub"]
    subgraph supa["Supabase"]
        AU["Auth"]
        PG[("PostgreSQL")]
        ST[("Private storage")]
    end

    R -->|"git push"| H
    H -->|"Manual Deploy"| N
    R -->|"vercel deploy"| V
    B -->|"pages"| V
    B -->|"/api with a token"| N
    B -->|"sign-in"| AU
    B -->|"uploads with a signed link"| ST
    N --> PG
    N --> ST
    K <--> T
```

*Where each part runs, and how a new version gets there. The workers use test data and have no link to the live project. This page is about operating the hosts. The [architecture](learn/technical/architecture.md) explains what each part does.*

## Releasing a new version

Every release needs the owner's approval. Pushing code to GitHub doesn't deploy it.

1. Run the [tests](development.md#testing), and start from a clean checkout, because the website is built from the files on your computer.
2. Release V2 only from `main`. The `v3-dev` branch holds migrations that [must not reach the live database](v3/roadmap.md#rules-for-every-milestone) yet. If there is a new [migration](#database-migrations), back up the database and apply it first. Migrations so far only add things, so the running version keeps working.
3. Deploy the [API](#api) in Render, then open `/health`.
4. Deploy the [website](#website) with Vercel, then the [workers](#new-version-stopping-and-going-back) once they are hosted.
5. Sign in, open a batch and look at some rows. That checks sign-in, the database and the storage. Ask one question if Ask changed.

To go back, return the website to its earlier version first, then the API. This has never been practised.

### Database migrations

A push doesn't apply a migration. For each new one:

1. Back up the database with `pg_dump`. Supabase's free plan keeps no backups. The dump doesn't hold the uploaded files, which are in the storage.
2. Restore the backup into a temporary local database, and apply the migration there first.
3. See what is waiting. This changes nothing:

   ```bash
   npx supabase db push --remote --dry-run
   ```

4. Apply it, then compare the list with the files:

   ```bash
   npx supabase db push --remote
   ```

   ```bash
   npx supabase migration list --remote
   ```

5. Release the API, then the website.

The [database guide](learn/technical/database.md#migrations) lists all migrations and what they add. All 12 are applied. Numbers 9 to 11 came with the [release of phases 3 to 5](release-phases-3-5.md) on 25 December 2026, and the twelfth with [batches on hold](batch-holds.md) on 26 December 2026.

**Live now:** the API is at `d31f9a1` since 28 December 2026, which makes Ask [decline forecasts](learn/technical/ask.md#forecasts). The website is at `d5864fb` since 26 December, which adds the [page box](learn/user-manual/reviewing-a-batch.md) under **Before and after** (`d119be1`) and shows the right batch after a jump in the browser history. Each release changed only one of the two. Neither needed a migration. The versions before them were `8d4086d` for the API, and `8d4086d` and then `d119be1` for the website.

**Finished, but not in use:** the new [emails](activity.md#what-an-email-says) (`37b40c0`), and the fix for a crash in the prepare worker with several files and a question (`52c058e`). They are part of the workers, which nobody hosts, so they count from the next time someone runs one from this repository. Other commits on `main` after `d5864fb` hold documentation only.

About the release of phases 3 to 5, in short:

- The order was the three migrations, API, then website. The new prepare worker needs the new functions. An older one can still measure a batch after the migrations, but its results are refused.
- Batches that are ready for review, approved or loaded don't change. A batch that hasn't been cleaned gets the questions, the plan and the [approval of the result](learn/phase-4-output-approval.md) first.
- To go back, return the website, then the API, and leave the migrations. They only add things. Batches that wait for an answer or an approval stay as they are, but the older website can't show that, so finish them first or revise them afterwards.

## Website

- **Build:** `npm run build` in `frontend/`, which writes `dist/frontend/browser`.
- **API address:** `API_ORIGIN` in the production section of `frontend/angular.json`. It's part of the build, not a Vercel variable. In development it's empty, and the dev server passes `/api` on.
- **Vercel variables:** none. The API gives the browser Supabase's address and its public key.
- **Settings:** `frontend/vercel.json` sends every page address to `index.html`, so refreshing any page works, and stops other sites from showing Verity in a frame. Browsers keep scripts, styles and fonts for a week: their names change with their content, so a new version is still picked up at once.

Deploy a new version from `frontend/`:

```bash
vercel build --prod && vercel deploy --prebuilt --prod
```

Vercel isn't connected to GitHub, so a push doesn't deploy. `vercel link` connects it by itself; undo that with `vercel git disconnect`.

The API goes first because the website that shows Ask's progress needs `POST /api/ask/stream`; the older website keeps working with the newer API, because `POST /api/ask` is unchanged.

## API

- **Build and start:** `backend/Dockerfile`, which runs `dotnet publish` and then `dotnet Verity.Api.dll` on port 10000. The code is compiled to machine code during the build (ReadyToRun), so the first requests after a cold start have less to wait for.
- **Settings:** `render.yaml`. A push with only code changes doesn't deploy: press **Manual Deploy** on the service in Render. A pushed change to `render.yaml` itself is applied straight away, because the Blueprint (`verity-production`) has Auto Sync on.
- **Health check:** `/health`. It only says that the API is running. It doesn't check the database. To check that too, sign in and open a batch: the batch list needs the database, and a file's rows need the private storage.

| Variable | Set in |
|---|---|
| `FRONTEND_ORIGIN`, `SUPABASE_URL`, `SUPABASE_S3_ENDPOINT`, `SUPABASE_S3_REGION` | `render.yaml` |
| `SUPABASE_PUBLISHABLE_KEY`, `VERITY_API_DB`, `SUPABASE_S3_ACCESS_KEY_ID`, `SUPABASE_S3_SECRET_ACCESS_KEY`, `NOTIFY_EMAIL_TO` | The Render dashboard |
| `VERITY_READER_DB` (for Ask) | The Render dashboard |

- In `VERITY_API_DB`, the certificate path must be `/app/prod-ca-2021.crt`. If `/health` works but every batch request gives a 500, and the log says "Format of the initialization string", the value was pasted wrongly: clear the box and paste it again.
- The storage key pair is Render's own, so it can be withdrawn without affecting development. The database login is the same limited `verity_api` login that development uses.
- Each running copy of the API opens at most 5 connections as `verity_api` (limit 15) and 2 as `verity_reader` (limit 5). A deploy runs two copies for a minute or so, so don't raise either number without counting both. The code sets them, not the connection string.
- Only the exact address in `FRONTEND_ORIGIN` may call the API from another site. If the website moves, change it there. If the API moves, change `API_ORIGIN` and deploy the website again.

### Settings for Ask

| Variable | What it's for | What it must hold |
|---|---|---|
| `VERITY_READER_DB` | The login that runs the checked queries. It can only read three views | The value `scripts/provision_db_roles.py` wrote to `.env`, with the certificate path changed to `/app/prod-ca-2021.crt` |

- Treat it as a password: type it into Render only, never into a file in this repository, a log or a chat. Whoever holds the reader login can choose whose data it reads.
- To replace the reader login, run the script again and paste the new value into Render.
- `GEMINI_API_KEY` and `MODEL_CHAIN` do nothing any more. The API stopped reading them on 25 December 2026, because [Ask works without an AI model](learn/technical/ask.md). They were removed from Render.
- Saving a setting in Render can redeploy the API by itself, so check the service's **Events** page before pressing **Manual Deploy**.

## Workers

> **On hold since 23 December 2026.** The owner decided against any extra hosting for now, paid or free. The workers run [on your own computer](development.md#5-run-the-workers-on-your-computer), which costs nothing. No server exists. The live database has the workers' migrations, because the [Activity pages](activity.md) read from them, but no worker is connected to it.
>
> The rest of this section is the finished plan for a server, kept for the day the owner asks for it. **Don't follow it before that.**

Three programs do the background work: **prepare** cleans finished batches, **load** saves approved ones, and **email** sends the waiting notices. They run as three containers from one image, on one small Linux server.

```mermaid
flowchart LR
    PG[("PostgreSQL<br/>jobs")]
    subgraph server["One small Linux server"]
        N["email"]
        L["load"]
        P["prepare"]
        X["Sandbox containers<br/>no network, 2 GB each"]
    end
    PG <--> N
    PG <--> L
    PG <--> P
    N --> M["Gmail"]
    L --> ST[("Private storage")]
    P --> ST
    P -->|"starts"| X
```

*The worker server as planned, not built. It only makes outgoing connections, and nothing on the internet needs to reach it. Each worker can also ping a monitor, which warns you when the pings stop.*

### Why a server and not Render

The prepare worker starts a new locked-down Docker container for each step. That keeps cleaning away from the network and from every password. A Render service is itself a container and can't start others, so the sandbox would have to go. A small server runs it unchanged.

Prices were read from the providers' own pages on 23 December 2026, without tax.

| Option | Reliability | Work to run it | Cost a month |
|---|---|---|---|
| **OVHcloud VPS-1**, 2 vCores, 4 GB, 40 GB (best fit) | Always on, sandbox unchanged | One server to update | **€4.49**, or €3.81 when a year is paid ahead |
| Hetzner CX23 or CAX11, 4 GB | The same | The same | Marked "not available" that day |
| Render, one worker with 2 GB | Always on, but without the sandbox | Least | $25 |
| Render, prepare with 2 GB, load and email with 512 MB each | The same, and failures stay apart | Least | $39 |
| Oracle Always Free, 2 cores, 12 GB | Oracle may take back a server that is mostly idle, as this one would be | One server to update | $0 |
| GitHub Actions on a schedule | Starts late at busy times, and public logs | Little | $0 |

Separate containers on one server give what separate services would: one worker can crash, restart or be switched off without the others. Separate servers would only add cost.

### Set up the server once

Choose Debian or Ubuntu and [install Docker](https://docs.docker.com/engine/install/). Allow only SSH in the firewall, sign in with a key, and turn on automatic security updates. Use the server for nothing else: the prepare worker may control Docker, which amounts to controlling the server.

```bash
sudo install -d -o 10001 -g 10001 -m 700 /var/lib/verity-work
```

```bash
git clone https://github.com/Suyog0-0/Verity.git && cd Verity/worker
```

Create the settings file, `worker/.env`, so that only you can read it. Put each value in single quotes.

```bash
(umask 077 && touch .env) && nano .env
```

| Variable | Used by | Value |
|---|---|---|
| `COMPOSE_PROFILES` | Docker | Which workers may run. **Leave it out at first**: then nothing starts |
| `DOCKER_GID` | Docker | The number that `getent group docker` shows |
| `VERITY_WORKER_DB` | All | The value from your own `.env`, with the certificate path changed to `/app/prod-ca-2021.crt` |
| `SUPABASE_S3_ENDPOINT`, `SUPABASE_S3_REGION` | prepare, load | As in `render.yaml` |
| `SUPABASE_S3_ACCESS_KEY_ID`, `SUPABASE_S3_SECRET_ACCESS_KEY` | prepare, load | A new key pair for this server, so it can be withdrawn alone |
| `SMTP_HOST`, `SMTP_PORT`, `SMTP_USER`, `SMTP_APP_PASSWORD` | email | As in your own `.env` |
| `FRONTEND_ORIGIN` | email, optional | The website's address, for the button in an email |
| `WORKER_ALLOW_HOSTED` | All | `yes`. Without it, a worker refuses the live database, storage and mail server |
| `WORKER_PING_URL` | All, optional | The monitor's address, see [below](#is-it-working) |

Each container receives only the settings in its own rows. Build the two images:

```bash
docker compose build sandbox prepare
```

### Switch the workers on

> [!WARNING]
> A worker starts with everything that is already waiting. On 23 December 2026 that was **17 emails**, **one approved batch** that would be loaded for good, and **one finished batch** that would be prepared. Decide about each of them first.

1. Back up the database. The migrations the workers need are already applied.
2. Look at the queue. This changes nothing:

   ```bash
   docker compose run --rm prepare python -m verity_worker.status
   ```

3. Decide about the waiting work. A batch that shouldn't go on can be revised in the app. Old emails can only be stopped in the database.
4. Add `COMPOSE_PROFILES=prepare` to `worker/.env` and start it:

   ```bash
   docker compose up -d
   ```

5. Finish a small test batch and wait for **Awaiting review**. Then change the line to `prepare,load`, start again, approve the test batch and check that it loads. Add `email` last.
6. Restart the server once, and check that the workers come back without help.

### Is it working

The [Activity page](activity.md#workers) shows whether each worker is there. `verity_worker.status` (step 2) shows for each worker when it was last seen and how many jobs wait, are being worked on, were done or failed. It ends with an error if a worker has been silent for five minutes.

| Look at | It tells you |
|---|---|
| `docker compose ps` | Whether the containers run, and since when |
| `docker compose logs --since 1h prepare` | Each job by its id, its steps and the kind of any error. Never rows, addresses or passwords |
| The monitor | That a worker, the database connection or the whole server is gone |
| Verity's own emails | That a batch couldn't be prepared or loaded |

The status command only helps someone who looks. For a warning, make three checks named `verity-prepare`, `verity-load` and `verity-email` at a monitor that waits for pings, such as [Healthchecks.io](https://healthchecks.io), whose free plan is enough. Set `WORKER_PING_URL` to `https://hc-ping.com/` and your ping key. Allow 60 minutes of silence for `verity-prepare`, because it doesn't ping in the middle of a batch, and 15 for the others.

### New version, stopping and going back

Update from the `worker` folder. A worker that is stopped finishes its email, or puts its batch back in the queue, where it waits a minute.

```bash
git pull && docker compose build sandbox prepare && docker compose up -d
```

To stop everything at once:

```bash
docker compose --profile "*" stop
```

To go back, check out the earlier commit, build and start again. The migrations must stay: the Activity pages use them. After stopping the workers, Verity is as it is today, and any worker can be [started for one batch](development.md#workers-and-the-live-data). Data that was already loaded or emails that were already sent stay.

### Database connections

The workers' login allows 5 connections. Each worker holds one all the time, the status command needs a fourth for a moment, and one is left for a worker started by hand. The API's logins have their own limits, so the workers can't take its connections. The whole database allows 60.

## Known limits

- Render's free plan sleeps after 15 minutes without visitors. The next request waits about a minute.
- All free services in one Render workspace share 750 running hours a month.
- After a new website version, a tab still open on the old one may ask for a script that's gone. Verity then loads the page again from the server, and it opens. Tabs opened before 23 December 2026, 22:00 in Nepal, need a refresh once.
- At its first database connection the log says `libgssapi_krb5.so.2` is missing. That's harmless: it's for Kerberos sign-in, which Verity doesn't use.
- There is one Supabase project, so development and the live site work on the same data.
