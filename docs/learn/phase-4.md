# Phase 4: Data preparation

> **In simple words:** Verity makes a cleaned copy of the files and checks every row of it. Rows it can't fix safely are put aside with a reason, never thrown away.

| | |
|---|---|
| **Status** | Completed |
| **Built** | 22 December 2026, commit `a4af53b`, with one-batch runs in `733233d` and approved lists up to `f1d4af8` |

## Goals and requirements

**Goals**

- Clean a finished batch without anyone pressing a button in between.
- Account for every single row.
- Stop before anything is used, so that a person can decide.

**Requirements**

- The AI never sees rows and never writes the code that runs.
- The rules are fixed before cleaning starts.
- Cleaning runs without network or passwords.
- At most two repairs, then stop and explain.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | A fixed workflow in LangGraph. The model suggests meanings, and Verity's own code does the rest. Cleaning and checking run in separate containers |
| APIs and integrations | Gemini or Ollama, Docker, Supabase Storage. [`GET …/preparation`](technical/api.md#preparation-review-and-loading) |
| Database changes | Tables `runs` and `run_steps`, and the functions that let a worker claim a run |

## How it was built

In this phase Verity learned to clean a finished batch by itself. It measures the files, asks an AI model for ideas, turns the good ideas into fixed rules, runs those rules in a locked box, checks the result, and stores a cleaned copy. Then it stops. A person still has to approve the result, and that's Phase 5.

| Part | Where |
|---|---|
| The workflow | `worker/verity_worker/prepare/engine.py` |
| Rules, prompt and the frozen plan | `worker/verity_worker/prepare/plan.py` |
| Measuring, cleaning and checking (PySpark, Great Expectations) | `worker/verity_worker/prepare/jobs/` |
| The locked box | `worker/verity_worker/prepare/sandbox.py` |
| What counts as valid data | `worker/rules/checks.json` |
| Tables and security rules | `supabase/migrations/20261222180000_preparation.sql` |
| The status screen | `frontend/src/app/ingest/preparation-panel.ts` |
| The scorer that uses the answer key | `data_gen/score.py` |

## 1. What does "autonomous preparation" mean?

Autonomous means that nobody has to press a button between "Finish batch" and "Ready for review". It doesn't mean that the AI may do anything it likes.

The order of the steps is fixed in code with LangGraph, a library for describing a workflow as steps and arrows:

```
queued → verifying_inputs → profiling → generating_rules → plan_frozen → executing → validating_outputs → storing → ready_for_review
                                                               ↑                            │
                                                               └──────── repairing ─────────┘  (twice at most)
```

The AI had one job in the middle: suggest what odd spellings and dates mean. Ordinary code does everything else.

> **Now turned off.** Since 24 December 2026 the code asks no AI model while it prepares a batch. See [What changed later](#what-changed-later). Section 6 describes how it worked before.

## 2. How does a finished batch get in?

"Finish batch" already saved a `batch_ready` event in Phase 3. Phase 4 adds a database trigger that says "wake up" on a channel named `verity_prepare`. The worker listens there, so it doesn't ask the database again and again.

A wake-up can be missed if the worker is off. That's fine: the wake-up is only a hint, and the event is the truth. When the worker starts, it first looks for finished batches that have no run.

Each batch **revision** gets one run. A run covers all three files together, because claims can only be checked against policies, and policies against customers.

Two workers can't do the same run. Claiming a run gives the worker a secret token and 20 minutes, which it keeps extending while it works. Every write must show the token. A worker that froze and came back late has an old token, so the database refuses it. A run is tried three times at most when a machine breaks.

## 3. Checking the inputs

Before anything runs, the worker checks that:

- the batch is still finished, and still on the same revision
- there's exactly one accepted file for every expected dataset
- each stored file has the same size and SHA-256 fingerprint as when you uploaded it

If one byte is different, the run stops as `blocked`. See [Phase 3](phase-3.md#10-what-is-sha-256-for) for how SHA-256 works.

## 4. What is profiling?

Profiling means measuring the data before touching it. PySpark counts, for each column: missing values, impossible values, unknown spellings, and the *shapes* of dates (`9999/99/99`, `99 Aaa 9999`). It also counts repeated rows, ids that are used twice with different details, and links that lead nowhere.

## 5. How are problems found?

`checks.json` says what valid data looks like: an age from 0 to 120, an amount of 0 or more, five regions, and so on. **You own this file, not the AI.** Anything that breaks a check is a problem.

Some things are odd but possible, such as a very large claim. Those are listed as "Unusual, but left as they are" and never changed.

## 6. How does the AI suggest rules?

*This is off now ([why](#what-changed-later)). It is kept here because older runs were made this way.*

The model gets a question like this: *"These spellings aren't allowed: `N.` (11 times), `Centre` (6 times). The allowed values are North, South, East, West and Central. What does each one mean?"*

It answers with groups such as `N., NORTH → North`, plus a confidence and a short reason.

**What leaves your computer, and to whom**

| Sent | Never sent |
|---|---|
| Names of the datasets and columns | Rows |
| The allowed values | Customer, policy or claim ids |
| Unknown spellings that occur at least twice and look like a short word, with counts | Ages, premiums, amounts |
| Date shapes with counts | Real dates |

- **Gemini** is asked first. Google's free tier [may use what it receives to improve its products](https://ai.google.dev/gemini-api/terms), which is one more reason to send so little.
- **Ollama** is asked if Gemini fails. It runs on your own computer, so nothing leaves it.

The exact facts that were sent are saved with the run, so you can check this yourself. If no model answers, the run stops as `blocked`. It doesn't carry on with guesses.

### Spellings and dates a person approved in advance

The made-up files in `data/` come from our own generator, and the generator has a list of the odd spellings it writes (`REGION_VARIANTS` in `data_gen/generate.py`). For one upload of those files, the project owner approved that list. So the model doesn't have to guess there:

| Written as | Becomes |
|---|---|
| `north`, `NORTH`, `Northern`, `N.` | North |
| `south`, `SOUTH`, `Southern`, `S.` | South |
| `east`, `EAST`, `Eastern`, `E.` | East |
| `west`, `WEST`, `Western`, `W.` | West |
| `central`, `CENTRAL`, `Centre`, `Mid` | Central |

**This isn't a general rule.** `Mid` means Central in this file because our generator says so. In someone else's file it could mean anything. A list is used only if the batch, its revision, the upload's id and the file's SHA-256 all match the ones written in it. Any other file, even a new upload of the same `customers.csv`, gets nothing from it.

| | Approved rules | The model's suggestions |
|---|---|---|
| Decided by | A person, before the run | The model, during the run |
| Rule ids | `A01`, `A02`, … for spellings, `D01`, … for dates | `M01`, `M02`, … |
| Can change between runs | No | Yes |
| Order | First | After them |

Matching is exact, so `mid` or `N` isn't on the list. (Spaces around a value are removed first, as for every column.) The model is never asked about an approved spelling or date format, and an answer about one is refused. A spelling that isn't on the list is treated as before.

The list has a version. Its id, version and SHA-256 are written into the frozen plan, so they're covered by the plan's own fingerprint and stay there after a repair. If the list ever changes, its version must go up. The report shows them too, under provenance.

**The date format the model missed.** In the first run on these files, the local model overlooked dates such as `Jan 05, 2021`. That set aside 69 good rows, and 81 more that depended on them. The engine could already read the format; it just wasn't asked to. Reading a date our own generator writes isn't a question for an AI, so it's now a fixed rule.

| Value | Result |
|---|---|
| `Jan 05, 2021`, `Feb 29, 2020` | `2021-01-05`, `2020-02-29` |
| `Feb 30, 2021`, `Jan 32, 2021`, `Foo 05, 2021`, `Jan 05 2021` | Not a real date in this format, so the row is set aside with its original value |
| `03/04/2020` | Could be March or April, so it's set aside as before |

**Then the model failed on the other three.** With that format gone, the question was shorter, and the local model answered it in the wrong list and never finished its reply. The run stopped as `blocked` after 180 seconds. A longer wait wouldn't have helped. So all four formats in `OTHER_DATE_FORMATS` are now fixed rules, in every date column:

| Written as | Example | Read as |
|---|---|---|
| `DD Mon YYYY` | `25 Mar 2021` | `2021-03-25` |
| `Mon DD, YYYY` | `Mar 25, 2021` | `2021-03-25` |
| `YYYY/MM/DD` | `2021/03/25` | `2021-03-25` |
| `DD/MM/YYYY` | `25/03/2021` | `2021-03-25`, but only if the day is above 12 or equals the month |

For these files that leaves nothing to ask, so **no model is called**. The run records that as `modelSkipped`, with the reason, instead of pretending a model answered. If a file has any spelling or date shape the list doesn't cover, the model is asked about that part as usual.

There are three lists, in `worker/rules/`:

| File | Holds | Applies to |
|---|---|---|
| `approved_mappings.json` (version 1) | Regions | Revision 1 of the first batch. It never changes, because that run's plan contains its fingerprint |
| `approved_mappings_v2.json` (version 2) | The same regions and `Mon DD, YYYY`, for all three files | Revision 1 of the second batch, `e777d4e0`. That run was blocked before a plan was frozen, so no plan contains this list. It's kept as a record |
| `approved_mappings_v3.json` (version 3) | The same regions and all four date formats, for all three files | Revision 1 of the third batch, `e8c5830d` |

**How a list gets its batch:** its ids stay empty until the three files have been uploaded and the batch finished. Then the batch id, revision and three upload ids are written into its `scope`, the three SHA-256 values are compared with the ones stored with the uploads, and that is committed before preparing. All three files must match, or none of the list is used. Another batch needs a new list of its own.

## 7. Why Pydantic?

A model returns text, and text can say anything. Pydantic describes the only answer we accept: which fields, which types, which limits. If the reply doesn't fit, the model gets one chance to correct it, and then the next model is tried.

A well-formed answer can still be wrong, so `review()` also refuses an idea when:

- the target isn't an allowed value
- the spelling isn't in the file
- the confidence is below 0.8
- the same spelling was given two meanings

Refused ideas aren't lost. They're saved with the reason, for the reviewer. A leap of meaning, such as `Mid → Central`, is kept as a separate rule marked "medium", so that a person looks at it.

## 8. What does "freezing" a plan mean?

Approved spellings, accepted ideas and the fixed checks become one list of rules: the plan. The plan gets a SHA-256 fingerprint and is saved **before** any cleaning starts. Before every run the fingerprint is compared again. After freezing, no AI is involved at all.

That gives two things: the same plan and files always give the same result, and you can point at the exact rule behind every change.

## 9. How does PySpark clean the data?

The AI doesn't write code. Our own code turns the plan into a short script that can only call seven known operations:

| Operation | What it does |
|---|---|
| `drop_duplicates` | Removes exact copies of a row |
| `map_values` | `N.` becomes `North` |
| `parse_dates` | `12 Mar 2020` becomes `2020-03-12` |
| `set_aside` | Moves out a row with a missing or impossible value |
| `set_aside_conflicting_ids` | Moves out rows that share an id but disagree |
| `set_aside_wrong_order` | Moves out rows whose dates are in the wrong order |
| `set_aside_unmatched` | Moves out rows whose customer or policy isn't there |

The script is checked line by line before it runs, and anything outside this list is refused.

A date such as `03/04/2020` could mean March or April. Verity never guesses: the row is set aside. This holds even if the model suggests an order.

## 10. The locked box

The script runs in a Docker container made for one job and then thrown away. It has:

- no network
- a read-only system and read-only input files
- a normal user without special rights
- limits: 2 CPUs, 2 GB of memory, 512 processes, 512 MB of output, 5 minutes
- no passwords, no `.env`, and no folder of yours except this run's own temporary ones

If the script were bad, it could only damage its own copy.

## 11. Great Expectations

Great Expectations (GX) is a library for writing checks about data, such as "every region is one of these five". Verity runs it in a **second** container, on the finished files.

The checker also reads the original files and adds everything up: *received = clean + set aside + exact copies*. It confirms that every change is allowed by a rule in the plan. So it would notice if the cleaning code lost a row or changed something quietly. The cleaning code never sees these checks.

## 12. Repairs

If a check fails for certain rows, those rows are set aside, a new version of the plan is frozen, and cleaning and checking run again. This happens **twice at most**. The model isn't asked again, because another guess isn't a repair.

Some failures can't be repaired this way, for example when rows went missing. Then the run fails.

## 13. Rows that are set aside

Rows that can't be fixed safely are never deleted. They go into a separate file with their original values, their row number, and the reason. This is often called quarantine.

If a customer is set aside, their policies and claims are too, because those would otherwise point at nothing. That can take many good rows with it. The reasons are counted separately, so you can see it.

If more than half of a file would be set aside, the run fails. Data like that needs a person.

## 14. Provenance

Provenance means being able to show where a result came from. Every report has fingerprints of the inputs, the checks, the plan, the script and the outputs, and it names the exact container image and AI model.

Results are stored privately under a new path for each attempt. Your uploaded files are never overwritten.

## 15. Keeping the answer key secret

`data_gen` plants known mistakes in the invented data and writes down where they are. That list is the answer key. If the engine could see it, a perfect score would mean nothing.

- The worker reads only the settings it needs by name. The data seed and the answer key aren't among them.
- The containers never get that folder.
- `data_gen/score.py` is a separate program that **you** run afterwards. It prints totals only.

```bash
uv run --project worker python data_gen/score.py OUT_FOLDER
```

The tests use their own small key, never the real one.

## 16. Success and failure

| Status | Meaning | What to do |
|---|---|---|
| Waiting to start | No worker has picked it up | Start the worker |
| Awaiting review | A checked copy is stored | Approve or reject it ([Phase 5](phase-5.md)) |
| Failed | The data or the script didn't pass | Read the reason, fix the file |
| Stopped (`blocked`) | Something needed was missing: a file or a matching fingerprint | Fix that first |
| `superseded` | You revised the batch, so the old run stopped | Nothing |

To try again, choose **Revise batch**, then finish it again. The new revision gets a new run.

You also get one email about the result, if the email worker is running.

## 17. Why does a person still have to approve?

The checks prove that the result follows the rules. They can't prove that the rules are right. `Mid → Central` passes every check, and it may still be wrong for your company. Nothing is approved or loaded in Phase 4. The decision comes in [Phase 5](phase-5.md).

## Decisions worth knowing

| Decision | Why |
|---|---|
| One run per batch revision, not per file (the first design said per file) | The files are checked against each other |
| The model suggests meanings and doesn't write PySpark | Easier to check, repeatable, and small enough for a local model |
| Two repairs, not three | The Phase 4 limit |
| Results are CSV files in the existing private bucket | No new storage to secure |
| The worker runs on your computer | Hosting it was left for [Phase 7](phase-7.md), where it was put on hold |

## Try it

You need Docker and the `verity-sandbox:phase0` image. This runs the whole engine on three files in a folder, without a database:

```bash
cd worker && uv run python -m verity_worker.prepare --local IN_FOLDER OUT_FOLDER
```

This handles finished batches, once the Phase 4 migrations are on your database. There are three ways to run it:

| Command | Which batches | When it stops |
|---|---|---|
| `python -m verity_worker.prepare` | Every finished batch, now and later | When you stop it |
| `python -m verity_worker.prepare --once` | **Every** batch that's waiting right now, oldest first | When none are left |
| `python -m verity_worker.prepare --batch BATCH_ID` | Only the batch you name | After one attempt at it |

```bash
cd worker && WORKER_ALLOW_HOSTED=yes uv run python -m verity_worker.prepare --batch BATCH_ID
```

Against a Supabase project, each of these needs `WORKER_ALLOW_HOSTED=yes` in front. See [Workers and the live data](../development.md#workers-and-the-live-data).

`--once` means "one round", not "one batch". Use `--batch` when no other batch may be touched.

### How `--batch` keeps to one batch

The limit is in the database, not in Python. The worker calls `worker_api.claim_batch_run(id)`, which checks and claims in one step and can return only that batch. It doesn't queue, tidy up or claim anything for other batches. The function has its own name, so it can't be mixed up with `claim_run()`, which means "any batch".

If the batch can't be claimed, the worker says so, does nothing else and exits with code 1. That happens when the batch doesn't exist, isn't finished, is already being prepared, is waiting to retry, or already has a result. It never picks another batch instead. An ID that isn't a valid UUID is refused before the worker connects to anything.

A temporary problem, such as Docker not running, puts the batch back in the queue and exits with code 1. `--batch` doesn't wait for the retry. Run the same command again after a few minutes; a worker in one of the other two modes would also pick the batch up.

`--batch` needs the migration `20261222190000_batch_scoped_claim.sql`. Without it, the command stops with a database error and claims nothing.

### The first hosted test

On 22 December 2026, one made-up batch went through the whole engine on the hosted database. It reached `ready_for_review` after one repair, and all 60 final checks passed. That showed the engine works there.

It did **not** show that a run can be limited to one batch. `--batch` didn't exist yet, so the test used `--once`. A check beforehand found no other batch waiting, and the log shows only that batch was prepared, but nothing in the database would have stopped the worker from taking another one. `--batch` has been tested on throwaway databases only.

## Three mistakes the checks caught

**The run that failed only sometimes.** About half of the runs died while measuring when several ran at once (13 of 27). Spark keeps many idle helper threads, up to 1,024 in each of two groups, and the container allows 512 in total. Whether it hit the limit depended on timing. The fix was to give Spark smaller groups, not to loosen the container. A test now runs with a limit of 400.

**The model that skipped a question.** The local model never suggested a single region. Our schema had marked that list as optional, so it left it out. Making the list required and adding one example to the question took corrected regions from 0 to 144 of 150 on test data.

**Comparing the wrong things.** Hundreds of claims were called "unusual" because life insurance claims were compared with car claims. They're now compared within the same policy type.

## Testing and validation

Tests cover the engine, the rules, the database functions and the sandbox, with small invented files and a temporary database. The first hosted run is described above.

The full invented dataset was prepared later the same day: of 17,631 rows, 17,089 were clean, 472 were set aside and 70 were exact copies. That run needed no model, because approved lists covered every spelling and date format.

## Outcome

A finished batch becomes a checked result with a report, or stops with a reason. Nothing is loaded without a person.

## Known limitations

- Someone has to start the worker. It isn't hosted.
- It needs Docker.
- An approved list belongs to one exact upload and has to be registered by hand.
- A spelling or date format that nobody approved is set aside, even if its meaning looks obvious.

## What changed later

- The original brief let the AI write PySpark and try three repairs. The table of decisions above explains the changes.
- [Phase 5](phase-5.md) added the decision and the load.
- **Two approvals on the way.** The next version, live since 25 December 2026, stops for a person [before cleaning](phase-3-approvals.md) and again [before Great Expectations](phase-4-output-approval.md), so the order of steps in section 1 is the first version's. The row checks are now `audit_job.py`, and `validate_job.py` holds only Great Expectations.
- **No AI while preparing.** Unknown spellings come straight from a file, so they can hold a name or an address, and Google's free tier may use what it receives. The prepare program now has no model client and doesn't read `GEMINI_API_KEY` or `MODEL_CHAIN`. It uses the fixed checks and the approved lists. Any other unclear value is set aside with its reason, and the run no longer ends as `blocked` for lack of a model. The report says so in `modelSkipped`. To use such a row, correct your file and choose **Revise batch**.

## Related

[Phase summary](phase-summary.md) · [Workflows: the life of a batch](technical/workflows.md#the-life-of-a-batch) · Previous: [Phase 3](phase-3.md) · Next: [Phase 5](phase-5.md)
