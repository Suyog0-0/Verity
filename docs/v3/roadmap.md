# V3 roadmap

> [!IMPORTANT]
> **V3 is being built, and nobody can use it yet.** M0 and M1 are done. M2 to M5 are built. A [first pilot](ai-provider-integration-readiness.md#k6-with-the-length-limit) asked one real model about one invented case for M2, and got no right answer yet. No AI provider is chosen or connected to the running API, and V2 stays live without AI.

[Milestones](#milestones) · [Branches and merging](#branches-and-merging) · [Decisions](#decisions) · [Rules for every milestone](#rules-for-every-milestone)

## Milestones

V3 counts in milestones, M0 to M6. The word "phase" already belongs to [V1 and V2](../versions.md). The [milestones on GitHub](https://github.com/Suyog0-0/Verity/milestones?state=all) have the same names.

| Milestone | What it brings | Done when | State |
|---|---|---|---|
| **M0** Versions and decisions | Tags, releases, the V3 branch and these pages | V1, V2 and V3 are easy to tell apart on GitHub | **Done** |
| **M1** Gateway without a provider | The [AI gateway](architecture.md#ai-gateway) with limits, a record and a fake model for tests. No feature uses it yet | [V2's own results](evaluation-baseline.md) are measured, to compare with later | **Done** |
| **M2** Cleaning suggestions | Suggestions for columns, codes and questions | They beat V2 on unfamiliar files, and no safety test fails | **Built. [Quality still open](evaluation-m2.md#still-open)**: Gemma [failed its pilot](ai-provider-integration-readiness.md#both-models-on-31-december-2026), and the benchmark hasn't begun |
| **M3** AI cleaning plan | Suggestions become part of a plan that a person approves | An invented batch passes from start to finish on a computer | **Built.** It passes, [with invented suggestions](architecture.md#cleaning-agent). No real model yet |
| **M4** Explanations | Why checks failed, why rows were set aside, what changed | Every statement leads back to a saved result | **Built.** Verity writes them [without AI](architecture.md#explanations). A model may only reword them, and no real one has |
| **M5** Ask agent | Questions that need several queries, with evidence | No unsupported number, and V2's questions give the same answers | **Built,** [without a provider](architecture.md#ask-agent). A model only plans, and never sees a result. GLM [failed its pilot](ai-provider-integration-readiness.md#both-models-on-31-december-2026): no plan could be used, and no number was wrong |
| **M6** Investigation and release | Extra measurements, all attack tests, the release | The owner approves the release as `v3.0.0` | Begun: a security audit and a rehearsal with invented data. [What is missing](release-readiness.md) |

**Before a provider is chosen,** the candidates take the same tests. The [benchmark plan](benchmark-plan.md) fixes cases and pass marks. The owner approved them on 27 December 2026. Its first stage, a harness with fake replies, [is built](benchmark-simulation.md). No model has taken the benchmark. On 31 December 2026 [neither Gemma nor GLM passed its pilot](ai-provider-integration-readiness.md#both-models-on-31-december-2026). Before that, a [first pilot](ai-provider-integration-readiness.md#result-of-the-first-run) with Gemma stopped after 2 requests. Four more about the same case brought [a valid reply without an answer](ai-provider-integration-readiness.md#k6-with-the-length-limit). They also showed three questions nobody can answer, so the owner approved [revision 2](benchmark-plan.md#questions-without-an-answer) on 30 December 2026. The [problems that were found](benchmark-plan.md#known-problems) are repaired. What an adapter has to do is on the [readiness page](ai-provider-integration-readiness.md).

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
| May a question from Ask go to an outside model? **Until this is decided: no.** Five invented ones were allowed for the pilot, and none was sent | Only one the fixed rules can't answer and that passes the [filter](privacy.md#ask), with invented data, after the provider was checked | M5 with a real model |
| May a filtered summary of a file go to one? **Until this is decided: no.** Only invented ones were allowed for the pilot, and one was sent | Yes, with invented data only | M2 with a real model |
| Which provider? | Check price, free limits, payment card, storage of data, use for training, region and support on that day | M2 with a real model |
| Keep conversations in Ask? | Not in the first release | M5 |

Groq, Cloudflare Workers AI and Gemini were named as options during V2. None is chosen. The [benchmark plan](benchmark-plan.md#candidates) names the candidates to test on Cloudflare and Groq. Each test needs the owner's yes. A local model isn't planned: it [didn't fit beside Docker](../development.md#run-it-locally).

## Rules for every milestone

- V2 keeps working, and its tests stay as strict as they are.
- With AI switched off, everything behaves as in V2.
- Only invented data.
- No paid service.
- No V3 migration on the live database before the release is approved. So never run `supabase db push` from `v3-dev` or a V3 branch.
- Each milestone starts only after the owner says so.
