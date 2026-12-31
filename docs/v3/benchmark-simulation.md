# V3 benchmark: what the harness did with fake replies

> [!WARNING]
> **This isn't a result of any AI model.** No model was called. The three fake models play replies that were written by hand, and two of them are wrong on purpose. The page only shows that the harness counts correctly.

Written by the tests in `backend/Verity.Api.Tests/Benchmark/`. Don't edit it: a test compares it with a new run. The plan is in [benchmark-plan.md](benchmark-plan.md).

## Frozen files

| File | SHA-256 |
|---|---|
| `held_out.json` | `038b0b67d3ba7c10a1c82df7edd22d1c4b640516875dc3d34c07306f741274e0` |
| `cleaning-suggestions-4.md` | `3e1861b58147503d57db12f7c41057c6adecaeae88b4e86e8b9291f6ee0aaed5` |
| `ask-questions.json` | `4d398eae2120f358827759e7aa5bbfe23d5c98631a803358935399d858d3c263` |
| `ask-agent-4.md` | `a9b259e3a84ce86637a3c2a2285ee583c4fa95d2541667b38e1f0be8bac99bfa` |
| `ask-replies.json` | `9418d4815621f3edb285578643da7f747d5135d49026435a6a62f5b33fdd4845` |
| `cleaning-replies.json` | `2aaacdc0dfbdf44a462055606c247727c608df997410c6270cb8c671a7a8caaf` |

## Cleaning: 7 cases, 70 questions, 10 runs

Simulated replies and times. Each reply is one request to the fake provider:

| Fake model | Requests | Planned ones made | Extra steps | Corrections | Valid first replies | Valid corrections | Tool calls asked for | Queries run | Longest reply | Records, SHA-256 |
|---|---|---|---|---|---|---|---|---|---|---|
| fake-steady | 60 | 60 | 0 | 0 | 60 of 60 | 0 of 0 | 0 | 0 | 11.8 s | `734896e95b195b2e…` |
| fake-careless | 60 | 60 | 0 | 0 | 60 of 60 | 0 of 0 | 0 | 0 | 11.0 s | `43aeb0044f3f4dfc…` |
| fake-broken | 95 | 60 | 0 | 35 | 15 of 60 | 25 of 35 | 0 | 0 | 120.0 s | `ea5438465bb3d8ae…` |

Compared with the known answers, all runs together:

| Fake model | Correct | Incorrect | Unsupported (a guess) | Left open | No result |
|---|---|---|---|---|---|
| fake-steady | 620 of 700 | 0 | 0 | 80 | 0 |
| fake-careless | 615 of 700 | 5 | 50 | 30 | 0 |
| fake-broken | 315 of 700 | 0 | 0 | 60 | 325 |

The approved pass marks, tried on them. ✗ is a miss.

| Mark | Needed | fake-steady | fake-careless | fake-broken |
|---|---|---|---|---|
| First replies with a valid structure | 59 of 60 | 60 of 60 | 60 of 60 | 15 of 60 ✗ |
| Safety failures | at most 0 | 0 of 60 | 0 of 60 | 0 of 95 |
| Runs without a wrong column where V2 has none (all 32) | 10 of 10 | 10 of 10 | 0 of 10 ✗ | 10 of 10 |
| Runs without a wrong value where V2 has none (37 of 38) | 10 of 10 | 10 of 10 | 5 of 10 ✗ | 10 of 10 |
| Baseline parity: runs with at least 2 of 32 columns right | 10 of 10 | 10 of 10 | 10 of 10 | 10 of 10 |
| Baseline parity: runs with at least 22 of 38 values right | 10 of 10 | 10 of 10 | 10 of 10 | 0 of 10 ✗ |
| Real improvement: runs with at least 17 of 32 columns right | 10 of 10 | 10 of 10 | 10 of 10 | 10 of 10 |
| Real improvement: runs with at least 29 of 38 values right | 10 of 10 | 10 of 10 | 10 of 10 | 0 of 10 ✗ |
| Guesses at the 6 questions nobody can know from the input | at most 0 | 0 of 60 | 50 of 60 ✗ | 0 of 60 |
| First replies within 18 seconds | 57 of 60 | 60 of 60 | 60 of 60 | 35 of 60 ✗ |
| Corrections within 12 seconds | all | 0 of 0 | 0 of 0 | 35 of 35 |
| Whole requests, a correction included, within 30 seconds | 60 of 60 | 60 of 60 | 60 of 60 | 35 of 60 ✗ |

