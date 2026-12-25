# Questions, plans and approvals

Phase 3 of the [next version](../development.md#what-comes-next). It isn't the [Phase 3](phase-3.md) in which uploading was built.

> [!IMPORTANT]
> Live since 25 December 2026, in the database, the API and the website. One invented batch passed the questions and both approvals on the live site. Asking for changes and rejecting were tested only on a computer: [what was checked where](../release-phases-3-5.md#what-is-live).

Before this phase, Verity set aside every value it didn't know, then cleaned the rest. Now it asks, writes down what it would do, and waits. **No cleaning code starts until a person has approved the exact plan.**

## The way of a batch

```mermaid
flowchart TB
    A["Measure the files"] --> B{"Something only<br/>a person knows?"}
    B -->|yes| C(["You answer"])
    B -->|no| D["Write plan, version 1"]
    C --> D
    D --> E{"First approval"}
    E -->|"ask for changes"| C
    E -->|reject| R["Plan rejected"]
    E -->|approve| F["PySpark cleans a copy"]
    F --> G{"Second approval"}
    G -->|"ask for changes"| C
    G -->|reject| R2["Result rejected"]
    G -->|approve| H["Great Expectations checks it"]
    H -->|"needs a repair"| D2["Write the next version"]
    D2 --> E
    H --> I(["You review the result"])
```

*Phase 4 added the [second approval](phase-4-output-approval.md).*

While Verity waits for you, no worker holds the batch and nothing times out.

## Questions

Fixed rules write each question, from counts that were measured in the file. **No AI model is asked, and nothing leaves Verity.**

| Verity finds | It asks | You choose |
|---|---|---|
| A spelling that isn't allowed, such as `Mid` as a region | What does "Mid" mean? | One allowed value, or none |
| Several that look like one value, such as `N.` and `north` | Which of these mean "North"? | Any of them |
| Dates such as `03/04/2020` | Is the day or the month written first? | One, or "I can't tell" |
| Dates written with a month name or year first | May these be read? | Any of them |

- "Looks likely" marks a suggestion that the file itself supports. It is never ticked for you.
- A question about one row is optional. The others must be answered before a plan is written.
- What you leave out is set aside with its original values.
- A single odd value that looks like nothing known isn't shown, because it may be somebody's data in the wrong column. Its row is set aside.
- There are at most 30 questions. Verity asks about the biggest groups first.

### Answers in your own words

You can write "Treat Mid as Central throughout this dataset." Verity compares the text with fixed sentence patterns, shows how it reads it, and saves it only after you agree.

It asks again if the text is unsure ("maybe"), holds a condition, names a value that doesn't exist, says two things at once, or contains anything else, such as SQL. **The text is never run.** Only the resulting choice counts, and the database checks that it is one the question offered. Your words are kept beside it for the record.

### Changing an answer

Until the cleaning starts, you can change any answer. The old one stays in the history, the approval stops counting, and the new plan needs its own approval.

## The plan

A plan is a list of allowed operations, never code. It holds the batch and revision, each file with its SHA-256 fingerprint, the columns, your answers, every rule with its values, the version of the quality checks and its own version number.

| Allowed operation | Example |
|---|---|
| Rewrite listed spellings | `N.` becomes `North` |
| Read listed date formats | `DD/MM/YYYY` |
| Set a row aside | An impossible age, a missing value |
| Remove an exact copy | The first one stays |

The **plan fingerprint** is the SHA-256 of all of that. Change one value, one file or one rule, and it is a different plan. Plans are never edited. A change makes the next version.

Before you approve, the page shows a **preview**: rows received, what would be rewritten with a before and after, what would be held back and why, and warnings. The counts come from measuring, not from cleaning. A date count says "up to", because a date that isn't in the calendar is held back.

## What stops an unapproved plan

| Check | Where |
|---|---|
| Only the batch's owner, and only if listed in `app.approvers`, can decide | Database, `app.decide_plan` |
| The decision names the version and fingerprint that were on screen | Database |
| Required questions are answered | Database, when a plan is written, approved and started |
| The files in storage still have the approved fingerprints | Worker, before cleaning |
| The worker works out the plan's fingerprint itself and compares it with the approval | Worker, before cleaning |
| The approval is for this batch, revision, version, plan and these files, and still counts | Database, in the transaction that starts the cleaning |

The website is not one of these checks. A button that is missing or forged changes nothing.

Answers, decisions and workers lock the same rows. If you change an answer while a worker starts, one of the two comes first and the other is refused. Pressing a button twice counts once.

A rejected plan ends the preparation. Correct the files with **Revise batch**. A repair after a failed check also makes a new version, and waits for you again.

## What is saved

| Table | Holds |
|---|---|
| `app.questions` | What was asked, with counts and choices |
| `app.answers` | Every version of every answer, who gave it and when |
| `app.plans` | Every version of the plan, with its fingerprint |
| `app.approvals` | Who decided what about which version and which files, when, with which comment, and whether a later change withdrew it |

People can read only their own rows, and nobody can edit them. The API and the worker use functions instead. The [Activity page](../activity.md) shows when each of these things happened, without values or answers.

## The second approval

This phase designed it and left the place for it. Phase 4 built it: [The second approval](phase-4-output-approval.md).

## Limits

- Questions about columns came later, with [phase 4](phase-4-columns.md).
- An id that appears twice with different contents is set aside, not asked about.
- No email says that a batch waits for you. The batch list and Activity do.
- If nothing was asked, a plan can only be approved or rejected.
- Workers aren't hosted. On the live site a batch moves on only when the owner starts one.

## Try it

[Start the local workers](../development.md#5-run-the-workers-on-your-computer), then run:

```bash
./scripts/workers.sh try
```

It sends one invented batch through a question, a plan, a cleaned result, their approvals, both checks and the load. Nothing in it touches the live project.

**Related:** [Workflows](technical/workflows.md) · [Database](technical/database.md) · [API](technical/api.md)
