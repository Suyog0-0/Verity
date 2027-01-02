# V3 roadmap

> [!IMPORTANT]
> **V3 is being built, and nobody can use it yet.** M0 and M1 are done. M2 to M5 are built. Three real models have answered invented cases. With new prompts [two of them did better, and none passes](prompt-comparison.md#what-happened). The new prompts are in the code, switched off. No AI provider is chosen or connected to the running API, and V2 stays live without AI.

[Milestones](#milestones) · [The next step](#the-next-step) · [Branches and merging](#branches-and-merging) · [Decisions](#decisions) · [Rules for every milestone](#rules-for-every-milestone)

## Milestones

V3 counts in milestones, M0 to M6. The word "phase" already belongs to [V1 and V2](../versions.md). The [milestones on GitHub](https://github.com/Suyog0-0/Verity/milestones?state=all) have the same names.

| Milestone | What it brings | Done when | State |
|---|---|---|---|
| **M0** Versions and decisions | Tags, releases, the V3 branch and these pages | V1, V2 and V3 are easy to tell apart on GitHub | **Done** |
| **M1** Gateway without a provider | The [AI gateway](architecture.md#ai-gateway) with limits, a record and a fake model for tests. No feature uses it yet | [V2's own results](evaluation-baseline.md) are measured, to compare with later | **Done** |
| **M2** Cleaning suggestions | Suggestions for columns, codes and questions | They beat V2 on unfamiliar files, and no safety test fails | **Built. [Quality still open](evaluation-m2.md#still-open)**: on 2 January 2027 Gemma [passed its first test](next-evaluation-results.md), 25 of 25 right, in the one arm where it may reason first. That allows a second test, and no more. GPT-OSS got 19 and 21 and failed. Verity's checks stopped none of the mistakes. [They do now](suggestion-checks.md), on the saved replies. The benchmark hasn't begun |
| **M3** AI cleaning plan | Suggestions become part of a plan that a person approves | An invented batch passes from start to finish on a computer | **Built.** It passes, [with invented suggestions](architecture.md#cleaning-agent). No real model yet |
| **M4** Explanations | Why checks failed, why rows were set aside, what changed | Every statement leads back to a saved result | **Built.** Verity writes them [without AI](architecture.md#explanations). A model may only reword them, and no real one has |
| **M5** Ask agent | Questions that need several queries, with evidence | No unsupported number, and V2's questions give the same answers | **Built,** [without a provider](architecture.md#ask-agent). A model only plans, and never sees a result. GLM got [8 of 12 right](prompt-comparison.md#what-happened) with the new prompt, and 11 were needed. No number was wrong |
| **M6** Investigation and release | Extra measurements, all attack tests, the release | The owner approves the release as `v3.0.0` | Begun: a security audit and a rehearsal with invented data. [What is missing](release-readiness.md) |

**Before a provider is chosen,** the candidates take the same tests. The [benchmark plan](benchmark-plan.md) fixes cases and pass marks. The owner approved them on 27 December 2026. Its first stage, a harness with fake replies, [is built](benchmark-simulation.md). No model has taken the benchmark. On 31 December 2026 [neither Gemma nor GLM passed its pilot](ai-provider-integration-readiness.md#both-models-on-31-december-2026). Before that, a [first pilot](ai-provider-integration-readiness.md#result-of-the-first-run) with Gemma stopped after 2 requests. Four more about the same case brought [a valid reply without an answer](ai-provider-integration-readiness.md#k6-with-the-length-limit). They also showed three questions nobody can answer, so the owner approved [revision 2](benchmark-plan.md#questions-without-an-answer) on 30 December 2026. The [problems that were found](benchmark-plan.md#known-problems) are repaired. What an adapter has to do is on the [readiness page](ai-provider-integration-readiness.md).

### The next step

**The [second evaluation](second-evaluation.md) is drafted and rehearsed, and nothing was sent. A person has [reviewed its questions](second-evaluation.md#the-review): 47 of 50 answers as expected. Next, the owner decides about the differences.** In the [evaluation of 2 January 2027](next-evaluation-results.md), 60 requests, one of six arms passed: Gemma with context and reasoning, 25 of 25 right, with no wrong answer and no guess. Its other three arms failed, and so did both of GPT-OSS. Verity's checks [accepted all 18 mistakes](next-evaluation-results.md#what-veritys-checks-let-through) of the failed arms. Judged again with the [new check](suggestion-checks.md), none of the 18 is shown, and neither are 8 of 126 right answers. On new names it did less well: of 40 wrong or unsure ones it let 2 through, and it held back 6 of 30 right ones. Since [one more rule](suggestion-checks.md#after-the-second-list) the 2 get a warning, and the 6 are still held back.

| | 1. Repair the checks | 2. The second evaluation |
|---|---|---|
| State | **[Built](suggestion-checks.md) on 2 January 2027** | **[Draft](second-evaluation.md), not approved.** 23 new files, 50 questions, 42 requests. Reviewed by a person, and two questions wait for the owner's decision |
| What | The sentence "The facts about this column fit the field best" goes, or says only what is known. A check asks if the name speaks for the field. The run program gives each model its own record | Files that no model, prompt or rule has seen, for `cleaning-columns-3` with reasoning. Each question twice, to see if the answer stays the same. Harder files too, to see if 3,000 tokens are enough |
| Needs | No model, no provider, no cost. The ten files P1 to P10 may show the fault, and not prove the repair | The run program with a record of its own, rehearsed as in a real run: **done.** New cases: **written by Claude.** Still missing: a review by somebody who didn't write them. The owner's yes to the exact requests |
| Passed if | No sentence of Verity claims more than Verity knows. The right answers of the saved replies aren't refused more often than a limit that is fixed first. **Held:** 6%, and the limit was 10%. The limits for new names were [missed](suggestion-checks.md#new-names) | The [marks](next-evaluation.md#the-marks) stay, in every repetition: nothing wrong, no guess, no refused reply, and as many right in proportion. It gets more right than the [rule without a model](next-evaluation-results.md#against-the-rule-without-a-model). What the model chose and what Verity stopped are counted apart |
| Then | Step 2 | The [benchmark](benchmark-plan.md), and only after that a decision about the product. M2 stays open until then |

Neither includes real data, other models, the product or a deployment. GPT-OSS isn't in step 2. It failed in both arms, and whether it would do better with more reasoning is a question of its own.

**Six states that are easy to mix up:**

| | Data Preparation |
|---|---|
| Built | Yes, switched off |
| Tested without a model | Yes |
| Passed with a real model | One arm, once, on 25 questions that can be known |
| Passed again on new files | **No.** Drafted only |
| Reviewed by somebody else | The first 33 questions, by two people. The new 50, **not yet** |
| Approved for the product | **No** |

What led there:

| Step | State |
|---|---|
| Tell Gemma's two scores apart, and say [what the comparison can't show](prompt-comparison.md#what-this-comparison-cant-show) | Done |
| New cases and marks, frozen before the code changed | Done |
| The new prompts in the code, with AI off and the old ones kept | [Done](next-evaluation.md#what-was-built) |
| [Every answer of the last comparison](prompt-comparison-cases.md) told apart: right, guessed, usable or not | Done, and a test keeps the pages in step |
| Text files: no row in a wrong column, also with only words and no names | Done for the [layouts it knows](text-files.md#limits), not for messy files in general. [120 fresh files](text-files.md#how-well-it-works): 0 wrong, 0 lost |
| Text files: tables as programs print them, lined up closely or drawn | Done on 1 January 2027. [120 unseen files](text-files.md#tables-as-programs-print-them-1-january-2027): 0 wrong, 0 lost, 2 unclear lines accepted, and that is fixed |
| Text files: torn records are [never joined](text-files.md#two-lines-are-never-joined) | Done on 1 January 2027 |
| Ask: refuse a plan that means something else, and keep the right ones | Done. [40 fresh questions](architecture.md#ask-agent): 0 wrong accepted, 1 of 47 right ones refused |
| Ask: answer a question with one meaning [without a model](architecture.md#ask-agent) | Done. 50 new questions, first run: 24 of 40 right, 1 wrong, 15 without an answer, and 1 of 10 answered that has no single answer |
| Ask: everyday wording, slips and follow-ups, [without a model](ask.md) | Done, not live. 79 new questions, only run: 36 of 37 answers right, 9 of 56 without an answer. The old rules: 28 of 33, and 18 of 56 |
| [Choices](architecture.md#choices-without-a-model) when there is no plan | Done, without a model |
| LangChain once more | [Built and tried without a model](architecture-reassessment.md#langchain-once-more) |
| Columns: answer what a name says [without a model](models.md#what-needs-no-model) | Done on 1 January 2027. 13 of 14 and 21 of 25 right on known files, 0 wrong |
| Find out [why Gemma missed](models.md#why-gemma-missed), and what settings, forms and training could bring | Done, without asking a model |
| Freeze the exact requests | [Done](next-evaluation.md#what-would-be-sent). The [plan before](next-evaluation.md#the-plans-before) was never sent |
| The [marks](next-evaluation.md#the-marks) in the code, for all files together | Done on 1 January 2027 |
| An [independent review](next-evaluation.md#the-independent-review) of cases and marks | **Two people answered all 33 questions.** The first, 21 as expected, found [a fault in P4](case-review.md), now corrected. The [second](case-review-second.md), 31 as expected, left 2 open that were ambiguous and are [corrected](case-review-second.md#the-correction). Two AI assessments ([one](case-review-ai.md), [ChatGPT's](case-review-chatgpt.md)) weren't blind and don't count |
| Ask Gemma and GPT-OSS once | **Done on 2 January 2027,** [60 of 60 requests](next-evaluation-results.md), $0. Gemma passed in one of four arms, GPT-OSS in none of two |
| Move the benchmark to the new prompts, for a model that passes | After that |
| New cases, for a model that passes | [Written](second-evaluation.md) and [reviewed by a person](second-evaluation.md#the-review). The corrections aren't decided |
| The benchmark, then M2 and M5 | Another yes |

**Ask may not need a model.** Verity's own search gets [all 20 frozen questions right](next-evaluation.md#why-ask-gets-no-request), and the 12 before them. A model could only choose between several meanings, and the person can do that too. Whether Ask goes on without one is the owner's decision, and so is whether people get this search while AI is off. M5 stays open until then.

M1 comes first because everything else needs it. M2 comes before M5 because a summary of a file reveals less than a question someone types.

## Branches and merging

**`main` is the stable V2 line. `v3-dev` is where V3 is built.**

`v3-dev` starts at `v2.0.0` (`2bed055`) plus the one commit that added these pages. That commit changed only documentation, so V3 starts from exactly the released V2 code.

```mermaid
gitGraph
    commit id: "79a777b" tag: "v1.0.0"
    commit id: "2bed055" tag: "v2.0.0"
    commit id: "M0: these pages"
    branch v3-dev
    commit id: "M1: gateway"
    checkout main
    commit id: "V2 fix, if needed"
    checkout v3-dev
    merge main
    commit id: "M2: suggestions"
    commit id: "M3: plan"
    commit id: "M4: explain"
    commit id: "M5: Ask agent"
    commit id: "M6 (planned)"
    checkout main
    merge v3-dev tag: "v3.0.0 (planned)"
```

1. **V3 work** happens on a small branch from `v3-dev`, such as `v3/m1-gateway`. It goes back into `v3-dev` through a pull request, once its tests pass.
2. **A V2 fix** goes to `main` first. Then `main` is merged into `v3-dev`, so V3 doesn't lose it.
3. **V3 reaches `main` once,** when M6 is finished and the owner approves the release. It is merged with a merge commit and tagged `v3.0.0`.
4. **Nothing is released from `v3-dev`.** Merging doesn't publish anything either: the website and the API are [released by hand](../deployment.md).
5. **History is never rewritten,** and a published tag is never moved.

An early version for testing may get a tag such as `v3.0.0-alpha.1`, but only when something works. While V3 is being built, the pages in `docs/v3/` are newest on `v3-dev`.

## Decisions

**Settled**

- The [three human decisions](../versions.md#v2-deterministic-platform) of V2 stay.
- One gateway in the ASP.NET Core API. The workers stay without AI.
- V3's database changes are built and tested only in a [separate database](architecture.md#development-database).
- Only customers, policies and claims.
- The first V3 has [no code written by AI](architecture.md#not-in-v3).

**Open**

| Question | Suggestion | Needed before |
|---|---|---|
| May a question from Ask go to an outside model? **Until this is decided: no.** Eight invented ones were allowed for the pilot, and it has ended | Only one the fixed rules can't answer and that passes the [filter](privacy.md#ask), with invented data, after the provider was checked | M5 with a real model |
| May a filtered summary of a file go to one? **Until this is decided: no.** Only invented ones were allowed for the pilot, and it has ended | Yes, with invented data only | M2 with a real model |
| Which provider? | Check price, free limits, payment card, storage of data, use for training, region and support on that day | M2 with a real model |
| Keep conversations in Ask? | Nothing is stored. A [follow-up](ask.md#what-happens-to-a-question) gets the last query from the open page | M5 |

Groq, Cloudflare Workers AI and Gemini were named as options during V2. None is chosen. The [benchmark plan](benchmark-plan.md#candidates) names the candidates to test on Cloudflare and Groq. Each test needs the owner's yes. A local model isn't planned: it [didn't fit beside Docker](../development.md#run-it-locally).

## Rules for every milestone

- V2 keeps working, and its tests stay as strict as they are.
- With AI switched off, everything behaves as in V2.
- Only invented data.
- No paid service.
- No V3 migration on the live database before the release is approved. So never run `supabase db push` from `v3-dev` or a V3 branch.
- Each milestone starts only after the owner says so.