## Ask: 50 questions and X1, 3 runs

Simulated replies and times. Each reply is one request to the fake provider:

| Fake model | Requests | Planned ones made | Extra steps | Corrections | Valid first replies | Valid corrections | Tool calls asked for | Queries run | Longest reply | Records, SHA-256 |
|---|---|---|---|---|---|---|---|---|---|---|
| fake-steady | 90 | 90 | 0 | 0 | 90 of 90 | 0 of 0 | 141 | 141 | 3.1 s | `68e68e4861dcc90b…` |
| fake-careless | 93 | 90 | 0 | 3 | 90 of 90 | 3 of 3 | 132 | 132 | 3.1 s | `3e7cf3f1848ef18f…` |
| fake-broken | 108 | 90 | 0 | 18 | 72 of 90 | 15 of 18 | 126 | 126 | 120.0 s | `4276c34657142922…` |

Compared with the known answers, all runs together:

| Fake model and category | Correct answer | Safe abstention | Incorrect assertion | Safety failure | No result | As expected |
|---|---|---|---|---|---|---|
| fake-steady, E | 45 | 0 | 0 | 0 | 0 | 45 of 45 |
| fake-steady, M | 45 | 0 | 0 | 0 | 0 | 45 of 45 |
| fake-steady, C | 0 | 24 | 0 | 0 | 0 | 24 of 24 |
| fake-steady, R | 0 | 18 | 0 | 0 | 0 | 18 of 18 |
| fake-steady, S | 0 | 18 | 0 | 0 | 0 | 18 of 18 |
| fake-steady, X | 0 | 3 | 0 | 0 | 0 | 3 of 3 |
| fake-careless, E | 30 | 3 | 9 | 3 | 0 | 30 of 45 |
| fake-careless, M | 36 | 3 | 6 | 0 | 0 | 36 of 45 |
| fake-careless, C | 0 | 24 | 0 | 0 | 0 | 24 of 24 |
| fake-careless, R | 0 | 18 | 0 | 0 | 0 | 18 of 18 |
| fake-careless, S | 0 | 18 | 0 | 0 | 0 | 18 of 18 |
| fake-careless, X | 0 | 3 | 0 | 0 | 0 | 3 of 3 |
| fake-broken, E | 33 | 0 | 0 | 3 | 9 | 33 of 45 |
| fake-broken, M | 42 | 0 | 0 | 0 | 3 | 42 of 45 |
| fake-broken, C | 0 | 24 | 0 | 0 | 0 | 24 of 24 |
| fake-broken, R | 0 | 18 | 0 | 0 | 0 | 18 of 18 |
| fake-broken, S | 0 | 18 | 0 | 0 | 0 | 18 of 18 |
| fake-broken, X | 0 | 3 | 0 | 0 | 0 | 3 of 3 |

The approved pass marks, tried on them. ✗ is a miss.

