# Getting more out of the models

What could make Gemma 4 and GLM-4.7-Flash better at Verity's tasks, what was found, and what was built. Everything here comes from saved replies, tests without a model, and public pages read on 1 January 2027. **No model was asked for it, so nothing here shows that a model got better.** The [evaluation of 2 January 2027](next-evaluation-results.md) measured it for Gemma: 17 of 25 right before, 22 with the new input and prompt, and 25 when it may also reason. GPT-OSS went from 19 to 21.

[Why Gemma missed](#why-gemma-missed) · [What needs no model](#what-needs-no-model) · [Settings](#settings) · [The form of a reply](#the-form-of-a-reply) · [Training (LoRA)](#training-lora) · [GLM](#glm)

## Why Gemma missed

In the [last comparison](prompt-comparison.md) Gemma missed 5 of 14 questions about columns that can be known, with the new prompt.

| Misses | Reason |
|---|---|
| 4 of 5 | **Verity held something back and didn't say so.** The rival column had a name that Verity doesn't know. For privacy such a name never leaves. But the model only saw a column without a sentence about its name, and couldn't tell "unknown" from "forgotten" |
| 1 of 5 | The start date. Two dates, and it chose neither |

The prompt made it worse: it says to answer "unclear" if two choices fit equally well, and both had values that fit. So **the input was the weak place, not the form of the reply.** Both are repaired in [`cleaning-columns-3`](../../backend/Verity.Api.Tests/Benchmark/cleaning-columns-3.md). On 2 January 2027 that [helped](next-evaluation-results.md#what-made-the-difference): 5 more of 25 right. Alone it didn't pass.

## What needs no model

A model sees only Verity's own sentences, made from a closed list of words. So plain rules can read them too: if exactly one of the offered columns is named like the field, that is the answer.

| Files | Questions that can be known | Rules right | Rules wrong | Open ones left open |
|---|---|---|---|---|
| H1 to H6, asked on 31 December 2026 | 14 | **13** | 0 | All |
| N1 to N10, never asked | 25 | **21** | 0 | All 8 |
| P1 to P10, written for what the rules leave open | 25 | 0 | 0 | All 8 |

For comparison on H1 to H6: Gemma got 9 with 1 wrong, and GPT-OSS got 13 with 1 guess. **The rules were written by somebody who knew H and N,** so this isn't a test of unseen files for them. They are in [`Columns.cs`](../../backend/Verity.Api/Application/Columns.cs), a page names the column and says why, and the person still decides.

**P1 to P10 aren't all work for a model either.** A [looser rule](next-evaluation.md#what-a-right-answer-shows), which isn't in the product, gets 19 of their 25 right and none wrong.

**What is left for a model** is small: names with several topics, or names that Verity doesn't know. Those names are withheld for privacy, so a model can't read them either. **Whether single unknown words may leave is the owner's decision.** It would be the one change that gives a model something that rules can't have.

## Settings

| Setting | Verity sends | The makers suggest | Judgement |
|---|---|---|---|
| Temperature | 0 | 1.0 for [Gemma 4](https://ai.google.dev/gemma/docs/core/model_card_4) and [GLM-4.7-Flash](https://huggingface.co/zai-org/GLM-4.7-Flash), 0.7 for GLM with tools | **Kept.** The same input should give the same suggestion. Nothing in the saved replies points to the temperature |
| Top-p | Not sent, so 1 | 0.95 | No effect at temperature 0 |
| Seed | Not sent | "Best effort" at Cloudflare | No use at temperature 0 |
| Penalties for repeating | Not sent | | They would punish the ids that a reply has to repeat |
| Longest reply | 1,200 tokens in the last test | | 300 is enough for columns without reasoning. The longest had 37 |
| Reasoning | Off for Gemma and GLM, lowest level for GPT-OSS | On is Cloudflare's default | One arm of the [evaluation](next-evaluation-results.md#time-and-cost) turned it on for Gemma, and only that one passed, for 4 times the neurons. Still off in the product |
| Calling functions | Not used | Both can | **Not used.** One fixed form does the same, and a call suggests that a model may act |

The reasoning is never kept and never shown.

## The form of a reply

- **The form wasn't the problem.** 32 of the 33 replies that were finished had exactly the required form. Two more were cut off at 3,000 tokens.
- **Cloudflare promises nothing.** Its [page about JSON](https://developers.cloudflare.com/workers-ai/features/json-mode/) names other models and says that the form isn't guaranteed. The pages of Gemma 4 and GLM-4.7-Flash do accept a form with `strict`.
- **A known fault nearby:** the server program vLLM once [skipped the form for Gemma 4](https://github.com/vllm-project/vllm/issues/39130) with reasoning off. It is closed. Which version Cloudflare runs isn't known.
- **So Verity's own check decides,** as before. A reply that breaks the form or names something that wasn't offered is refused as a whole.

## Training (LoRA)

LoRA trains a small addition to a model. **Not practical now, and nothing was made or uploaded.**

| Question | What [Cloudflare's page](https://developers.cloudflare.com/workers-ai/features/fine-tunes/loras/) says |
|---|---|
| For Gemma 4 or GLM-4.7-Flash? | Their pages don't list it. Only some older models do |
| Which additions | For Mistral, Gemma or Llama models that aren't compressed, rank up to 32, and under 300 MB |
| Cost | Free while it is a test version. That can end |
| Training | Not there. It needs a rented graphics card, so it isn't $0 |
| Data | Hundreds of good examples. Verity has a few dozen, all invented by one author |

It would also teach the wrong thing: most questions are settled by rules, and the rest needs words that Verity doesn't send.

## GLM

GLM was tried for Ask. It got 8 of 12 right with the new prompt and 3 with the old one. Verity's [own search](next-evaluation.md#why-ask-gets-no-request) gets all 12, and the 20 questions after them. **So GLM has no task in the next evaluation.** What was learned about Gemma's input holds for GLM too: a model can't know what Verity doesn't tell it, and for Ask it never gets the question.
