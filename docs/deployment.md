# Deployment

| Part | Where | Address |
|---|---|---|
| Website (Angular, static files) | Vercel Hobby, project `verity-suyog` | https://verity-suyog.vercel.app |
| API (.NET 10, in a container) | Render Free, Frankfurt, service `verity-api-suyog` | https://verity-api-suyog.onrender.com |
| Database, sign-in, file storage | The existing Supabase project | Not copied or replaced |
| Python workers | **Not hosted** | Run by hand on your own computer |

```mermaid
flowchart LR
    subgraph local["Your computer"]
        R["Repository"]
        K["Workers<br/>started by hand"]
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
    G["Gemini"]

    R -->|"git push"| H
    H -->|"Manual Deploy"| N
    R -->|"vercel deploy"| V
    B -->|"pages"| V
    B -->|"/api with a token"| N
    B -->|"sign-in"| AU
    B -->|"uploads with a signed link"| ST
    N --> PG
    N --> ST
    N --> G
    K --> PG
    K --> ST
```

*Where each part runs, and how a new version gets there. This page is about operating the hosts. The [architecture](learn/technical/architecture.md) explains what each part does.*

## Releasing a new version

Every release needs the owner's approval. Pushing code to GitHub doesn't deploy it.

1. Run the [tests](development.md#testing), and start from a clean checkout, because the website is built from the files on your computer.
2. If there is a new migration, back up the database and apply it first. Migrations so far only add things, so the running version keeps working.
3. Deploy the [API](#api) in Render, then open `/health`.
4. Deploy the [website](#website) with Vercel.
5. Sign in, open a batch and look at some rows. That checks sign-in, the database and the storage. Ask one question if Ask changed.

To go back, return the website to its earlier version first, then the API. This has never been practised.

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
| `VERITY_READER_DB`, `GEMINI_API_KEY`, `MODEL_CHAIN` (all for Ask) | The Render dashboard |

- In `VERITY_API_DB`, the certificate path must be `/app/prod-ca-2021.crt`. If `/health` works but every batch request gives a 500, and the log says "Format of the initialization string", the value was pasted wrongly: clear the box and paste it again.
- The storage key pair is Render's own, so it can be withdrawn without affecting development. The database login is the same limited `verity_api` login that development uses.
- Each running copy of the API opens at most 5 connections as `verity_api` (limit 15) and 2 as `verity_reader` (limit 5). A deploy runs two copies for a minute or so, so don't raise either number without counting both. The code sets them, not the connection string.
- Only the exact address in `FRONTEND_ORIGIN` may call the API from another site. If the website moves, change it there. If the API moves, change `API_ORIGIN` and deploy the website again.

### Settings for Ask

| Variable | What it's for | What it must hold |
|---|---|---|
| `VERITY_READER_DB` | The login that runs the checked queries. It can only read three views | The value `scripts/provision_db_roles.py` wrote to `.env`, with the certificate path changed to `/app/prod-ca-2021.crt` |
| `GEMINI_API_KEY` | Calls to Google's Gemini models | A key from a project without billing, so it can't cost anything |
| `MODEL_CHAIN` | The models to try, in order | `gemini-3.5-flash-lite,gemini-3.1-flash-lite,gemini-helium` |

- Treat the first two as passwords: type them into Render only, never into a file in this repository, a log or a chat. Whoever holds the reader login can choose whose data it reads.
- To replace the reader login, run the script again and paste the new value into Render. To replace the Gemini key, make a new one in Google AI Studio, paste it in, then delete the old one.
- This chain is only for the live API. The worker and `.env` keep their own. An `ollama:` entry, such as the local MiMo model, doesn't work here: nothing hosted runs Ollama. If all three Gemini models fail, the person is told that no model is available.
- Saving a setting in Render can redeploy the API by itself, so check the service's **Events** page before pressing **Manual Deploy**.

## Workers

Preparing files, loading approved results and sending emails need the Python workers, and none of them is hosted or scheduled. On the live site you can upload, finish a batch and approve a result, but the work then waits until someone runs the matching worker.

The plan is to run them on GitHub Actions later. That needs its own approval, its own secrets, and a decision about the local model, which GitHub's machines won't have.

## Known limits

- Render's free plan sleeps after 15 minutes without visitors. The next request waits about a minute.
- All free services in one Render workspace share 750 running hours a month.
- After a new website version, a tab still open on the old one may ask for a script that's gone. The site answers with a page instead of an error 404, so that link does nothing until the page is refreshed.
- At its first database connection the log says `libgssapi_krb5.so.2` is missing. That's harmless: it's for Kerberos sign-in, which Verity doesn't use.
- There is one Supabase project, so development and the live site work on the same data.
