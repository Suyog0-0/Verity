# Is V3 ready to be released?

**No.** Everything that needs no AI provider is built and tested. No real model has ever been asked, so nobody knows how good its suggestions, wording or answers are. This page is the read-only check for M6, from 28 December 2026. It releases nothing.

> [!IMPORTANT]
> **Whether any data may go to an outside AI company isn't decided.** Until the owner decides, nothing leaves and AI stays off. What would leave, what each provider says, the risks and the options are in the [review of what could leave Verity](provider-data-boundary-review.md).

[What is ready](#what-is-ready) · [What is missing](#what-is-missing) · [What only the owner can do](#what-only-the-owner-can-do) · [Release steps](#release-steps) · [Known limits](#known-limits)

## What is ready

| Area | State |
|---|---|
| [Gateway](architecture.md#ai-gateway) | Built: strict replies, 20 seconds, 50 calls for each person and day, a record without contents, and a switch that is off |
| [Cleaning suggestions](architecture.md#cleaning-suggestions) and [plan](architecture.md#cleaning-agent) | Built. A suggestion becomes part of a plan only through a person's answer. A frozen plan can't change |
| [Explanations](architecture.md#explanations) | Built, and useful without AI. A model may only reword them |
| [Ask agent](architecture.md#ask-agent) | Built: a model only plans typed queries. It never sees a result, the person's words or the limits in them, such as a region or an age. Verity runs the plan and writes the answer. Forecasts and causes are refused before anything is sent |
| [Privacy](privacy.md) | For cleaning, Verity's own sentences: no value, count or column name from a file. For Ask, fixed terms in place of the question, without its limits, and no results. Both reduce what leaves. Neither makes it anonymous |
| Three human decisions | Unchanged. No tool or function lets a model approve, reject, load or release |
| Database | Five changes, tested only in throwaway databases. Each refuses any other |
| Workers | They never call a model. The sandbox, duplicates and exclusions work as in V2, with the same tests |
| With AI off | Works as V2 does. V2's accuracy tests for Ask pass unchanged |
| Tests on every push | API and database, workers and sandbox, website, and the secret scan |

Three kinds of results must never be mixed up:

| Kind | Where |
|---|---|
| Measured: V2 without AI | [Baseline](evaluation-baseline.md) |
| Simulated: fake replies, which only prove the checks | [Simulation](benchmark-simulation.md), [M2](evaluation-m2.md) |
| **Not tested: any real model** | Nowhere yet |

## What is missing

**Before a real model can be tested**

1. A class for each provider, and a model for each use. [Built](ai-provider-integration-readiness.md#the-adapters), and tested only against a stand-in. Nothing is connected.
2. A second model when the first fails. [Built](ai-provider-integration-readiness.md#who-is-asked), with the same limit.
3. ~~A larger invented dataset for Ask.~~ Not needed any more, because no result goes to a model.
4. ~~The benchmark has to run through the real Ask agent.~~ It now uses the agent's own outline, instructions, checks and runner.
5. A limit for all people together, because a free provider account has one shared quota. [Built](ai-provider-integration-readiness.md#one-allowance-for-everybody), but not yet compared with what a provider really counts.

**[Ready for a provider's adapter?](ai-provider-integration-readiness.md)** is the handoff for these five. The review also lists [what has to be built](provider-data-boundary-review.md#9-what-has-to-be-built) and [findings to fix](provider-data-boundary-review.md#10-findings-most-important-first) before a first call, and before real data.

**Before a release**

6. All [pass marks](benchmark-plan.md#pass-marks), and cases from somebody who didn't write the rules.
7. A rehearsal on a copy of the live database: apply the five changes, and check that the old API still works afterwards, in case it has to come back. This hasn't been done.
8. A page or query for the owner that shows calls, failures and limits. The record exists, but nothing shows it.
9. Timing with a real model and with several people at once. Only the time of the filter for files is [measured](privacy.md#what-it-costs).

## What only the owner can do

1. Decide whether a filtered file summary, and the list of terms of a question in Ask, may go to an outside model. **Still open:** [three options and ten decisions](provider-data-boundary-review.md#11-what-only-the-owner-can-decide).
2. Open the free accounts without a card, accept their terms, and set them to keep no data.
3. Make the keys and store them. They never belong in a chat or in Git.
4. Allow the calls of the [benchmark](benchmark-plan.md#what-needs-a-separate-yes), and read the texts that code can't judge.
5. Choose or refuse the models after that.
6. Approve the release.

## Release steps

Each needs a yes of its own. None of them has been done.

1. Take a backup, and rehearse on a copy.
2. Merge `v3-dev` into `main`, without rewriting history.
3. Remove the guard from the seven database changes, and apply them.
4. Set `VERITY_ALLOW_HOSTED=yes` in Render. Leave the [switches for AI](ai-provider-integration-readiness.md#switches) off.
5. Release the API, then the website. To go back, take the website first, then the API.
6. Check that everything works as in V2. Only then switch AI on.
7. Tag `v3.0.0`.

Batches on hold, the waiting emails and the test batch aren't part of a release, and stay as they are.

## Known limits

- **No filter finds everything.** [Limits](privacy.md#limits). The [findings about files](provider-data-boundary-review.md#6-the-privacy-filters) are fixed since 28 December 2026: codes for illnesses, exact counts and orders in column names. A personal column with a harmless name can still get through.
- **A model can misread a question for Ask.** Its queries stand beside the numbers, so that the person can check them.
- **A list of words can't judge a sentence.** This matters for [explanations](architecture.md#explanations), where the facts always stand beside a model's words.
- **English only,** and only customers, policies and claims.
- **The rules and most tests have the same author.** That finds fewer mistakes than a second pair of eyes.
