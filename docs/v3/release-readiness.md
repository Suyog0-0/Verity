# Is V3 ready to be released?

**No.** The parts that need no real model are built and tested, but the running API isn't connected to one, and nobody can allow it yet, because the texts for that aren't approved. Three models were tried with invented cases on 31 December 2026, and [none passed](prompt-comparison.md#what-happened), also not with new prompts. On 2 January 2027 Gemma passed [a first test with new cases](next-evaluation-results.md) in one of four arms, which allows a second test and nothing else. The new prompts are [in the code](next-evaluation.md#what-was-built) now, switched off. This page is the read-only check for M6, from 28 December 2026, updated on 2 January 2027. It releases nothing.

> [!IMPORTANT]
> **Whether any data may go to an outside AI company isn't decided.** The owner allowed only [pilots with invented data](ai-provider-integration-readiness.md#the-first-pilot) and one [comparison](prompt-comparison.md), which have ended. Until the owner decides more, nothing leaves and AI stays off. What would leave, what each provider says, the risks and the options are in the [review of what could leave Verity](provider-data-boundary-review.md).

[Against the goal](#against-the-goal) · [What is ready](#what-is-ready) · [What is missing](#what-is-missing) · [What only the owner can do](#what-only-the-owner-can-do) · [Release steps](#release-steps) · [Known limits](#known-limits)

## Against the goal

V3 can be released when nothing here fails or is blocked. Checked on 31 December 2026. **Fail:** tried, and not good enough. **Blocked:** it can't go on without the owner, or without a step above it.

| Needed | State | Why |
|---|---|---|
| Data Preparation AI passes its real evaluation | **Begun** | 2 January 2027, [ten new files](next-evaluation-results.md): Gemma with reasoning got 25 of 25 right, with nothing wrong and no guess. Its three other arms failed, and so did GPT-OSS with 19 and 21. Verity's [checks](suggestion-checks.md) are repaired since. Still missing: the [second test](second-evaluation.md), which is a draft: a person has reviewed its questions, and nobody has approved it, and the [benchmark](benchmark-plan.md). Before, on 31 December 2026, [six unseen files](prompt-comparison.md#what-happened), new prompt, as a person would see it: Gemma 14 of 19 right and 1 wrong. GPT-OSS 17 of 19 right, after Verity stopped 1 guess. Before that, Gemma failed [K6](ai-provider-integration-readiness.md#both-models-on-31-december-2026) |
| Ask AI passes its real evaluation | **Fail** | 31 December 2026, [12 unseen questions](prompt-comparison.md#what-happened): GLM got 8 right with the new prompt and 3 with the old one, and no wrong answer got through. 11 were needed. Before that, [none of 8 plans](ai-provider-integration-readiness.md#both-models-on-31-december-2026) could be used. Since 1 January 2027 Verity answers those 12 and 20 more [without a model](next-evaluation.md#why-ask-gets-no-request). That isn't a pass for a model |
| The second model is evaluated | **Blocked** | GPT-OSS 120B [failed in both arms](next-evaluation-results.md#the-results) on 2 January 2027, and has had 33 requests in all. The full [benchmark](benchmark-plan.md#pass-marks) needs 60 replies. It has had nothing for Ask |
| M3 and M4 | Pass | Explanations need no model |
| M2 and M5 | **Blocked** | Built, and open until a model passes |
| M6 | **Blocked** | Begun: security audit, and a rehearsal with invented data. The rest needs the rows above and below |
| The owner decided what may leave Verity, and to whom | **Blocked** | [Ten decisions](provider-data-boundary-review.md#11-what-only-the-owner-can-decide) |
| The texts that ask for a person's yes are approved | **Blocked** | [Drafts](ai-provider-integration-readiness.md#three-permissions) wait for the owner. Until then nobody can allow anything |
| A person's yes is asked for, checked before every call, and can be taken back | Pass | [Built and tested](architecture.md#a-persons-yes) with stand-ins |
| With AI off, everything works as in V2 | Pass | V2's tests for Ask, and V2's worker tests on the new database |
| The database changes work on a copy of the live database | **Blocked** | Only [invented data](#rehearsal-with-invented-data) until now. A copy needs a yes |
| No critical or high security finding | Pass | By [our own audit](security-audit.md), not by somebody else's |
| `main` and `v3-dev` are protected, and alerts for packages are on | **Fail** | [The owner's settings](security-audit.md#findings) |
| Supabase's rules for passwords and a second factor are known | **Blocked** | Only the owner can see them |
| The website's parts for AI were used with a real model | **Blocked** | Only stand-ins until now |
| No text file puts a value into a wrong column without a word | Pass | On [invented files](text-files.md#how-well-it-works). No real file was tried |
| Ask reads everyday questions and follow-ups without a wrong number | Pass | On [79 invented questions](ask.md#how-well-it-works), and one got an answer that should have got none. No real user has asked any |
| All checks on GitHub pass | Pass | For every commit in `v3-dev` |
| It costs nothing | Pass | Free plans only, without a payment card |

**The next step is a [second evaluation with new cases](roadmap.md#the-next-step),** for Gemma with reasoning, in Data Preparation only. The evaluation needs the owner's yes. Until a model passes all of it, connecting the API or releasing V3 brings nobody anything that V2 doesn't have.

## What is ready

| Area | State |
|---|---|
| [Gateway](architecture.md#ai-gateway) | Built: strict replies, 20 seconds, 50 calls for each person and day, a record without contents, and a switch that is off |
| [Cleaning suggestions](architecture.md#cleaning-suggestions) and [plan](architecture.md#cleaning-agent) | Built. A suggestion becomes part of a plan only through a person's answer. A frozen plan can't change |
| [Explanations](architecture.md#explanations) | Built, and useful without AI. The website asks no AI for them |
| [Ask agent](architecture.md#ask-agent) | Built: a model only plans typed queries. It never sees a result, the person's words or the limits in them, such as a region or an age. Verity [checks that the plan means the same as the question](architecture.md#ask-agent), runs it and writes the answer. Without a plan it offers the numbers that the question names. Forecasts and causes are refused before anything is sent |
| [Privacy](privacy.md) | For cleaning, Verity's own sentences: no count and no column name from a file, and of the values only what common ones mean. For Ask, fixed terms in place of the question, without its limits, and no results. Both reduce what leaves. Neither makes it anonymous |
| Three human decisions | Unchanged. No tool or function lets a model approve, reject, load or release. Only the person who owns a batch can decide about it, and only if they are on the list of approvers. So nobody checks a second time. If a suggestion was only a guess, the plan and its approval say so |
| [A person's yes](architecture.md#a-persons-yes) | Built: asked for each use, provider and model, saved, checked before every call, and can be taken back. No text is approved, so nobody can allow anything yet |
| Database | Eight changes, tested only in throwaway databases. Each refuses any other |
| Workers | They never call a model. The sandbox, duplicates and exclusions work as in V2, with the same tests. They know [more cleaning steps](transformations.md): of 71 unseen messy values 70 end right and none wrong, where V2 got 35 right and 1 wrong. They also read [messy text files](text-files.md), and set a row aside when nobody can tell which value belongs where |
| With AI off | Works as V2 does. V2's accuracy tests for Ask pass unchanged |
| Tests on every pull request and merge | API and database, workers and sandbox, website, and the secret scan |

Three kinds of results must never be mixed up:

| Kind | Where |
|---|---|
| Measured: V2 without AI | [Baseline](evaluation-baseline.md) |
| Simulated: fake replies, which only prove the checks | [Simulation](benchmark-simulation.md), [M2](evaluation-m2.md) |
| Measured, but not scored: six replies from Gemma to one invented case, none with a right answer that could be used | [First pilot](ai-provider-integration-readiness.md#result-of-the-first-run), [once more](ai-provider-integration-readiness.md#k6-once-more), [with clearer instructions](ai-provider-integration-readiness.md#k6-with-the-clearer-instructions), [with a length limit](ai-provider-integration-readiness.md#k6-with-the-length-limit) |
| **Not tested: any model in the benchmark,** GLM with the [new cases](next-evaluation-results.md), and GPT-OSS for Ask | Nowhere yet |
| Not independent: cases, prompts, rules and scorer come from the same engineering process | [Reviewed by two people](next-evaluation.md#the-independent-review): the second gave 31 of 33 answers as expected, with all 8 that nobody can know, and left 2 open. Both were ambiguous and are [corrected](case-review-second.md#the-correction). Two AI assessments ([one](case-review-ai.md), [ChatGPT's](case-review-chatgpt.md)) weren't blind and don't count |
| Measured, on a few cases, and not passed: old and new prompts with three models | [Comparison](prompt-comparison.md) |

## What is missing

**Before a real model can be tested in the benchmark**

1. A class for each provider, and a model for each use. [Built](ai-provider-integration-readiness.md#the-adapters), and tested against a stand-in and in the pilots. The running API is connected to nothing.
2. A second model when the first fails. [Built](ai-provider-integration-readiness.md#who-is-asked), with the same limit.
3. ~~A larger invented dataset for Ask.~~ Not needed any more, because no result goes to a model.
4. ~~The benchmark has to run through the real Ask agent.~~ It uses the agent's own outline, checks and runner. **Its instructions are the older ones,** so it has to change to the [new prompts](next-evaluation.md#what-was-built) first.
5. A limit for all people together, because a free provider account has one shared quota. [Built](ai-provider-integration-readiness.md#one-allowance-for-everybody), and it fitted with Cloudflare's own count for six requests. That is too few to rely on.
6. A reply with right answers. The [first pilot](ai-provider-integration-readiness.md#result-of-the-first-run) got none. A kept reply then [showed why](ai-provider-integration-readiness.md#k6-once-more), and the instructions were made clearer. With them, the same model [repeated itself until it was cut off](ai-provider-integration-readiness.md#k6-with-the-clearer-instructions). A length limit in the form stopped that, and it then [left every question open](ai-provider-integration-readiness.md#k6-with-the-length-limit). The instructions now say when to answer. No model has seen them yet.

**[Ready for a provider's adapter?](ai-provider-integration-readiness.md)** is the handoff for these six. The review also lists [what has to be built](provider-data-boundary-review.md#9-what-has-to-be-built) and [findings to fix](provider-data-boundary-review.md#10-findings-most-important-first) before a first call, and before real data.

**Before a release**

**Before any model is connected, also in a test with people:** whether people act on the [new warning](suggestion-checks.md#what-a-person-sees) beside a suggested column. Nobody has tested that. On 2 January 2027 the checks accepted all 18 mistakes of the models. The repaired ones show none of the 18. On names they hadn't met, they let 2 of 40 through at first. Those two [get a warning now](suggestion-checks.md#after-the-second-list), and 6 of 30 right names are still held back. In files that are hard, nearly every suggestion has a warning.

7. All [pass marks](benchmark-plan.md#pass-marks), and cases from somebody who didn't write the rules.
8. A rehearsal on a copy of the live database. [With invented data it worked](#rehearsal-with-invented-data), so the old API could come back. A copy of the live one is still missing.
9. ~~A page or query for the owner that shows calls, failures and limits.~~ [`scripts/ai_report.py`](../../scripts/ai_report.py) shows them. It only reads, and names no person, batch or text.
10. Timing with a real model and with several people at once. Only the time of the filter for files is [measured](privacy.md#what-it-costs).
11. The connection itself. The running API has no model for any use, and a test makes sure of that. Connecting one is a small change, after a model has passed.
12. What people are told before anything leaves. The [texts are drafted](ai-provider-integration-readiness.md#three-permissions) and wait for the owner. Asking for a yes, saving it and taking it back are built.

### Rehearsal with invented data

On 30 December 2026, in one throwaway database of the same Postgres version:

1. V2's database changes and all API tests of `d31f9a1`: 902 passed. They left 9,422 rows in 19 of 22 tables.
2. V3's eight changes on top. **Every old table had the same rows afterwards,** compared by a checksum.
3. V2's API tests again: 900 of 902 passed. One of the others expects exactly 22 tables, and there are 28 now, all with forced row-level security. The other can't run twice in one database, with or without V3.
4. All of V2's worker tests, on V2's database with V3's eight changes: 466 passed.
5. Each of the eight changes alone: undone inside its transaction, it left nothing behind. A second try changed nothing. On a database without the mark for throwaway ones, all eight refused and changed nothing.

There is no script that removes V3's changes once they are saved. The way back is the old API and the old workers on the new database, which steps 3 and 4 tried, or a backup. The old website was not tried.

It says nothing about the live data, its size or how long the changes take there.

## What only the owner can do

1. Decide whether a filtered file summary, and the list of terms of a question in Ask, may go to an outside model. **Still open,** except for the pilot that has ended: [three options and ten decisions](provider-data-boundary-review.md#11-what-only-the-owner-can-decide).
2. Open the free accounts without a card, accept their terms, and set them to keep no data. Done at both. For Groq: [the steps](ai-provider-integration-readiness.md#setting-up-groq).
3. Make the keys and store them. They never belong in a chat or in Git.
4. Allow the calls of the [benchmark](benchmark-plan.md#what-needs-a-separate-yes), and read the texts that code can't judge.
5. Choose or refuse the models after that.
6. Approve the release.

## Release steps

Each needs a yes of its own. None of them has been done.

1. Take a backup, and rehearse on a copy.
2. Merge `v3-dev` into `main`, without rewriting history.
3. Remove the guard from the eight database changes, and apply them.
4. Set `VERITY_ALLOW_HOSTED=yes` in Render. Leave the [switches for AI](ai-provider-integration-readiness.md#switches) off.
5. Release the API, then the website. To go back, take the website first, then the API.
6. Check that everything works as in V2. Only then switch AI on.
7. Tag `v3.0.0`.

Batches on hold, the waiting emails and the test batch aren't part of a release, and stay as they are.

## Security

The [security audit](security-audit.md) of 30 December 2026 found nothing critical or high. Four medium findings are open, and three of them need the owner.

## Known limits

- **No filter finds everything.** [Limits](privacy.md#limits). The [findings about files](provider-data-boundary-review.md#6-the-privacy-filters) are fixed since 28 December 2026: codes for illnesses, exact counts and orders in column names. A personal column with a harmless name can still get through, if none of its values gives it away.
- **The checks of column suggestions read names, not meaning.** A column with a misleading name still passes, and [of 40 new names that were wrong or unsure, 2 did](suggestion-checks.md#new-names). AI is off, so nobody has seen one.
- **A model can misread a question for Ask.** Verity refused every wrong plan for 40 fresh questions, but refused 1 right one too, and 4 questions were not sent at all. The queries stand beside the numbers, so that the person can check them.
- **A list of words can't judge a sentence.** This matters for [explanations](architecture.md#explanations), where the facts always stand beside a model's words.
- **Plans that were approved in V2 and haven't run yet need a new approval,** because they don't say which version of each step they mean.
- **Some files are still refused or set aside.** [Which ones](transformations.md#what-it-cant-read).
- **English only,** and only customers, policies and claims.
- **The rules and most tests have the same author.** That finds fewer mistakes than a second pair of eyes.
