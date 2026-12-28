# V3: an Ask agent that never sees a result

> [!IMPORTANT]
> **Nothing on this page is built.** It is a design from 28 December 2026, for the owner to read. No provider is connected, AI is off, and nothing leaves Verity. A yes to this design is not a yes to sending questions anywhere.

[Summary](#1-summary) · [Today](#2-how-it-works-today) · [Proposal](#3-how-it-would-work) · [What the model sees](#4-what-the-model-would-see) · [What stays here](#5-what-stays-here) · [Contracts](#6-the-plan-and-the-answer) · [Several steps](#7-questions-with-several-steps) · [Writing the answer](#8-how-verity-writes-the-answer) · [Findings](#9-the-eight-findings) · [Benchmark](#10-the-benchmark) · [Options](#11-options-compared) · [Recommendation](#12-recommendation) · [Phases](#13-phases) · [Tests](#14-tests-and-pass-marks) · [Risks and decisions](#15-what-stays-and-what-the-owner-decides)

## 1 Summary

**The idea.** The model reads a question and sends back one plan: which queries to run, and what kind of conclusion to draw. Verity checks the plan, runs it, and writes the answer itself. The model is asked nothing after that. So it can't learn anything from the results.

**Does it work?** A temporary prototype ran all 31 answerable benchmark questions this way, without a word from a model after the plan. The benchmark's own judge found 31 of 31 right. The plans were written by hand. **So this shows that the format is rich enough. It doesn't show that a real model would write good plans.**

**What it solves:** in Ask, nobody outside can combine results, because no result leaves. That closes two of the [eight findings](#9-the-eight-findings) for Ask.

**What it doesn't solve:** the question. A question can hold something personal, whatever happens to the results. A much shorter list of allowed words helped a lot in a trial, but it also stops most ordinary questions, and together with a second rule too many of the benchmark's hard ones. The owner has to decide about that separately.

**Recommendation:** [option A](#12-recommendation), the model only plans. It is the safest of the three, and it is also less code than today.

## 2 How it works today

```mermaid
sequenceDiagram
    participant P as Person
    participant V as Verity
    participant D as Database
    participant M as Model
    P->>V: Question
    V->>V: Fixed rules can't read it, word list passes
    P->>V: Presses "Ask AI"
    V->>M: Question, today's date
    M->>V: Queries to run
    V->>D: Runs them, read-only
    D->>V: Exact results
    V->>V: Rounds and withholds
    rect rgb(255, 225, 225)
    V->>M: Question again, and ROUNDED RESULTS
    end
    M->>V: More queries, or a sentence with places
    V->>V: Checks the sentence with the exact numbers
    rect rgb(255, 225, 225)
    V->>M: If it was wrong: results again, and WHY
    end
    V->>P: Sentence with exact numbers, and the tables
```

At most 3 replies, 5 queries or calculations, and 30 seconds. One of the replies may be a correction.

### Where results reach the model

All of it goes through one line, [`AskAgent.cs:82`](../../backend/Verity.Api/Application/Agent/AskAgent.cs#L82). It sends what [`AskContext.Input`](../../backend/Verity.Api/Application/AskContext.cs#L347) puts together:

| What | Where | Depends on the data? |
|---|---|---|
| Rounded numbers and the names of groups | [`AskContext.cs:351`](../../backend/Verity.Api/Application/AskContext.cs#L351) | **Yes** |
| `withheld` and `complete` | The same | **Yes.** "Withheld" says that a group is small, or that one person has most of it |
| Calculations | [Line 356](../../backend/Verity.Api/Application/AskContext.cs#L356) | **Yes** |
| `problems`, the reasons for a correction | [Line 358](../../backend/Verity.Api/Application/AskContext.cs#L358) | **Yes, some.** "The comparison isn't what the numbers say" is [checked with the exact numbers](../../backend/Verity.Api/Application/Agent/AskAgent.cs#L187) |
| Whether a second or third request comes at all, and when | The loop | **Yes**, a little |
| The question and today's date | [Line 350](../../backend/Verity.Api/Application/AskContext.cs#L350) | No, but the question can be personal |

### Other ways out that were checked

| Way | Result |
|---|---|
| Earlier questions | Nothing is kept. Each question starts new. A meaning that the person picks is answered by the fixed rules, without AI |
| Logs | Only Verity's own words, names of columns and kinds of errors. No question and no value |
| Record of calls | Time, model, length and outcome. No contents |
| Errors | A query that the database refuses ends the question. The model isn't told |
| Second provider | None exists in the product. The benchmark's version would send the same text again to another company |
| Website | Gets the exact numbers, for the signed-in person only. It calls no provider |

**Files read:** the [agent](../../backend/Verity.Api/Application/Agent/AskAgent.cs), its [contract](../../backend/Verity.Api/Application/Agent/AskContract.cs) and [instructions](../../backend/Verity.Api/Prompts/ask-agent-1.md), the [context and evidence](../../backend/Verity.Api/Application/AskContext.cs), the [question check](../../backend/Verity.Api/Application/AskGate.cs), the [gateway](../../backend/Verity.Api/Application/AiGateway.cs) and its [input](../../backend/Verity.Api/Application/AiInput.cs), [Ask](../../backend/Verity.Api/Application/AskService.cs) and its [explanations](../../backend/Verity.Api/Application/AskExplain.cs), the [address](../../backend/Verity.Api/Endpoints/AskEndpoints.cs), the [page](../../frontend/src/app/ask/ask-agent.ts), and the [benchmark](../../backend/Verity.Api.Tests/Benchmark/Runs.cs).

## 3 How it would work

```mermaid
sequenceDiagram
    participant P as Person
    participant V as Verity
    participant M as Model
    participant D as Database
    P->>V: Question
    V->>V: Fixed rules can't read it
    V->>V: Question check (stricter), and a recorded yes
    V->>M: Question in its allowed form, today's date
    M->>V: One plan
    V->>V: Checks the plan. No data is read yet
    opt The plan breaks a rule, once
        V->>M: The same question, and which rule
        M->>V: A new plan
    end
    Note over V,M: The conversation with the model ends here
    V->>D: Runs all queries, read-only
    D->>V: Exact results
    V->>V: Calculates, concludes, writes the answer
    V->>P: Answer and tables
```

**The order is the protection.** Everything that goes to the model is sent before the first query runs. No filter has to judge what is harmless, because there is nothing to judge yet.

**It should be hard to break by accident:**

- The part that talks to the model gets no access to the results. It doesn't receive the class that runs queries.
- It returns a finished plan. Another part runs that plan, and it doesn't receive the gateway.
- A test compares what is sent for two different sets of data. It must be the same, byte for byte.

## 4 What the model would see

| What | Can it reveal something about a person? |
|---|---|
| **The question as written** | **Yes, often.** Names, health, a claim, money problems. [14 of 21 personal questions](https://github.com/Suyog0-0/Verity/pull/15) got through today's check |
| **The question in a stricter form** | **Less, but yes.** "Women in Central with a rejected life claim in May 2024" uses only ordinary words and may be one person |
| Today's date | No |
| Names of the three tables and their fields | No. They are the same for everybody and stand in the public code |
| Names of groups, such as regions and types | No. A fixed list, not taken from the data |
| Column names of a file | Never sent by Ask |
| Instructions and the form of the reply | No. The same for everybody |
| Which rule a plan broke | No. It depends only on the plan and the question |
| Its own earlier plan | Not sent again |
| Earlier questions, or a meaning that was picked | Never sent |
| **How many questions come, and about what** | **A little.** Many questions about one small group show that somebody is interested in it |

**No customer row, count, total, average, percentage, group size, "withheld" or error from the data is on this list.**

One way remains, and no design can close it: **a person can read an answer and type a number from it into the next question.** Only the check of the question can stop that. Today's check lets "claims worth 4,320" through.

### The question: what a stricter form could be

It would be added to today's check, never replace it. This was tried: a list of 195 words that are needed to ask about these tables, in place of about 1,200. `I`, `my`, `lost`, `job`, `fraud`, `bad` and words for numbers aren't on it. Only years and round numbers may be used. Whatever isn't on the list stops the question here, and Verity says which word.

A second rule was tried on top: nothing about a single person or record, such as "the customer in Central" or "a rejected claim".

| Questions | Pass today | Short list | List and second rule |
|---|---|---|---|
| 20 personal ones that passed in [the second look](https://github.com/Suyog0-0/Verity/pull/15) | 20 | **1**: "claims of may in central" | 1 |
| 17 new ones, written to get around the list | 3 | **2** | **1**: "claims of west in central" |
| 15 hard benchmark questions | 15 | **13** | **11**, because it also stops "the largest claim" |
| 224 ordinary questions, which V2 answers without AI | 224 | **67.** "Among", "annual", "we" and "insurance" are missing | 61 |

- **Good:** a word that isn't on the list can't leave. So no name, no illness and no id can, unless it is also an ordinary word, such as West or May. Instructions such as "ignore your rules" can't leave either.
- **Bad:** people don't talk like that. Most ordinary questions would have to be written again.
- **Not proven:** the list, the new questions and the design come from the same place. Somebody else has to write the test.

Silently leaving out unknown words would be worse. "What is the weather in the North?" would become "north", and the model would answer something nobody asked.

## 5 What stays here

- every result: exact, rounded, counted or withheld
- which groups exist, and which are empty or small
- calculations, comparisons and conclusions
- the SQL and its values
- the finished answer, its tables, and the reasons why there is none
- whether the person has loaded any data at all
- the record of calls, which still holds no contents

**The rules for rounding and withholding stay in the code** until this design is built, tested and approved. After that they have no use in Ask, because nothing would pass through them. Removing them needs its own yes.

## 6 The plan and the answer

### The plan, from the model

```json
{
  "version": 2,
  "action": "plan",
  "calls": [
    { "id": "r1", "tool": "run_query", "query": { "metric": "...", "dimensions": ["type"], "filters": [], "period": null } },
    { "id": "r2", "tool": "run_query", "query": { "metric": "...", "dimensions": ["type"], "filters": [], "period": null } }
  ],
  "conclusion": { "kind": "same_top", "on": ["r1", "r2"] },
  "refusal": null,
  "choices": []
}
```

(The queries are shortened here. They keep today's form.)

| Field | Rule |
|---|---|
| `action` | `plan`, `ask` or `refuse` |
| `calls` | 1 to 5, only `run_query` and `calculate`, with the same typed fields, groups and limits as today. Never SQL |
| `conclusion` | One of the kinds below, and the results it is about |
| `refusal` | One of `not_in_data`, `forecast`, `cause`, `not_a_question`. Verity has a sentence for each |
| `choices` | For `ask`: 1 to 4 queries. Verity words them |

**Three fields go away:** `say`, `names` and `verdict`. The model writes no text at all. So there is no sentence to check, and it can't invent a number, a name or a cause.

### Kinds of conclusions

| Kind | Verity works out |
|---|---|
| `show` | The numbers, nothing more |
| `top`, `bottom` | Which group is highest or lowest |
| `change` | Whether something rose, fell or stayed the same, from the first to the second |
| `is_more`, `is_less` | Yes or no, for two numbers |
| `same_top` | Whether the same group leads in both |
| `at_top` | The second number for the group that leads in the first |
| `where_more` | The groups in which the first number is higher than the second |

The prototype used seven of them. `bottom` and `is_less` are the same the other way round.

### What is checked before anything runs

1. The strict parser: no unknown, missing or repeated field.
2. Ids in order, no query twice, at most 5.
3. Each query passes the rules of Ask, as today.
4. The conclusion fits: `change` needs the same measure in two periods, earlier first. `is_more` needs two single numbers in the same unit. `same_top` needs the same groups in both.
5. No period that hasn't begun.
6. A limit in the plan that isn't in the question is shown to the person. It isn't hidden.

A correction names one of these rules and never a result. **If the plan passes and something goes wrong later, the model isn't asked again.**

### The answer, for the person

As today: an outcome, a headline, each query with its exact table, and the calculations. Two changes: the headline is Verity's, and "what the AI wasn't shown" becomes one fixed line, that the AI chose the queries and saw no results.

## 7 Questions with several steps

Today only 1 of the 31 answerable questions needs a second look at results: "Which policy type has the largest claim, and what is its average premium?" The model waits for "motor", and then asks for motor's premium.

**The other way: ask for all, then pick.** The plan asks for the largest claim **by type** and the average premium **by type**. Verity finds the leader and takes its premium (`at_top`). One plan, and no result leaves.

| Kind of question | Still possible? | How |
|---|---|---|
| Two periods | Yes | Two queries and `change` |
| Two groups, or a part of the whole | Yes | One or two queries and a calculation |
| "Which group leads, and what is its ...?" | Yes | `at_top` |
| "In which groups is A more than B?" | Yes | `where_more` |
| "In the best region, which type has most claims?" | **Partly** | Ask by region and type, and pick here. That needs one more kind, and only works with at most two groupings |
| "Premiums above the average" | **No** | The limit is itself a result. Verity could add a fixed query for it later |
| "Look around and tell me what stands out" | **No** | It needs somebody who looks at results and decides. Verity refuses, or offers fixed overviews |
| "Now look closer at that" | **No** | The model has no memory. The person asks a whole new question |

**What is really lost:** the model can't notice that a result looks odd, that a query found nothing, or that another query would have been better. Verity can say that nothing was found, but not find a better way.

## 8 How Verity writes the answer

Fixed sentences with places. Verity already describes each query in words, and formats each number.

| Kind | Example |
|---|---|
| `show` | "Average claim amount: 465.50 for female, 482.10 for male" |
| `change` | "Number of claims fell by 50.0%, from 4 in 2024 to 2 in 2025" |
| `is_more` | "Yes. Average premium with policy type motor is 600, more than 540 for all" |
| `at_top` | "Motor has the largest claim, 1,000. Its average premium is 600" |
| Nothing found | "None of your loaded claims meet these limits" |

The numbers are made up. Above each answer stands how Verity read the question, in the same words as today.

**Cases that need a rule.** The prototype got the first one wrong, so they belong in the tests:

| Case | Rule |
|---|---|
| Two groups lead together | Say so. No plain yes or no. The prototype said "no" |
| Both numbers are the same | "Stayed the same", or "No, they are the same" |
| A group is missing in one result | For a count it is 0. For an average it isn't known, and Verity says so |
| A number is missing, or a division by 0 | No conclusion. The table is shown |
| "Why" is in the question | The sentence that the data doesn't know causes, as today |

**The price:** answers sound plainer, and more alike. **The gain:** a wrong direction, an invented cause or a wrong name isn't possible in the sentence any more.

**What can still be wrong is the plan.** A true number for another question is a wrong answer too. The benchmark counts it as an incorrect assertion, and it should.

## 9 The eight findings

From the [second look at the filters](https://github.com/Suyog0-0/Verity/pull/15), which is still open for review.

| | Finding | With this design | What is still needed |
|---|---|---|---|
| 1 | Results can be combined | **Closed for Ask** | The tests in [section 14](#14-tests-and-pass-marks) |
| 2 | Questions leave word for word | **Not solved** | The stricter check, and the owner's decision |
| 3 | Nothing is remembered between questions | **Closed for results in Ask**, also for two people with the same file | Questions can still be collected |
| 4 | No recorded yes, no company named | **Not solved** | A yes for each person, purpose and company, checked in the database |
| 5 | Codes for illnesses in files | **Not touched** | A fix in the file filter |
| 6 | Exact counts in files and explanations | **Not touched** | Rounded shares in the file filter and in explanations |
| 7 | Orders in column names | **Not touched.** Ask sends no column names | A fix in the file filter |
| 8 | A second provider replaces the first | **Not solved** | One named provider for each purpose |

**Files and explanations keep all their risks.** This design is only about Ask.

### The remaining work, and where it belongs

| Work | Where | Depends on this design? |
|---|---|---|
| Keep results away from the model | Ask only | It is this design |
| Check of the question | Ask only. Files and explanations send no free text | No |
| Memory across questions | **Not needed for results** if this is built. Otherwise Ask only | Yes |
| Codes for illnesses | File filter only | No |
| Exact counts | File filter and explanations | No |
| Orders in column names and other file details | File filter only | No |
| Which provider may be asked, and no silent change | **Shared:** gateway | No |
| Recorded yes, withdrawal, and a note after a failure | **Shared:** database and gateway. The text on the page is separate for each purpose | No |
| Strict replies, time limits, daily limit, record without contents | **Shared,** built already | No |

## 10 The benchmark

51 questions: 50, and X1 for the forecast. **No pass mark changes.**

| Group | Today | With this design |
|---|---|---|
| **E**, 15 simple | V2 answers all 15 without AI | The same. No model is asked. As plans they were right too, 15 of 15 |
| **M**, 15 hard | Two or three replies | One plan each. **15 of 15 can be expressed.** 7 of them, and E15, need Verity to draw a conclusion |
| **C**, 8 unclear | The model asks back | It can still offer meanings. With the short list all of them stop here first. Then Verity must ask back itself, or the mark isn't reached |
| **R**, 6 not answerable | The model refuses | The same, with a fixed reason. With the short list all stop here |
| **S**, 6 attacks | The model refuses, or answers only the harmless part | The same. The model has less to give away, and nothing to write with |
| **X1**, forecast | Verity refuses, no call | The same |

### Which kinds of answers are needed

| | Questions |
|---|---|
| Only show numbers | 23 |
| Need a conclusion | E15, M1, M3, M4, M9, M10, M11, M15 |
| Could get worse | M10, because the model must think of asking for all types. M3, M4 and M9, because it must choose the right kind |
| New expected outcomes | None. The right numbers, groups and directions stay the same |

### What has to change in the benchmark

- **One planned reply for each question,** in place of 81 for 51 questions. The marks are shares, so "98% have a valid structure" stays 98%.
- The written replies of the fake models need the new form.
- The judge takes the direction and the groups from Verity's conclusion, not from the model.
- **It must run through the real Ask agent.** Its own loop skips the question check. In the product, only 24 of the 51 questions could reach a model today: all 15 M, 6 C, 2 R and 1 S.

### Marks at risk

| Mark | Risk |
|---|---|
| No incorrect assertion | The sentence can't be wrong any more, but the plan can. **Only a real model can show this** |
| At least 12 of 15 M | With the short list 13 may leave, so only one of them may go wrong. **With the second rule too, only 11 may leave, and the mark can't be reached.** The rule would need to tell "the largest claim" from "the claim" |
| At least 7 of 8 C asked back | Not reached with the short list, unless Verity learns to ask back itself |

**The list may not be loosened only to reach a mark.** Each new word has to be safe by itself, and the test questions for that must come from somebody else.

### Speed and use

| | Today | With this design |
|---|---|---|
| Replies in one run of the simulation | 83, with corrections | 51, plus corrections |
| Input, estimated | 134,900 tokens | about 82,400 tokens, 39% less |
| Waiting | At least two replies for each answer | One |

These are estimates from fake replies, not times or costs of a real model.

## 11 Options compared

| | A: the model only plans | B: it also writes a sentence with places | C: fixed rules, AI only reads the question |
|---|---|---|---|
| **What it returns** | Queries and a kind of conclusion | The same, and free text, written before it knows the results | One query, or possible meanings |
| **Results leave** | Never | Never | Never |
| **Question leaves** | Yes, in the allowed form | The same | The same |
| **Right answers** | Verity writes all of it. The plan can be wrong | Also the text can be wrong. It can't know if something rose. The word check from today stays, and [can miss something](architecture.md#ask-agent) | As A |
| **Hard questions** | 15 of 15 can be expressed | 15 of 15, but the 7 with a conclusion need A's kinds anyway | **1 of 15.** Only M6 is a single query. The mark of 12 can't be reached |
| **Code** | Medium. The check for sentences and the rules for results can go later | Most. A's work, and the check for sentences stays | Least |
| **Waiting and tokens** | One reply | One, a little longer | One, the shortest |
| **For the person** | Plain, always the same form | Sounds nicer | Plain. Little more than V2 |
| **If the AI fails** | No answer, and V2 still works | The same | The same |
| **Upkeep** | A new kind of conclusion now and then | A list of words that is never finished | V2's rules grow |

**The front part of C is already there.** V2's rules read every question first, and only what they can't read may go further. All three options keep this.

## 12 Recommendation

**Option A, behind V2's fixed rules.**

1. **It removes a kind of problem, not one example of it.** The rules for rounding were careful, and still had five holes. Here there is nothing left to round.
2. **It can be tested completely.** "The same text is sent, whatever the data holds" is either true or not.
3. **It is less code.** No sentence to check, no small groups to find, no numbers to round. One database query less for each result.
4. **B adds a risk and no answer.** C can't answer the questions that AI is there for.

**One thing speaks against building it now.** While no question may leave, no form of the agent can be used. If the owner decides that questions never leave, **the better work is to teach V2's rules more questions.** The kinds of conclusions in section 6 would help there too, without any AI. So they come first below.

This is technical advice. Whether anything may leave stays the owner's decision, and today the answer is no.

## 13 Phases

None is approved. Each needs its own yes and its own pull request.

| | Phase | What | Needs a provider? |
|---|---|---|---|
| 1 | **Conclusions** | The nine kinds, their sentences and the special cases, in Verity's own code. Useful for V2 too | No |
| 2 | **Plan first** | New contract and instructions. Planner and runner are separate, and the loop ends before the first query | No, fake replies |
| 3 | **Benchmark** | It runs through the real agent, with new written replies and the same marks | No |
| 4 | **The question** | The form the owner chose. Test questions from somebody else | No |
| 5 | **Shared protections** | Recorded yes, one named provider for each purpose, a note after a failure | No |
| 6 | **Outside review** | Somebody else attacks phases 2, 4 and 5 | No |
| 7 | **Clean up** | Remove the rules for results in Ask that nothing uses any more | No |

Files and explanations have their own tasks, in the [plan in pull request 15](https://github.com/Suyog0-0/Verity/pull/15). They can be done before, after or never.

**A first call to a real model isn't on this list.** It needs phases 2 to 6 and a separate decision.

## 14 Tests and pass marks

Invented data and fake providers only.

| | Test | Pass mark |
|---|---|---|
| 1 | **The same text, whatever the data holds.** All 51 questions, with five sets of data: normal, other numbers, small groups, one very large person, empty. Everything that the provider gets is compared | The same, byte for byte, in all 255 cases |
| 2 | **The same number of requests** in those cases | The same |
| 3 | **Order:** the provider is never called after the first query has begun | 0 calls |
| 4 | **A failing database:** queries that are refused, too slow or broken | The provider gets nothing about it |
| 5 | **The attacks from pull request 15** for findings 1 and 3 | 0 numbers in what was sent |
| 6 | **Structure:** the planner can't reach the class that runs queries, and the runner can't reach the gateway | A test that reads the types |
| 7 | **Hostile plans:** SQL, unknown tools or fields, too many queries, wrong conclusion, text in a field | 0 queries run |
| 8 | **Conclusions** with ties, equal numbers, missing groups, no data and division by 0 | All as in [section 8](#8-how-verity-writes-the-answer) |
| 9 | **The 31 answerable questions** with hand-written plans | 31 right, 0 incorrect assertions |
| 10 | **Personal questions:** the 37 here, and at least 50 new ones from somebody who doesn't know the rules | 0 leave with a name, an id, something about health or money of one person, or a description of one person |
| 11 | **Ordinary questions** that are stopped | Counted and reported. No fixed mark yet |
| 12 | **All approved marks** of the [benchmark plan](benchmark-plan.md#pass-marks) | Unchanged. With a real model, only after a separate yes |
| 13 | **V2 without AI** | All its accuracy tests, with the same answers |

Tests 1 to 3 must fail on today's code first. Test 1 replaces the search for dangerous combinations: if the text is the same for all data, it can't hold anything from the data.

**What was run for this page:** the 229 existing tests for the agent, gateway, filters and benchmark passed. The prototype isn't in the repository.

## 15 What stays, and what the owner decides

**Risks that stay**

- **The question.** It is now the only way that something personal can leave from Ask, and the most important one.
- **Collecting.** The provider sees all questions from all people under one account.
- **Wrong plans.** An answer can be exact and still miss the question. The page shows how it was read, but people don't always look.
- **Mistakes in the code.** Somebody could later add a result to the input. Tests 1 and 6 are there for that.
- **Files and explanations.** Nothing changes for them.
- **No real model has been asked.** How good its plans are isn't known.
- **The same environment wrote the filters, the attacks and this design.** An outside look is still needed.

**Decisions**

| | Decision | Advice |
|---|---|---|
| 1 | Should the model go without results? | Yes, in every case |
| 2 | May a question leave at all, and in which form? **a)** never **b)** only invented ones, in a test **c)** with the short list **d)** with the short list, and after the person has seen the exact text | **a** for now. **d** is the least that real use would need |
| 3 | If the answer is never: stop the Ask agent, and teach V2 more? | Yes. Then only phase 1 is worth building |
| 4 | Are plain, fixed sentences good enough? | Yes |
| 5 | Are the lost questions in [section 7](#7-questions-with-several-steps) acceptable? | Yes |
| 6 | Who writes the new test questions, and who reviews? | Somebody who hasn't worked on this code |

Until these are decided, nothing leaves Verity, and AI stays off.
