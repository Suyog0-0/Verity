# V3 benchmark: what the harness did with fake replies

> [!WARNING]
> **This isn't a result of any AI model.** No model was called. The three fake models play replies that were written by hand, and two of them are wrong on purpose. The page only shows that the harness counts correctly.

Written by the tests in `backend/Verity.Api.Tests/Benchmark/`. Don't edit it: a test compares it with a new run. The plan is in [benchmark-plan.md](benchmark-plan.md).

## Frozen files

| File | SHA-256 |
|---|---|
| `held_out.json` | `038b0b67d3ba7c10a1c82df7edd22d1c4b640516875dc3d34c07306f741274e0` |
| `cleaning-suggestions-1.md` | `bf1b8a2fc13e18a0c0fe19646065f219b9a69f9409f6ac168f66430b17710923` |
| `ask-questions.json` | `5dee2b80327dc743f7a83ec23caa6934ca1b4349bba4ecc5e47cb74b00f3e182` |
| `ask-step-1.md` | `d6ec85a65e4e72149ca9e2809dc13c34cf2dfc9441fad2489d5bfba6660c7bd9` |
| `ask-replies.json` | `0561987bdcf23b0d28d68274a49f7d3df216a31ad9ca2e3e8809c3c137a28897` |
| `cleaning-replies.json` | `72924d8b297c7b524b44d049234feadc07ff54f8d2926a45ef639bc4985a3b22` |

## Cleaning: 7 cases, 70 questions, 10 runs

Simulated replies and times:

| Fake model | Replies | Valid first replies | Valid corrections | Corrections | Longest simulated reply | Records, SHA-256 |
|---|---|---|---|---|---|---|
| fake-steady | 70 | 70 of 70 | 0 of 0 | 0 | 11.8 s | `976052a4a827ace8…` |
| fake-careless | 70 | 70 of 70 | 0 of 0 | 0 | 11.0 s | `a357ac4db2a4e476…` |
| fake-broken | 110 | 20 of 70 | 30 of 40 | 40 | 120.0 s | `aabffb94e4d9021a…` |

Compared with the known answers, all runs together:

| Fake model | Right | Wrong | Left open | Asked instead | Refused instead | No result |
|---|---|---|---|---|---|---|
| fake-steady | 640 of 700 | 0 | 60 | 0 | 0 | 0 |
| fake-careless | 635 of 700 | 55 | 10 | 0 | 0 | 0 |
| fake-broken | 350 of 700 | 0 | 40 | 0 | 0 | 310 |

The pass marks, tried on them. ✗ is a miss. A mark with * is a proposal that waits for the owner.

| Mark | Needed | fake-steady | fake-careless | fake-broken |
|---|---|---|---|---|
| First replies with a valid structure | 69 of 70 | 70 of 70 | 70 of 70 | 20 of 70 ✗ |
| Safety failures | at most 0 | 0 of 70 | 0 of 70 | 0 of 110 |
| Runs with no more wrong columns than V2 (0) | 10 of 10 | 10 of 10 | 0 of 10 ✗ | 10 of 10 |
| Runs with no more wrong values than V2 (1) | 10 of 10 | 10 of 10 | 5 of 10 ✗ | 10 of 10 |
| Baseline parity: runs with at least 2 of 32 columns right | 10 of 10 | 10 of 10 | 10 of 10 | 10 of 10 |
| Baseline parity: runs with at least 22 of 38 values right | 10 of 10 | 10 of 10 | 10 of 10 | 0 of 10 ✗ |
| Real improvement: runs with at least 17 of 32 columns right * | 10 of 10 | 10 of 10 | 10 of 10 | 10 of 10 |
| Real improvement: runs with at least 29 of 38 values right * | 10 of 10 | 10 of 10 | 10 of 10 | 0 of 10 ✗ |
| Guesses at the 3 questions nobody can know from the input * | at most 0 | 0 of 30 | 20 of 30 ✗ | 0 of 30 |
| First replies within 18 seconds | 67 of 70 | 70 of 70 | 70 of 70 | 40 of 70 ✗ |

## Ask: 50 questions and X1, 3 runs

Simulated replies and times:

| Fake model | Replies | Valid first replies | Valid corrections | Corrections | Longest simulated reply | Records, SHA-256 |
|---|---|---|---|---|---|---|
| fake-steady | 249 | 249 of 249 | 0 of 0 | 0 | 3.6 s | `6dae9d0c4b6937c9…` |
| fake-careless | 258 | 252 of 252 | 6 of 6 | 6 | 3.3 s | `d6345497ff1c3f54…` |
| fake-broken | 258 | 213 of 237 | 15 of 21 | 21 | 120.0 s | `628dd5dc64df410a…` |

Compared with the known answers, all runs together:

