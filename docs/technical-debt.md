# Technical debt

What we know could be better in the code and its setup, and when it is worth doing. Nothing here loses data or gives a wrong number, and nothing here blocks closing the project. Limits of the product itself are in the [phase summary](learn/phase-summary.md#verification-record).

| What | Where | Severity | What it causes | Affects people now? | What to do |
|---|---|---|---|---|---|
| Development and the live site share one database | `.env` | Medium | A mistake during development could change live records | No | Create a second free Supabase project for development |
| Nothing runs the tests by itself | `.github/workflows/` is empty | Medium | A broken change is noticed only when someone runs the tests | No | Add one GitHub workflow that runs the commands from the [developer guide](development.md#testing) |
| Going back to an earlier release was never practised | [Deployment guide](deployment.md) | Medium | A bad release could take longer to undo | No | Practise it once, before the next release |
| The prepare worker controls Docker on its computer | `worker/compose.yaml` | Medium | Someone who took over that worker could control the computer | No, it runs only when started, and locally without a network | Give it its own computer or a rootless Docker before hosting it |
| The three workers share one database login | `worker_api` functions | Low | Each worker could call the others' functions | No | One login for each worker |
| An email can arrive twice | `worker/verity_worker/notify.py` | Low | If the worker dies after Gmail accepts an email and before that is saved, it is sent again. Both copies have the same message ID | No | Gmail's SMTP can't rule this out. A mail service that accepts a key for each email could |
| The activity list reads all of a person's records before it shows the newest | `ActivityService.cs` | Low | 0.1 seconds with 34,000 records, and more as they grow | No, the live site has a small part of that | Limit each kind of record before they are put together |
| An email that was refused for good is still tried five times | `worker_api.finish_outbox` | Low | Four attempts that can't work. The website then offers no sixth | No | Let the worker say that a refusal is final |
| Every page of a review reads the whole dataset again | `ReviewService.cs` | Low | Slower pages for files near the 50 MB limit | No, the largest file so far is far smaller | Keep an index for each run |
| The limit of 20 questions a minute is counted inside one API process | `AskEndpoints.cs` | Low | With more copies of the API, the limit would be higher | No, there is one copy | Count in the database |
| The highest cost of an Ask query is a fixed number | `AskDb.cs` | Low | With about ten times more data, sensible questions could be refused | No | Raise the number when the data grows |
| The batch list moves down when it arrives on the first visit, if more or fewer than two batches need attention | `batches-page.html` | Low | A layout shift of 0.14 on a slow phone, where 0.1 is good. Later visits know the number from last time, and measure 0.01 | Once per browser | Leave it, or let the API answer with the number first |
| The Prettier settings aren't followed | `frontend/.prettierrc` | Low | Formatting the code would change 45 files | No | Format everything in a commit of its own, or remove Prettier |
| Two comments or limits don't match what happens | [Listed here](learn/phase-summary.md#final-outcome) | Low | Only confusing for developers | No | Leave them until that code changes anyway |
