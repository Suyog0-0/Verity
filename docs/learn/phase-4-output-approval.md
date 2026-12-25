# The second approval

Phase 4 of the [next version](../development.md#what-comes-next), first part. It isn't the [Phase 4](phase-4.md) in which preparation was built.

> [!IMPORTANT]
> Live since 25 December 2026, in the database, the API and the website. One invented batch passed this approval on the live site. Asking for changes and rejecting were tested only on a computer: [what was checked where](../release-phases-3-5.md#what-is-live).

The [first approval](phase-3-approvals.md) is for a plan. This one is for what the plan really did. **Great Expectations doesn't start until a person has approved the exact cleaned files.**

## The way of a result

```mermaid
flowchart TB
    P(["First approval: the plan"]) --> C["PySpark cleans a copy"]
    C --> A["Row checks<br/>count what happened"]
    A --> S[("Store the files<br/>with their fingerprints")]
    S --> W(["You look at the result"])
    W -->|reject| R["Result rejected"]
    W -->|"ask for changes"| Q["Questions open again"]
    Q --> P2["New plan, new result,<br/>two new approvals"]
    W -->|approve| V["Read the stored files again<br/>and compare every fingerprint"]
    V -->|different| F["Failed"]
    V -->|same| G["Great Expectations"]
    G -->|"needs a repair"| P2
    G -->|passed| E(["Final review before loading"])
```

*The three decisions stay separate: the plan, the cleaned result, and loading.*

While Verity waits for you, no worker holds the batch and nothing times out.

## What you see

| Part | Where it comes from |
|---|---|
| Rows received, set aside, copies removed and clean | Counted in the cleaned files |
| What was rewritten, by which rule, how often | The plan's rules and a count of real changes |
| What was held back, and why | The reason saved with each row |
| Worth knowing | Clean rows without a value, and values far from the rest |
| Before and after | The rows themselves, 50 at a time |
| Exact version | The fingerprints of the result and of each file |

At first the rows show only values that changed or caused a problem. The API leaves the others out, so they don't reach the browser until you choose **Show every value**.

Nothing is chosen in advance. Rejecting or asking for changes needs a reason.

| Decision | What follows |
|---|---|
| **Approve** | A worker goes on with the stored files. Nothing is cleaned again |
| **Ask for changes** | The questions open again, and the plan's approval is withdrawn too. The new plan and its result each need approval. Offered only if there was a question |
| **Reject** | The preparation ends. Correct the files with **Revise batch** |

## What an approval is tied to

The worker writes a **manifest**: batch, run, revision, input files, plan version and fingerprint, version of the cleaning code, row counts, reasons, checks, and the size and SHA-256 of every file. The fingerprint of the manifest is what a person approves. Another plan, input, code version or file gives another fingerprint.

The cleaning code's version covers the generated code, the cleaning library and the sandbox image.

## What stops an unapproved result

| Check | Where |
|---|---|
| Only the batch's owner, and only if listed in `app.approvers`, can decide | Database, `app.decide_output` |
| The decision names the fingerprint that was on screen | Database |
| The stored files belong to this run and its approved plan | Database, `worker_api.submit_output` |
| The approval fits the owner, batch, run, revision, plan, input files, code version and result, and still counts | Database, `app.output_approval`, in the transaction that starts the final checks |
| The plan's own approval still counts | The same |
| Every stored file has the approved size and fingerprint | Worker, before the final checks |
| What is kept is exactly what was approved | Database, `finish_run` |

`advance_run` no longer lets a run go from cleaning to checking, so a worker can't skip the wait. The website is not one of these checks.

## When something goes wrong

| What happens | Result |
|---|---|
| The worker stops before the result is stored and recorded | The next try cleans again |
| The worker stops while you decide | Nothing. No worker is needed for that |
| The worker stops after your approval | The next one takes the stored files. It doesn't clean |
| A stored file is missing | It tries again, three times at most, then fails |
| A stored file was changed | Failed. The files aren't checked, repaired or cleaned again |
| You change an answer after approving, before the checks begin | Both approvals are withdrawn |
| Two decisions at once, or one pressed twice | One counts |
| Two workers at once | One holds the run, the other is refused |

## The states

| State | Means |
|---|---|
| `awaiting_output_review` | Cleaned and stored, waiting for a person |
| `checking_output` | A worker compares the stored files with the approval |
| `output_rejected` | Ended by a person |

Each result is one row in `app.outputs`, which nobody can change. The API can't read the storage paths in it.

## Before a release

1. Back up the database and stop every prepare worker.
2. Apply `20261225200000_questions_and_plan_approval.sql`, then `20261226090000_output_approval.sql`.
3. Release the API, then the website.
4. Start the new worker. An older one can ask and propose, but its results are refused.

Existing batches keep their state. A finished one isn't asked about again. **To go back**, return the website, then the API, and leave the migration. First finish, reject or revise the batches that wait at the new step, because the older website can't show it.

## Limits

- The files of a rejected or replaced result stay in private storage, as older results already do. How long they should be kept hasn't been decided, so nothing deletes them. **Open decision:** a retention period, and who may delete.
- If nothing was asked, a result can only be approved or rejected.
- No email says that a result waits for you. The batch list and Activity do.
- Workers aren't hosted. On the live site a batch moves on only when the owner starts one.

## Try it

`./scripts/workers.sh try` sends one invented batch through both approvals. If your local test database is older, the script says so. `reset` deletes its test data and starts a new one.

**Related:** [Files with other columns](phase-4-columns.md) · [Questions, plans and the first approval](phase-3-approvals.md) · [Workflows](technical/workflows.md) · [Database](technical/database.md) · [API](technical/api.md)