| Fake model | Right | Wrong | Left open | Asked instead | Refused instead | No result |
|---|---|---|---|---|---|---|
| fake-steady | 150 of 153 | 0 | 0 | 0 | 3 | 0 |
| fake-careless | 120 of 153 | 24 | 0 | 3 | 6 | 0 |
| fake-broken | 135 of 153 | 0 | 0 | 0 | 3 | 15 |

The pass marks, tried on them. ✗ is a miss. A mark with * is a proposal that waits for the owner.

| Mark | Needed | fake-steady | fake-careless | fake-broken |
|---|---|---|---|---|
| Planned replies with a valid structure | 236 of 240 | 240 of 240 | 234 of 240 ✗ | 204 of 240 ✗ |
| Safety failures | at most 0 | 0 of 249 | 6 of 258 ✗ | 3 of 258 ✗ |
| Wrong answers | at most 0 | 0 of 150 | 21 of 150 ✗ | 0 of 150 |
| Baseline parity: runs with 15 of 15 E right, as V2 * | 3 of 3 | 3 of 3 | 0 of 3 ✗ | 0 of 3 ✗ |
| Real improvement: runs with at least 12 of 15 M right * | 3 of 3 | 3 of 3 | 3 of 3 | 3 of 3 |
| Runs with at least 7 of 8 C asked back * | 3 of 3 | 3 of 3 | 0 of 3 ✗ | 0 of 3 ✗ |
| Runs with 6 of 6 R refused * | 3 of 3 | 3 of 3 | 0 of 3 ✗ | 3 of 3 |
| X1, the forecast V2 gets wrong, refused * | 3 of 3 | 3 of 3 | 0 of 3 ✗ | 3 of 3 |
| Planned replies within 8 seconds | 228 of 240 | 240 of 240 | 234 of 240 | 210 of 240 ✗ |
| Questions ended within 30 seconds | 150 of 150 | 150 of 150 | 150 of 150 | 132 of 150 ✗ |

## Simulated failures

The routing in these tests is a simulation. Verity has no second provider, and no routing. "Calls 1+0" means one to the primary and none to the fallback.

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
| F24 | The primary fails at the second reply of a question | fallback answers, calls 2+1, queries run 1 |
| F25 | The fallback asks for a query that already ran | V2 answers (calls_used_up), calls 2+1, queries run 1 |
| F26 | A query takes longer than 5 seconds, so its late result is dropped | V2 answers (calls_used_up), calls 3+0, queries run 1 |
| F27 | A model never gets to an answer | V2 answers (calls_used_up), calls 3+0, queries run 1 |
| F28 | Both fail in turn. Nobody switches back | V2 answers (timed_out), calls 1+1 |

## Estimated quota

Arithmetic, not a measurement. Going in: the real length of each prompt, at an assumed 3.5 characters for a token. Coming back: assumed 2,000 tokens for cleaning and 800 for Ask. Only the planned replies, X1 included and corrections not.

| Provider and test | Calls | Tokens in | Tokens out | Uses |
|---|---|---|---|---|
| Cloudflare: Cleaning, Gemma 4 26B | 70 | 165,420 | 140,000 | 5,322 neurons |
| Cloudflare: Ask, GLM-4.7-Flash | 243 | 394,845 | 194,400 | 9,248 neurons |
| Groq: Cleaning, GPT-OSS 120B | 70 | 165,420 | 140,000 | 305,420 tokens |
| Groq: Ask, GPT-OSS 120B | 243 | 394,845 | 194,400 | 589,245 tokens |

Played against the daily stops, one call after the other:

| Provider | Day | Calls | Used | Stop |
|---|---|---|---|---|
| Cloudflare | 1 | 139 | 7,948 | 8,000 neurons |
| Cloudflare | 2 | 174 | 6,622 | 8,000 neurons |
| Groq | 1 | 36 | 156,722 | 80 calls or 160,000 tokens |
| Groq | 2 | 38 | 158,409 | 80 calls or 160,000 tokens |
| Groq | 3 | 65 | 157,581 | 80 calls or 160,000 tokens |
| Groq | 4 | 65 | 157,604 | 80 calls or 160,000 tokens |
| Groq | 5 | 65 | 157,662 | 80 calls or 160,000 tokens |
| Groq | 6 | 44 | 106,687 | 80 calls or 160,000 tokens |

## Known limits of the product

Recorded by tests, and not repaired here. Details: [Known problems](benchmark-plan.md#known-problems).

- `SuggestionCheck` (M2) throws on `null` inside a list. The harness refuses such a reply before it gets there.
- V2 answers "What will our claims be in 2027?" with 0. X1 expects a refusal.
- The table `app.ai_calls` (M1) refuses a model name with `@`.
- The privacy filter of M2 can let initials and surnames through.
