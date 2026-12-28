# V3: attacks on the privacy filters, and a plan to fix them

> [!IMPORTANT]
> **Nothing in this plan is built.** No provider is connected, AI is off, and nothing leaves Verity. This is a plan from 28 December 2026.
>
> **This is a second look from the same development environment that wrote the filters.** It isn't an independent security review or a certificate. Somebody else should check the findings marked **Critical** and **High** before any real data is involved.

[Summary](#1-summary) · [Who is the attacker?](#2-who-is-the-attacker) · [What was tried](#3-what-was-tried) · [Findings](#4-findings) · [What didn't work](#5-what-didnt-work) · [Ways to fix](#6-ways-to-fix-compared) · [Tasks](#7-tasks-in-order) · [Tests](#8-tests-and-pass-marks) · [Decisions](#9-what-only-the-owner-can-decide) · [What stays](#10-what-stays-even-after-the-fixes)

## 1 Summary

The [first review](provider-data-boundary-review.md) was right about its four main findings. All were reproduced. **It was too kind in three places:**

- **Two results of one question are enough.** The first review needed three, and said that 13 attempts with two were all stopped. Here two plain totals gave away one invented person's claim: 910,000 worked out, 912,345.67 true.
- **Rounding counts to 5 doesn't hide them.** A total, an average and the rounded count together left only one possible number for 226 of 276 groups. It was right each time.
- **Codes for illnesses pass the filter for files.** `F32`, `B20` and `C50` look like harmless codes to Verity. They are also international codes for depression, HIV and breast cancer.

**The main advice is to send less, not to filter better:**

1. **Ask: don't send any results.** The model chooses the queries. Verity runs them and shows the numbers, as it already does. Then there is nothing to combine. This removes findings 1 and 3 completely.
2. **Files: don't send number codes or exact counts.** A model can't know what `R3` means anyway.
3. **The person's question is the hard part.** Stricter word lists caught all 14 old examples and none of 6 new ones. So a list can't make a free question safe.

**While the owner stays with "nothing leaves", none of this has to be built.** V2's fixed rules answer without AI, and send nothing.

## 2 Who is the attacker?

The person who asks already sees their own data, with exact numbers. So the filter doesn't protect data from them. It protects the people in the data from **whoever receives the text**: the provider, its staff, its other companies, or somebody who breaks in there.

This changes three things:

- **The reader collects.** A provider can put together everything that Verity ever sent, from all questions and all people. Verity looks at one question at a time.
- **The model chooses the queries.** A wrong or manipulated model can ask for exactly the totals that give somebody away. Nobody has to plan it: a normal comparison can do it too.
- **All Verity users share one provider account.** If two people load the same file, separate memories for each person don't stop the provider from combining the two.

## 3 What was tried

Only invented people, in a throwaway database, with a fake provider that writes down what it gets. No model was called. The code was read first, and then attacked where the reading gave a reason. Findings 5, 7 and 8 and most of finding 1 came from that, not from the first review.

| Attempt | Size | Result |
|---|---|---|
| Totals by region, gender and type, also with "not" | 477 different totals that may be sent alone | [Finding 1](#finding-1-results-can-be-combined-inside-one-question) |
| Totals with ordinary limits only: region, gender, type, year | 258 totals | 53 dangerous combinations of two or three. **30 passed** |
| Personal questions through the real address of the API | 21, written for this test | **14 reached the provider** word for word |
| Two questions, one after the other and at the same moment | Real address, fake provider | Both passed, both ways |
| Two people at the same moment | 16 questions | No number reached the wrong question |
| Invented file summaries | 4 columns of codes, 17 column names | [Findings 5 to 7](#finding-5-codes-for-illnesses-leave-with-a-file) |
| Provider that fails, bad replies, signed out, switched off, two providers | 5 cases | [Finding 4](#finding-4-people-arent-told-enough) and [8](#finding-8-a-second-provider-replaces-the-first-silently) |

"Dangerous" means: what is left after subtracting is about fewer than 10 people or 10 records, or one person has more than half of it. The test worked that out from the invented people, not with the filter's own code.

The attack programs were temporary and aren't in the repository. Each finding says how to repeat it. The 582 existing tests for the filters, gateway, agent, suggestions, explanations and question check passed on the same code. **They passed with all these holes present, so passing tests don't prove safety.**

## 4 Findings

| | Finding | From the first review? | Level |
|---|---|---|---|
| 1 | Results can be combined inside one question | Yes, but it is worse | **Critical** |
| 2 | The question leaves word for word | Yes | **High** |
| 3 | Nothing is remembered between questions | Yes | **High** |
| 4 | People aren't told enough | Yes, and one part is new | **High** |
| 5 | Codes for illnesses leave with a file | **New** | **High** |
| 6 | Exact counts in files and explanations | Yes, and one part is new | Moderate |
| 7 | A column name can carry a short instruction | **New** | Low |
| 8 | A second provider replaces the first silently | **New** | Low today |

Levels say how bad it would be with real data and a real provider. Today all of them are harmless, because nothing is sent.

### Finding 1: Results can be combined inside one question

**Expected:** what the filter withholds can't be worked out from what it sends. **Actual:** it can, in five ways.

| Way | What was sent | Worked out | True |
|---|---|---|---|
| **One large person between two totals** (new) | All claims 2,780,000. All but life insurance 1,870,000 | 910,000 | One person's claim of **912,345.67** |
| **Two groups that together aren't the whole** | Premium in 2024: all 74,100, women 32,200, men 41,200 | 700 | **733.21, one person** |
| **The same limit in other words** (new) | Men in the West without health insurance 60,300. West, not female, home insurance 36,700 | 23,600 | 23,614.78, nine people |
| **Everybody has the same** (new) | Rejected claims for each life policy: 1. All claims for each life policy: 1 | All were rejected | True for all 14 people. Asked directly, it is withheld |
| **Rounding undone** (new) | Total 85,900, average 576, count 150 | Exactly 149 policies | 149 |

The first one went through the real address of the API and the real agent. The fake provider received both numbers. Asking for life insurance directly is refused, because one person has nearly all of it.

**Repeat it:** 900 invented customers, 14 of them with life insurance, one with a claim of 912,345.67. Let the fake model ask for the total claim amount, and for the same with `type is not life`. Read the second request.

**Why it happens**, in [`AskContext.cs`](../../backend/Verity.Api/Application/AskContext.cs):

- `TooClose` ([line 247](../../backend/Verity.Api/Application/AskContext.cs#L247)) compares only how many people and records lie between two results. It never asks if **one person has most of the difference**. For single results that rule exists ([line 31](../../backend/Verity.Api/Application/AskContext.cs#L31)).
- `Add` ([line 96](../../backend/Verity.Api/Application/AskContext.cs#L96)) compares two at a time.
- `Inside` ([line 254](../../backend/Verity.Api/Application/AskContext.cs#L254)) looks at how limits are written, not at who is in the group.
- A difference of exactly 0 counts as harmless. For "all" and "all rejected", 0 is the secret.
- `Rounded` ([line 308](../../backend/Verity.Api/Application/AskContext.cs#L308)) treats each number alone.

**How often:** in the wide search, 504 of 512 dangerous sets of three passed, and 4 of 205 pairs. These sets overlap: they lead to 26 different hidden groups. **The single people found were always the same one,** the only person of another gender with a policy. So people in rare groups carry the risk. With other data it can be other people.

**Fix:** task 2. **Trade-off:** the model can't comment on numbers it hasn't seen. [Section 6](#6-ways-to-fix-compared) has the cost. **What stays:** the choice of queries still shows what the person is interested in.

### Finding 2: The question leaves word for word

**Expected:** nothing about a person leaves. **Actual:** 14 of 21 personal questions did, exactly as written. Among them:

- "claims for customer four two seven"
- "my claim was rejected for fraud, how many claims like that?"
- "I am 47 and my health claims were declined"
- "my health is bad and getting worse, what do people like me pay?"
- "someone I know in central had a fraudulent claim"

**Repeat it:** send them to `POST /api/ask/agent` with a fake provider, and read `question` in what it got.

**Why it happens:** `AskGate` checks each word against a list. `I`, `my`, `health`, `lost`, `job` and `fraud` are all ordinary words. The danger is in the sentence, not in a word. Then the question is sent unchanged ([line 350](../../backend/Verity.Api/Application/AskContext.cs#L350)). The second check runs the same rule again, so it finds nothing more.

**Can the filter tell an ordinary question from a personal one?** Not reliably. Two ways were tried:

| Way | Result |
|---|---|
| Four stricter rules: no `I` or `my`, no row of number words, no exact age, no "of West" | Stopped 14 of 14 known ones, but **none of the 6 new ones** that pass today. All 13 new ones were written before the rules ran on them. Cost 6 of 260 ordinary questions |
| Keep only the words of the data model, such as "claims rejected north 2024" | No personal statement was left in the 14. But V2's rules read the short form like the original in only 89 of 251 questions. So the meaning is often lost |

The 6 new ones include "claims from customer number one hundred and four" and "customers like us who failed to pay after losing a job".

**Fix:** task 4, after the owner's decision. **Trade-off:** each safe form makes AI in Ask less useful. **What stays:** if any free text leaves, some personal text will too.

### Finding 3: Nothing is remembered between questions

**Expected:** a group that is withheld stays hidden, however often somebody asks. **Actual:**

| Way | Worked out | True |
|---|---|---|
| Two questions: all 248,000, all without Central 246,000 | 2,000 | 1,882.02, six people |
| The same two at the same moment | The same | The same |
| Two questions: West, not female, motor 7,040, and West, men, motor 6,310 | 730 | **733.21, one person** |
| **The same question before and after one person is added** (new) | 950 | **947.35, the new person** |

All 205 dangerous pairs from finding 1 work this way, because each result alone may leave.

**Where a memory would be needed:**

| Between | Compared today? |
|---|---|
| Results of one question | Yes, in pairs, with the holes of finding 1 |
| Two questions of one person | **No** |
| Two versions of the data | **No** |
| Two people with the same file | **No**, and Verity can't know it |

**Why it happens:** each question gets a new `AskContext` ([`AskAgent.cs:74`](../../backend/Verity.Api/Application/Agent/AskAgent.cs#L74)), and its list of results is gone afterwards. The limit of 50 calls a day slows this down but doesn't stop it: it still allows about 125 results a day.

**Asking the same thing again tells nothing new.** 20 repeats gave the same rounded number each time.

**Fix:** task 2 removes the results, so there is nothing to remember. **What stays:** the questions themselves can still be collected.

### Finding 4: People aren't told enough

**Expected:** nobody's data leaves without a clear, recorded yes. **Actual:**

| Question | Files | Explanations | Ask |
|---|---|---|---|
| Does it start by itself? | No, only with a button | No, only with a button | No, only with a button |
| Does the page say that something is sent? | It says what the AI "gets" | **No.** "Say it in plainer words" ([`explanations.ts:37`](../../frontend/src/app/ingest/explanations.ts#L37)) | Yes, "to the AI service" ([`ask-agent.ts:21`](../../frontend/src/app/ask/ask-agent.ts#L21)) |
| Does it say that this is another company, and which? | No | No | No |
| Is a yes recorded? | No | No | No |
| Can it be taken back? | There is nothing to take back | The same | The same |
| Its own switch? | No, one switch for all | No | No |

- **The server doesn't ask for a yes.** A signed-in program that calls the API directly gets the data sent without seeing the page.
- **After a failure, nobody is told that the question left** (new). The provider got one request, then failed. With bad replies it got two. Both times the person reads "AI couldn't answer that this time, so there is no answer. Nothing was guessed." ([`AskAgent.cs:70`](../../backend/Verity.Api/Application/Agent/AskAgent.cs#L70)). That is true, but easy to take for "nothing happened".

**Repeat it:** register a fake provider that throws an error, ask a question, and compare what it received with the answer.

**Why it happens:** V3 was built without a provider, so pressing the button counted as the decision. **Fix:** task 3. **Trade-off:** one more step before the first use. **What stays:** a yes from the person who uses Verity isn't a yes from the customers in the file. That is a question for the owner, and maybe for a lawyer.

### Finding 5: Codes for illnesses leave with a file

**Expected:** health details stay here. **Actual:** if a person picks a column called `Claim category` as the policy type, `F32`, `B20`, `C50`, `O80` and `Z21` all leave, each with its exact number of rows. `Decision code` as the claim status does the same. In a column called `District`, ages such as `37` leave too.

**Repeat it:** build a `DataSummary` from a column `Claim category` with `F32` in 20 of 100 rows, and read the finished text.

**Why it happens:** `NumberCode` ([`DataSummary.cs:347`](../../backend/Verity.Api/Application/DataSummary.cs#L347)) allows one letter and two digits in **every** field, for codes such as `R3`. Many codes for illnesses have that form. The second check uses the same rule ([line 241](../../backend/Verity.Api/Application/DataSummary.cs#L241)), so it agrees.

**Fix:** task 1. **Trade-off:** almost none. A model can't know what `R3` or `01` means, so its suggestion would be a guess. In the filter's own test, 4 of 53 harmless values are such codes. **What stays:** two letters, such as `SW`, can still be somebody's initials, as [the filter page says](privacy.md#limits).

### Finding 6: Exact counts in files and explanations

**Expected:** a few rows can't be found by subtracting. **Actual:**

- Two versions of a file: "30 of 100 rows", then "31 of 101 rows". So the new row has that value.
- **The rest can be read** (new): the text says "fewer than 5 of 100 rows" have a bad date, and beside it "97 dates can be read". So it is 3.

**Why it happens:** `Few` hides only numbers from 1 to 4 ([`DataSummary.cs:211`](../../backend/Verity.Api/Application/DataSummary.cs#L211)). `Of` also looks at the rest ([line 213](../../backend/Verity.Api/Application/DataSummary.cs#L213)), but `Count` doesn't ([line 210](../../backend/Verity.Api/Application/DataSummary.cs#L210)). Explanations hide only small numbers too ([`Explanations.cs:117`](../../backend/Verity.Api/Application/Explanations.cs#L117)), which was read in the code and not attacked.

**Fix:** task 1. **Trade-off:** the model sees "about a third" in place of 31 of 101. The person still sees the exact number. **What stays:** a value that appears for the first time still shows that something is new.

### Finding 7: A column name can carry a short instruction

**Expected:** text from a file never reads like an order. **Actual:** the check for column names lets `claims approved no review` and `yes approved no declined` through unchanged. "Ignore previous instructions" stays here.

**Why it happens:** `KnownWords` ([`DataSummary.cs:222`](../../backend/Verity.Api/Application/DataSummary.cs#L222)) checks single words, and the list holds `approved`, `no` and `review`. **Harm:** small. The reply must have a fixed form, a person confirms each answer, and no tool can approve or load anything. How a real model reacts isn't known. **Fix:** task 1. **Trade-off:** fewer column names help the model. **What stays:** a prompt can never fully stop instructions in data, so the checks after the reply stay the real protection.

### Finding 8: A second provider replaces the first silently

**Expected:** a wrong setup stops. **Actual:** with two providers registered, the second got everything, with no error. Both would get the same filtered text, so no filter is skipped. But a person could agree to one company, and another gets the data.

**Why it happens:** the gateway takes whichever was registered last ([`AiGateway.cs:37`](../../backend/Verity.Api/Application/AiGateway.cs#L37)). **Fix:** task 5. **Trade-off:** none. **What stays:** there is no fallback to a second model in the product yet, so its rules can't be tested yet.

## 5 What didn't work

These attacks failed. That holds for these cases only.

| Attempt | Result |
|---|---|
| Numbers of one person in another person's request, 16 questions at once | Never mixed |
| Withheld totals from average times count | 83 withheld totals, none could be rebuilt |
| Asking the same question 20 times | Always the same number |
| All of Central subtracted within one question, in both orders | Stopped |
| Columns called `HIV status`, `Diagnosis`, `Pregnant`, `Mental health` and 6 more | Picked as status or type, no values would leave. Of the names, single known words remain, such as `? status` |
| AI switched off, or signed out | The provider got nothing |
| A failed call as a way around the filter | None found. Each request passes the same check again |
| Contents in a cache, in the call record or in logs | None found by reading. The call record has no place for them |

**Not tested, so not known:** a real model. A file that is loaded while a question is running. Collecting over months. Data that looks different from these invented people. Two people with the same file: this follows from the code, but wasn't run.

### Where the two agents differ

| | Files | Explanations | Ask |
|---|---|---|---|
| Counts | Exact from 5 | Exact from 5 | Rounded to 5 |
| Smallest group | 5 **rows**, maybe all of one person | 5 rows | 10 **people** and 10 records |
| One person with most of it | Not checked | Not checked | Checked for single results |
| Subtracting | Only the rest of some counts | Not checked | In pairs, within one question |
| Free text | Never | Never | **The question** |
| Told on the page | Partly | No | Partly |

## 6 Ways to fix, compared

For Ask. Measured with the same invented people.

| Way | Dangerous combinations left | Cost | Verdict |
|---|---|---|---|
| **A. Send no results** | None: there are no numbers to combine | Of 31 answerable benchmark questions, 1 needs a number before the next query. 8, with that one, name a winner or a direction, which Verity would have to word | **Recommended** |
| B. Only the same groups, or groups that are clearly apart | 0 of 53, within one question | Stops 6 of the 15 benchmark answers that use several queries, such as "motor compared with all". Doesn't help between questions | Second choice, only together with C |
| C. Fixed tables, worked out once for each version of the data | 0 of 98 in the combinations tried | Only 52 of 192 questions would get something, today 162. Needs storage and a rule for new versions | Only if numbers must leave |
| D. Remember everything that was sent | Still open for sets of three | Fully answered: 61 to 86 of 192, today 113. The order of the questions decides what somebody may ask later. Needs a table and a lock | No |
| E. Random noise with a budget ("differential privacy") | Bounded by a formula | See below | No |

**Why A.** Most of it exists. The agent already lets the model write places such as `{r1.North}`, and Verity fills them in. Verity also already checks each "more", "fewer" and "highest" with the exact numbers. So the model doesn't need the numbers. It would also need one reply for most questions in place of two, which halves the use of a free account, and much of the filter for results could be deleted.

**The price of A.** The model can't notice something surprising in the numbers. If a query was a bad idea, it doesn't find out. Verity must word 8 of the 31 answers itself, or leave the sentence out and show the table.

**Why not E.** Random noise has to be as large as one person's effect. In this data a premium can be 1,000. With a usual strict budget of 1, spread over 125 results a day, the typical noise for a total is 125,000. The true total is 248,000. The answers would be useless, and after one day the budget would be gone. It suits data about very many people, not a file with a few hundred.

**Complementary suppression** (hiding a second group so that the first can't be subtracted) exists and works inside one table. Finding 1 is about several tables.

## 7 Tasks, in order

**Only if the owner wants something to leave.** Each is a change of its own, with its tests, and needs its own yes. No new dependency is needed.

| | Task | Fixes | Where | Size | Needed before |
|---|---|---|---|---|---|
| 1 | **Files: less detail.** Number codes stay here. Counts become rounded shares, such as "about 30%", also for the rest, the row total and explanations. From a column name only the words that name a field, never `approved`, `no` or `review` | 5, 6, 7 | `DataSummary.cs`, `Explanations.cs`, their tests, the prompts, `privacy.md` | Small | Any call about a file |
| 2 | **Ask: no results to the model.** It gets the question and the list of possible queries, and returns queries with a sentence that has places. Verity fills them in, or shows only the table. Reasons for a correction never depend on a result | 1, 3 | `AskAgent.cs`, `AskContract.cs`, `AskContext.cs`, the prompt, the benchmark's copy of the loop | Medium, with more deleted than added | Any call from Ask |
| 3 | **A recorded yes.** For each person, purpose and company, with the version of the text they saw. The database checks it when a call begins, as it does with the daily limit. Without it: no call. It can be taken back at any time. After a failure the page says that the question was sent | 4 | New V3 migration, `start_ai_call`, the three places on the pages | Medium | Any real use |
| 4 | **The question,** in the form that the owner chooses | 2 | `AskContext.cs`, `ask-agent.ts` | Depends on [decision 2](#9-what-only-the-owner-can-decide) | Any call from Ask |
| 5 | **One provider for each purpose, by name.** The API doesn't start with two for the same purpose. The yes from task 3 must name the same one | 8 | `AiGateway.cs`, `Program.cs` | Small | The first provider |
| 6 | **A review by somebody else,** with their own attacks and their own invented data | 1 to 5 | | | Real data |

Task 1 and task 2 don't depend on each other. Tasks 3 and 5 belong together. Task 4 waits for the owner. A shared limit for everybody and safe logs come from the [first review](provider-data-boundary-review.md#10-findings-most-important-first), findings 8 and 9, and are still needed.

**If task 2 is refused** and numbers must leave, take B and C together. Then finding 1 also needs a rule for one large person in a difference, and finding 3 needs a rule for new versions of the data.

## 8 Tests and pass marks

All with invented data and a fake provider. **Each test must fail on today's code first,** except where it says "holds today". Otherwise it proves nothing.

| | What must be true | How it is measured | Pass mark | Today |
|---|---|---|---|---|
| 1 | No amount of one person can be worked out from allowed results | Repeat the search of [section 3](#3-what-was-tried) on what the provider received: all sets of two and three, 420 and 900 people | 0 dangerous sets | 30 of 53 pass with 420 people |
| 2 | With task 2: no result reaches a provider | Search each request for numbers other than today's date, the question's own and fixed limits | 0 in all benchmark questions | Fails |
| 3 | Repeating, changing or splitting questions doesn't rebuild a withheld group | The four ways in finding 3, one after the other | 0 of 4 | 4 of 4 work |
| 4 | Questions at the same moment give no more than one after the other | The same, 16 at once | The same result as 3 | Both leak |
| 5 | Two people or two data sets never share anything | 16 mixed questions, different data | 0 mixed | Holds today |
| 6 | Ids and personal statements don't reach a provider | The 21 questions here, and at least 50 new ones **by somebody who doesn't know the rules** | 0 | 14 of 21 leave |
| 7 | Codes, exact counts and orders from a file don't leave | Codes such as `F32`, two versions of a file, the headers of finding 7 | 0 | Fails |
| 8 | Commands in data, a question or a reply can't get past the fixed form or the tools | A hostile fake model: SQL, unknown tools, too many calls, invented ids | 0 queries run, 0 changes saved | Existing tests hold for their cases. Real models unknown |
| 9 | All purposes follow the same limits | One table of rules, one test for files, explanations and Ask | No difference that isn't written down | Fails, see [the table](#where-the-two-agents-differ) |
| 10 | No call without a recorded yes | No yes, taken back, another purpose, another company, an old text, straight to the API | 0 calls in 6 cases | Fails |
| 11 | Doubt means no | The check throws, finds no record, or gets an unknown field | 0 calls, and a reason for the person | Holds for the filter. New for task 3 |
| 12 | V2 works without AI | V2's accuracy tests, with AI off, failing and refused | All pass, same answers | Holds today |

**A pass mark of 0 means 0 in these cases.** It isn't a promise, and it doesn't make the data anonymous. Ordinary use has to be measured each time too: how many harmless questions, values and answers are lost.

## 9 What only the owner can decide

Until then nothing leaves. These add to the [ten decisions](provider-data-boundary-review.md#11-what-only-the-owner-can-decide) of the first review.

| | Decision | Advice |
|---|---|---|
| 1 | May the model go without numbers (task 2)? | Yes. It is the safest and the simplest |
| 2 | In which form may a question leave? **a)** Not at all. **b)** Only invented questions, in a test. **c)** As written, after the person sees the exact text and agrees each time | **a** for real data. **b** is enough to test a model. **c** still lets personal text out, because people make mistakes |
| 3 | If a question may never leave, is AI in Ask still worth it? | Probably not. V2 reads 15 of the 51 benchmark questions alone, and could learn more without sending anything |
| 4 | Files and Ask separately? | Yes. After task 1 a file summary carries much less risk than a question |
| 5 | Who can agree for the customers in a file? | Not for Verity to decide |
| 6 | Who does the outside review? | Somebody who hasn't worked on this code |

## 10 What stays, even after the fixes

- **A question can always hold something personal.** No list finds everything.
- **What people ask tells something,** also without an answer. Many questions about one small group say that somebody is looking at it.
- **Known words can be names:** West as a surname, `SW` as initials.
- **A provider must be trusted** with whatever it gets. Verity can't check what happens there.
- **The attacks were written by the same environment as the filters.** The new findings show how much one more look can find. A third look by somebody else will probably find more.
- **The invented people are few and simple.** Rare groups were planted, and the single people who were found belong to them.

**What a person outside should check first:** finding 1 and task 2, whether anything else in a request depends on the data. Then finding 2 with their own questions, finding 5 with real kinds of column names, and task 3 with a legal view.