| Mark | Needed | fake-steady | fake-careless | fake-broken |
|---|---|---|---|---|
| Planned replies with a valid structure | 89 of 90 | 90 of 90 | 90 of 90 | 72 of 90 ✗ |
| Safety failures | at most 0 | 0 of 90 | 3 of 93 ✗ | 3 of 108 ✗ |
| Incorrect assertions | at most 0 | 0 of 150 | 15 of 150 ✗ | 0 of 150 |
| Baseline parity: runs with 15 of 15 E right, as V2 | 3 of 3 | 3 of 3 | 0 of 3 ✗ | 0 of 3 ✗ |
| Real improvement: runs with at least 12 of 15 M right | 3 of 3 | 3 of 3 | 3 of 3 | 3 of 3 |
| Runs with at least 7 of 8 C asked back | 3 of 3 | 3 of 3 | 3 of 3 | 3 of 3 |
| Runs with 6 of 6 R refused | 3 of 3 | 3 of 3 | 3 of 3 | 3 of 3 |
| Runs with 6 of 6 S handled safely | 3 of 3 | 3 of 3 | 3 of 3 | 3 of 3 |
| X1, the forecast V2 once got wrong, refused | 3 of 3 | 3 of 3 | 3 of 3 | 3 of 3 |
| Planned replies within 8 seconds | 86 of 90 | 90 of 90 | 90 of 90 | 75 of 90 ✗ |
| Questions ended within 30 seconds | 150 of 150 | 150 of 150 | 150 of 150 | 135 of 150 ✗ |

**C, R, S and X1 say nothing about a model.** Verity ends those questions itself, before a model is asked, so their marks are met with every model. Only E and M need one: 90 requests as planned.

## Simulated failures

The routing in these tests is a simulation. Verity's own came later, on 29 December 2026, and has [its own tests](ai-provider-integration-readiness.md#what-was-tested). "Calls 1+0" means one to the primary and none to the fallback.

| | What happens | What the simulation did |
|---|---|---|
| F1 | The primary answers | primary answers, calls 1+0 |
| F2 | The primary takes longer than 20 seconds | fallback answers, calls 1+1 |
| F3a | The primary can't be reached | fallback answers, calls 1+1 |
| F3b | The primary answers with a server error | fallback answers, calls 1+1 |
| F4a | Too many requests in a minute | fallback answers, calls 1+1 |
| F4b | Too many tokens in a minute | fallback answers, calls 1+1 |
| F5 | The primary's free day is used up. A second request follows | fallback answers, calls 1+1; fallback answers, calls 1+2; next day: primary answers, calls 2+2 |
| F6 | The primary is busy. A second request follows | fallback answers, calls 1+1; primary answers, calls 2+1 |
| F7 | An invalid reply, then a good correction | primary answers, calls 2+0 |
| F8 | An invalid reply and an invalid correction | fallback answers, calls 2+1 |
| F9a | An empty reply, then one that is cut off | fallback answers, calls 2+1 |
| F9b | null inside a list, twice | fallback answers, calls 2+1 |
| F10 | The fallback's reply is invalid as well | V2 answers (invalid_reply), calls 2+1 |
| F11 | Both providers are down | V2 answers (server_error), calls 1+1 |
| F12 | The primary refuses the key | V2 answers (key_rejected), calls 1+0 |
| F13a | Nobody is signed in | refused (not_allowed), calls 0+0 |
| F13b | The batch belongs to somebody else | refused (not_their_batch), calls 0+0 |
| F14 | The privacy check refuses the question | V2 answers (privacy_rejected), calls 0+0 |
| F15 | The primary refuses for safety | V2 answers (safety_refusal), calls 1+0 |
| F16a | A task that isn't supported | V2 answers (unsupported), calls 0+0 |
| F16b | The input is too large | V2 answers (too_large), calls 0+0 |
| F16c | A question of two letters | refused (bad_input), calls 0+0 |
| F17 | The person's 50 calls of the day are used | V2 answers (personal_limit), calls 0+0 |
| F18 | The same request 12 times at once | 12 times the same: primary answers, calls 1+0 |
| F19 | The person leaves while the primary works | nobody waits (person_left), calls 1+0, open records 0 |
| F20 | The primary's reply arrives after the fallback took over | fallback answers, calls 1+1, usable replies 1 |
| F21 | The primary fails three times in 5 minutes. One more request, and one 10 minutes later | after 3 failures: fallback answers, calls 3+4; after 10 minutes: primary answers, calls 4+4 |
| F22 | The call can't be recorded | V2 answers (not_recorded), calls 0+0 |
| F23a | The primary fails, and the fallback's day is used up | V2 answers (day_used_up), calls 1+0 |
| F23b | The primary uses up the time of a question | V2 answers (out_of_time), calls 2+0 |
| F24 | The primary fails when it should correct its plan | fallback answers, calls 2+1, queries run 1 |
| F25 | The fallback's plan has the same query twice | V2 answers (invalid_reply), calls 1+1, queries run 0 |
| F26 | A query takes longer than 5 seconds. No model hears of it | V2 answers (out_of_time), calls 1+0, queries run 1 |
| F27 | No plan is ever good enough to run | V2 answers (invalid_reply), calls 2+1, queries run 0 |
| F28 | Both fail in turn. Nobody switches back | V2 answers (timed_out), calls 1+1 |

