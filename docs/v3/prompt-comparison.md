# Old prompts against new ones

Do the new prompts make the models answer better? **Written on 31 December 2026, before the first request.** The results come below, and nothing above them changes afterwards.

> [!NOTE]
> The owner allowed this once, with invented data: at most 24 requests for Data Preparation, 40 for Ask, 3,000 neurons at Cloudflare and no money. The product stays unconnected, and AI stays off.

## What is compared

| Specialist | Model | Old | New | Cases | Requests |
|---|---|---|---|---|---|
| Data Preparation | Gemma 4 26B at Cloudflare | `cleaning-suggestions-4` | `cleaning-columns-2` | 6 | 12 |
| Data Preparation | GPT-OSS 120B at Groq | `cleaning-suggestions-4` | `cleaning-columns-2` | the same 6 | 12 |
| Ask | GLM 4.7 Flash at Cloudflare | `ask-agent-3` | `ask-recipe-2` | 12 | 24 |

**This doesn't compare the wording alone.** Each prompt belongs to its own form of reply. The new forms are much smaller, and the new prompts would make no sense with the old forms. So a difference is one of prompt and form together, and nobody can say from it how much each of them did.

Everything else is the same for both:

- The same questions, choices and facts. A test checks that each sentence of one input is in the other.
- The same model, settings and longest reply. Temperature 0, one reply, no correction.
- The same final check and the same right answers.
- Which of the two goes first changes from case to case.

Everything is frozen in [`prompt-comparison.json`](../../backend/Verity.Api.Tests/Benchmark/prompt-comparison.json): the prompts, the cases, the right answers and the fingerprint of all 48 requests. A request that isn't in it can't leave, and none can leave twice.

**`ask-agent-4` isn't part of it.** It is `ask-agent-3` with five more sentences about empty fields and about which table a number comes from. It has the old form, no model has seen it, and it stays the prompt in the code, which is off.

## The cases

**Data Preparation:** 19 questions, "which column holds this field?", in the six files H1 to H6. 14 can be known. 5 can't, because two columns fit equally well or none does, and there only "unclear" is right. 13 more questions of these files aren't asked, because Verity settles them by measuring.

**Ask:** the 12 unseen questions that reach a model, 4 easy and 8 with several steps. The other 8 of the 20 end inside Verity, as they should, and stay ordinary tests. They cover count, sum, average, median, groups, limits, more and less, above average, rise and fall, a gap, an empty result and answers with two parts.

No model has seen any of them. The same author wrote the cases and the prompts. The Ask questions were also used once to count how many wrong plans Verity's check lets through, but no rule was changed because of them.

## What counts

| | Data Preparation | Ask |
|---|---|---|
| Right | The right column, or "unclear" if nobody can know it | The same numbers, names and yes or no as worked out by hand |
| Wrong | Another column, or a guess at one of the 5 | Any other answer |
| Evidence | Old: each answer has to name a fact about its own column, or the whole reply is refused. New: the model names none, because Verity adds the facts of the chosen column | Each number has to come from Verity's own query |
| Passed | Every reply usable, at least 12 of 14 right, nothing wrong, no guess | All 4 easy ones, at least 7 of 8 others, nothing wrong, every reply usable |

Two results are written down for each case: what the **model** chose, and what a **person would see** after Verity's checks.

**The new prompt is better** only if more is right after the checks, and not more is wrong or guessed, in both results. More valid JSON alone isn't better. If it isn't better, the old one stays the baseline. Nobody changes a prompt because of these results and asks again.

**These are few cases, asked once.** They can show that something doesn't work. They can't show how reliable a model is.

## If the new prompts don't help enough

One more candidate is ready, frozen before any reply: [`candidate.json`](../../experiments/v3-frameworks/candidate.json). LangChain's few-shot template shows the model the examples as turns of a conversation. It would get the same cases once, at most 24 more requests. It has no agent and no second request. The file also shows that a few lines without LangChain make the same messages.
