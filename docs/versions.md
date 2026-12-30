# Versions

Verity has three versions. **V2 is the one that is live.**

[At a glance](#at-a-glance) · [V1](#v1-ai-assisted-original) · [V2](#v2-deterministic-platform) · [V3](#v3-agentic-ai) · [Branches](#branches) · [Where each version begins and ends](#where-each-version-begins-and-ends)

## At a glance

| | V1 | V2 | V3 |
|---|---|---|---|
| **Name** | AI-assisted original | Deterministic platform | Agentic AI |
| **State** | Replaced by V2 | **Completed and live** | **Being built. Not usable yet** |
| **Uses AI models** | Yes | No | Built for them, none connected |
| **Cleaning** | AI could suggest what odd spellings and dates mean | Fixed rules, approved lists and a person's answers | AI suggests a plan, and Verity checks it |
| **Ask** | AI wrote the query | Fixed rules read the question | Fixed rules first. AI for questions they can't answer |
| **Human decisions** | One: load the result | Three: the plan, the cleaned files, loading | The same three |
| **Tag** | [`v1.0.0`](https://github.com/Suyog0-0/Verity/releases/tag/v1.0.0) | [`v2.0.0`](https://github.com/Suyog0-0/Verity/releases/tag/v2.0.0) | None until something works |
| **Commit** | `79a777b` | `2bed055` | |

"Deterministic" means that the same files and the same answers always give the same result.

## V1: AI-assisted original

Built from 21 to 23 December 2026, in [phases 0 to 7](learn/README.md#the-project). The last parts of phase 7 were finished during V2.

- **Cleaning:** Gemini, or a local model through Ollama, could suggest what an unknown spelling or date format meant. Verity checked each suggestion. The model never saw a row and never wrote the code that ran.
- **Ask:** the model wrote the SQL query. Verity checked it, ran it with a login that can only read, and worked out every number itself.
- **Approval:** one, before loading.
- **Also in V1:** uploads, the locked sandbox, Great Expectations, loading, and the live website and API.

The [first brief](../Verity_prompt.md) asked for an AI that writes its own cleaning code. That was never built. V1 wrote the code from fixed templates.

## V2: deterministic platform

Built from 24 to 26 December 2026, in [a second list of phases](development.md#the-phases-of-v2).

- **No AI model.** Neither the API nor a worker can call one. A question or a spelling can hold personal details, and no word list recognises them all, so the models were taken out.
- **Questions to the person** while a batch is prepared.
- **Three human decisions:** [the cleaning plan](learn/phase-3-approvals.md), [the cleaned files](learn/phase-4-output-approval.md) before Great Expectations checks them, and [the final result](learn/phase-5.md) before loading. The database refuses to go on without each one.
- **More kinds of files:** [other column names](learn/phase-4-columns.md) and [other text formats](learn/phase-5-text-files.md).
- **Also new:** [activity and email pages](activity.md), [batches on hold](batch-holds.md), clearer pages, and tests that run on GitHub.

The workers aren't hosted. Someone starts them by hand, so preparing, loading and emailing don't happen by themselves.

## V3: agentic AI

**Being built, and not usable yet.** V3 brings AI back under stricter rules than V1 had: it understands files, suggests a cleaning plan, explains results, and answers questions that need several queries. It may suggest and explain. It can't approve, load, or run code of its own.

So far it has the [AI gateway](v3/architecture.md#ai-gateway) and the [cleaning suggestions](v3/architecture.md#cleaning-suggestions), which a [plan](v3/architecture.md#cleaning-agent) shows beside the person's answers: switched off, without a provider, and invisible on the page. It also [explains results](v3/architecture.md#explanations), by fixed rules and without AI, and has an [Ask agent](v3/architecture.md#ask-agent) for questions the fixed rules can't read, also switched off. No AI provider has been chosen, and the app sends nothing to one. A [first pilot](v3/ai-provider-integration-readiness.md#result-of-the-first-run) by hand asked a real model about one invented case, and got no right answer yet. Read the [architecture](v3/architecture.md), the [roadmap](v3/roadmap.md), [what is still missing](v3/release-readiness.md) and [what V3 must beat](v3/evaluation-baseline.md).

## Branches

| Branch | What it is for |
|---|---|
| `main` | The stable V2 line: the released V2 code, its fixes and its documentation |
| `v3-dev` | V3 development. It isn't released or deployed |
| `ui/redesign-v1`, `ui/redesign-v2` | Two finished rounds of design work, already merged. **They aren't product versions** |

The [roadmap](v3/roadmap.md#branches-and-merging) says where `v3-dev` starts and how its work is merged.

## Where each version begins and ends

| Commit | Date | What it is |
|---|---|---|
| `33a9694` | 21 December 2026 | The first commit in this repository's history |
| `79a777b` | 23 December 2026 | The last commit of V1 |
| `432e759` | 24 December 2026 | The first commit of V2. It put a check in front of the AI model |
| `2bed055` | 26 December 2026 | The V2 release |

- **The names came later.** V1 and V2 were tagged on 27 December 2026. Until then the documentation called V2 "the next version".
- **V1's code matches what was live.** That was `16e96e8`. The one commit after it changed only two pages of documentation.
- **V2's parts were published separately.** The website was built from `2bed055` and the API from `8d4086d`. The API's code is the same in both.
- **Commits on `main` after `v2.0.0`** add documentation and one fix: Ask [declines forecasts](learn/technical/ask.md#forecasts) (`d31f9a1`). It is live in the API since 28 December 2026 and has no tag. `v3-dev` contains it too.

To see everything that changed, [compare V1 with V2](https://github.com/Suyog0-0/Verity/compare/v1.0.0...v2.0.0).
