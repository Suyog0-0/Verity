# Phase 2: AI model connection

> **In simple words:** We connected Verity to AI models that can help it understand text. If one model is busy, Verity asks the next one.

| | |
|---|---|
| **Status** | Completed |
| **Built** | 21 December 2026, commit `5da1ff0` |

> **Version:** this page is part of [V1](../versions.md#v1-ai-assisted-original). V2, the live version, uses no AI model.

> **Not in use now.** Neither the API nor a worker calls an AI model any more, and you don't need Ollama or a key to run Verity. This page describes the module as it was built: see [what changed later](#what-changed-later).

## Goals and requirements

**Goals**

- Put every call to an AI model in one place.
- Keep working when a model is busy, slow or gives a bad reply.

**Requirements**

- Free models only, so the number of calls must have a limit.
- Every reply is checked before it's used.
- No key or prompt in a log.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | One small adapter for each provider. The order of models is a setting. One call for each model, plus one correction for a badly formed reply |
| APIs and integrations | Gemini through Google's SDK, Ollama over local HTTP |
| Database changes | None |

## How it was built

This phase built one small part of Verity: the code that talks to AI models. Every later phase (the agent, Ask) will use it, so it has to be boring and dependable.

The code is in `worker/verity_worker/llm/` and has three files:

| File | What it holds |
|---|---|
| `errors.py` | The names for everything that can go wrong |
| `providers.py` | One small class per AI provider (Gemini, Ollama) |
| `service.py` | `ModelService`: picks the model, validates the answer, falls back |

## 1. What is a "provider"?

A provider is a company or program that runs a model for you.

- **Gemini** runs on Google's servers. You send a request over the internet with your API key.
- **Ollama** runs a model on your own laptop. There's no key and no internet, but it's slower and only exists where you installed it.

Each provider has its own way of being called. Gemini uses Google's Python SDK (`google-genai`), while Ollama takes a plain HTTP request to `localhost:11434`.

## 2. Why one module for all model calls?

If every part of Verity called Gemini its own way, you'd have ten slightly different timeouts, ten ways of handling errors, and ten places a key could leak into a log. With one module:

- timeouts, retries and logging are decided **once**
- swapping or adding a model is a config change, not a code hunt
- tests can check every rule in one place

Before this phase, `scripts/check_setup.py` had its own Gemini and Ollama code. It now uses the module too, so there is exactly one copy.

## 3. Adapters

An **adapter** makes different things look the same. Both provider classes have the same method:

```python
async def generate(self, model, prompt, schema) -> RawReply
```

`RawReply` is just the reply text plus a few facts: which model answered and how many tokens it used. The adapter's only jobs are to **make the call** and to **give a failure a name**. It never decides what happens next.

## 4. How a model is chosen

`.env` has a line like this:

```text
MODEL_CHAIN=gemini-helium,gemini-3.8-flash,ollama:mimo-v2.6:9b
```

The module tries the models from left to right. A name without a prefix is a Gemini model; `ollama:` means a local Ollama model. Nothing is hard-coded: to change the order, you change this line.

## 5. Structured output and Pydantic

Verity never wants a chatty answer. It wants JSON in an exact shape. You describe the shape with a Pydantic class:

```python
class Verdict(BaseModel):
    ok: bool
    answer: int
    level: Literal["low", "high"]
```

Two things happen with that class:

1. Its **JSON schema** is sent to the model, so the model knows the shape we want.
2. The reply is **checked against it**. Missing fields, wrong types (`"five"` instead of `5`) and values outside the list (`"medium"`) are all rejected.

Step 2 matters because a provider saying "200 OK" only means "I replied". It does not mean "the reply is right".

## 6. Fallback

```text
gemini-helium  →  gemini-3.8-flash  →  ollama:mimo-v2.6:9b  →  AllModelsUnavailable
```

If one model can't give a valid answer, the next one gets the same question. The result tells you what happened:

```python
result.data           # the validated answer
result.provider       # "ollama"
result.requested_model  # "mimo-v2.6:9b"
result.fallback_used  # True
result.attempts       # [(gemini-helium, unavailable, 503), (gemini-3.8-flash, unavailable, 503), (mimo-v2.6:9b, ok)]
```

If every model fails, you get the typed error `AllModelsUnavailable`, with the same list of attempts. You don't get a crash or a silent `None`.

## 7. Telling failures apart

| What you see | Name in Verity | What it means | What to do |
|---|---|---|---|
| HTTP 400 "API key not valid", 401, 403 | `authentication` | The key is wrong or missing | Fix `.env`. Retrying won't help. |
| HTTP 404 | `model_not_found` | The model name is wrong | Fix `MODEL_CHAIN`. |
| HTTP 429 | `rate_limited` | Free-tier quota used up for now | Try another model, or wait. |
| HTTP 500, 502, 503 | `unavailable` | Provider overloaded or down | Try another model. |
| HTTP 504, or our 30 s limit | `timeout` | No answer in time | Try another model. |
| Can't connect | `network` / `local_unavailable` | No internet, or Ollama isn't running | Check the connection or start Ollama. |
| Reply isn't JSON | `invalid_json` | The model wrote prose or broken JSON | One corrective try, then the next model. |
| JSON with the wrong shape | `schema_invalid` | A field is missing or has a wrong type or value | One corrective try, then the next model. |

Before this module, Verity treated a 503 like a broken program. Now it's recognised as "Google is busy", which is not our bug.

## 8. Why retries are limited

It's tempting to "just try again" until it works. On a free tier that's a bad idea: you burn quota, you make an overloaded server busier, and a bug can loop forever. The rules are:

- **One call per model.** The SDK's built-in retries are turned off, so a busy model isn't hit again and again.
- **One corrective call** is allowed only when the *reply* was bad (not JSON, or the wrong shape). The model is told what was wrong and asked again. An outage won't be fixed by asking again a second later, so outages get no retry.
- **A rejected key skips** the provider's other models, because they use the same key.
- At most **2 calls per model**, and the chain never goes backwards. With 3 models that's at most 6 calls, and a test checks it.

## 9. Adding a new provider

1. In `providers.py`, write a class with a `name` and an `async def generate(self, model, prompt, schema)` that returns a `RawReply`. It must raise `ProviderError` with the right `ErrorKind` on failure.
2. Register it in `ModelService.from_env()`.
3. Give it a prefix in `parse_chain` (for example `newprovider:model-name`).
4. Add tests that fake its HTTP replies.

The service, validation and fallback rules don't change at all.

## 10. How the tests fake failures

The tests in `worker/tests/test_llm.py` never use the internet or a real key. They use three tricks:

- **A fake provider** that plays a script, for example "first raise a 503, then return this JSON". This tests the service's decisions.
- **A fake Gemini client** that raises the same error objects the real SDK raises. This tests that a real 429 really becomes `rate_limited`.
- **`httpx.MockTransport`** answers the Ollama adapter's HTTP requests with fixed replies, so no Ollama has to run.

There's also a test that leaks a fake key into an error message and puts a marker in the prompt. It then checks that neither appears in the logs or the result.

A useful habit, done in this phase: break the code on purpose, for example by allowing 3 calls per model, and check that a test fails. If no test fails, the test isn't really testing that rule.

## 11. Why Ollama may not exist in the cloud

Ollama runs a 9-billion-parameter model that needs about 9 GB of memory. Free cloud hosting gives you far less, so a deployed worker won't have Ollama. In that case `OLLAMA_BASE_URL` is left empty, and the module reports the Ollama step as `local_unavailable: OLLAMA_BASE_URL is not set`. It never quietly assumes `localhost` and never pretends the fallback worked.

## 12. What was checked live

| Check | Result |
|---|---|
| Google's model list includes `gemini-helium` and `gemini-3.8-flash` | Yes |
| One synthetic call to each Gemini model | Both answered `503` (overloaded): an external issue, correctly classified as `unavailable` |
| A real request with a 1 ms limit | Classified as `timeout` |
| Ollama `mimo-v2.6:9b` | Valid structured answer |
| Both Gemini models made to fail on purpose, then real Ollama | Fell back to Ollama with a valid answer and `fallback_used=True` |
| `check_setup.py`: unknown model first, then the chain | `model_not_found`, then fallback worked |

One bug was found live: Google's SDK uses `httpx2`, a copy of `httpx` with its own error classes, so our first version didn't recognise a real Gemini timeout. Now both are caught, and a test covers it.

## 13. Try it

```bash
cd worker && uv run pytest tests/test_llm.py -v
```

```bash
VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/check_setup.py
```

## Testing and validation

36 tests with faked providers were written in this phase, and section 12 lists what was tried live. The worker tests now include them.

## Outcome

One dependable module, used by the setup check and the prepare worker.

## Known limitations

- Free Gemini models are sometimes overloaded, which no code can prevent.
- The local model needs about 9 GB of memory, so it isn't available on hosted servers.

## What changed later

- [Phase 6](phase-6.md#5-which-model-answers) repeated the same rules in C#, because Ask runs in the API and not in the Python worker.
- Preparing a batch stopped using a model in [Phase 4](phase-4.md#what-changed-later), and Ask did on 24 December 2026, live since the 25th. Only `scripts/check_setup.py` still uses the module.

## Related

[Phase summary](phase-summary.md) · [Architecture: where AI is used](technical/architecture.md#where-ai-is-used) · Previous: [Phase 1](phase-1.md) · Next: [Phase 3](phase-3.md)