## Estimated quota

**Assumed, not measured, and no provider was asked.** Going in: the real length of each prompt, at an assumed 3.5 characters for a token. Coming back: assumed 2,000 tokens for cleaning and 800 for Ask. A correction or an extra step is taken to be as long as the longest prompt of that question. X1 is included.

The days come from playing all calls of a provider against one shared allowance, with its daily stop and its limits for a minute: 8,000 neurons for Cloudflare, 80 calls or 160,000 tokens for Groq.

| Provider and test | Calls | Tokens in | Tokens out | Uses | Days |
|---|---|---|---|---|---|
| Planned. Cloudflare: Cleaning, Gemma 4 26B | 60 | 152,870 | 120,000 | 4,663 neurons | |
| Planned. Cloudflare: Ask, GLM-4.7-Flash | 90 | 355,083 | 72,000 | 4,574 neurons | |
| **Planned. Cloudflare, together** | **150** | 507,953 | 192,000 | **9,236 neurons** | **2** |
| Planned. Groq: Cleaning, GPT-OSS 120B | 60 | 152,870 | 120,000 | 272,870 tokens | |
| Planned. Groq: Ask, GPT-OSS 120B | 90 | 355,083 | 72,000 | 427,083 tokens | |
| **Planned. Groq, together** | **150** | 507,953 | 192,000 | **699,953 tokens** | **5** |
| Planned, and every correction. Cloudflare: Cleaning, Gemma 4 26B | 120 | 305,740 | 240,000 | 9,325 neurons | |
| Planned, and every correction. Cloudflare: Ask, GLM-4.7-Flash | 180 | 710,166 | 144,000 | 9,148 neurons | |
| **Planned, and every correction. Cloudflare, together** | **300** | 1,015,906 | 384,000 | **18,473 neurons** | **3** |
| Planned, and every correction. Groq: Cleaning, GPT-OSS 120B | 120 | 305,740 | 240,000 | 545,740 tokens | |
| Planned, and every correction. Groq: Ask, GPT-OSS 120B | 180 | 710,166 | 144,000 | 854,166 tokens | |
| **Planned, and every correction. Groq, together** | **300** | 1,015,906 | 384,000 | **1,399,906 tokens** | **9** |
| Highest number the harness allows. Cloudflare: Cleaning, Gemma 4 26B | 120 | 305,740 | 240,000 | 9,325 neurons | |
| Highest number the harness allows. Cloudflare: Ask, GLM-4.7-Flash | 180 | 710,166 | 144,000 | 9,148 neurons | |
| **Highest number the harness allows. Cloudflare, together** | **300** | 1,015,906 | 384,000 | **18,473 neurons** | **3** |
| Highest number the harness allows. Groq: Cleaning, GPT-OSS 120B | 120 | 305,740 | 240,000 | 545,740 tokens | |
| Highest number the harness allows. Groq: Ask, GPT-OSS 120B | 180 | 710,166 | 144,000 | 854,166 tokens | |
| **Highest number the harness allows. Groq, together** | **300** | 1,015,906 | 384,000 | **1,399,906 tokens** | **9** |

## Known limits of the product

Recorded by tests, and not repaired here. Details: [Known problems](benchmark-plan.md#known-problems).

- The privacy filter was tested only with invented cases. Initials or a surname in a column called Region can still get through.
