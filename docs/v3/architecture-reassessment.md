# Why the AI failed, and what to change

> [!IMPORTANT]
> **No model was asked for this, and neither specialist has passed.** Everything here comes from the code, the saved replies and tests with invented data, on 31 December 2026. A test that passes shows that the code works. It doesn't show that a model answers well.
>
> **Tried since, the same day:** the second candidates were [compared with the old prompts](prompt-comparison.md). They did better with Gemma and GLM, and GPT-OSS got the most right. No model passed. The owner then asked to build them in, with AI off: [what was built](next-evaluation.md#what-was-built).

**In short:**

1. **Part of the failure was Verity's own.** Both tasks asked a model for much that Verity already knows, in forms that leave room for mistakes.
2. **No framework was the cause, and none is the cure.** V3 sends its prompts with its own code. LangChain was never part of that.
3. **Keep Verity's gateway, and make the two tasks smaller.** Both are [in the code](next-evaluation.md#what-was-built) now, switched off.
4. **One real gap is closed:** Ask accepted a plan about something else than the question.
5. **For messy files, the engine was the limit, not the prompt.** A better model couldn't have cleaned what no step can read. The engine knows [more steps](transformations.md) now, without AI.

[What went wrong](#what-went-wrong) · [How it works today](#how-it-works-today) · [Frameworks](#frameworks) · [The smaller contracts](#the-smaller-contracts) · [What the tests say](#what-the-tests-say) · [Prompts and versions](#prompts-and-versions) · [Recommendation](#recommendation) · [What needs a new yes](#what-needs-a-new-yes)

## What went wrong

### Data Preparation

| Seen | Cause | Whose |
|---|---|---|
| Gemma guessed `customer_id` | Verity kept the right column back, because its name, "Key", is on the list of private words. It then asked the model to choose among the others and didn't say that one was missing. **Every answer except "unclear" was wrong** | **Verity's** |
| GPT-OSS named the right column for `region` with a fact about another column | The facts were one flat list. The model had to connect facts, columns and questions by their numbers, and copy the right number back | **Both.** The rule was in the instructions, but the form allowed the mistake |
| `age` was left open | Two columns had exactly the same facts. "Unclear" was the right answer | Nobody's |
| `join_date` was left open by both | Two columns look like dates. Only the topics "opened" and "reported" tell them apart | The model's, and it is a hard one |
| Gemma repeated itself until it was cut off | The form asked for free text, a reason for each answer | **Both** |

In 24 of the 32 column questions of the benchmark, only one column fits the measurements. Verity can settle those itself, and still asks the model about every one.

`SuggestionCheck` asks for one fact about the chosen column, and lets further facts about other columns pass. The instructions say "at least one", so that is what was promised, and it stays as it is for `cleaning-suggestions-4`. The person sees only the facts about the chosen column, on the page and in the plan. The smaller contract has no evidence to get wrong.

### Ask

| Seen in GLM's replies | Cause | Whose |
|---|---|---|
| Fields filled in that must stay empty | One form for every query and calculation, so most of its fields don't apply most of the time. `ask-agent-3` didn't say which | **Verity's** |
| `premium` looked for in the wrong table | Table and field were two separate choices, so wrong pairs could be written | **Both** |
| Count and sum mixed up | The same: kind and field were separate choices | **Both** |
| A calculation of its own result, a query and a calculation in one step | The model had to number steps and connect them | **Both** |
| The same step twice, steps nobody needs | The model wrote the steps, although the question already decides them | **Both** |

**Can a model plan without the person's words?** Yes. It gets the question as a list of parts, such as "average", "premium", "by", "region". A few fixed rules turn those parts into a right plan for all 30 development cases. So the boundary isn't what failed, and **nothing more has to leave Verity**.

**The product asks AI less than it seems.** Verity's own rules already answer all 15 easy questions. The model gets only what they can't read.

## How it works today

LangGraph is in the Python worker, where it orders the steps of the preparation. It sends no prompt. The API writes the prompts and calls the provider through one gateway.

### Data Preparation

```mermaid
flowchart TB
    W["Prepare worker<br/>measures files, writes questions"] --> S["DataSummary<br/>private names out, columns become c1, c2"]
    S --> T["AiTalk<br/>one call, one correction, one second model"]
    P["Prompt file and form"] --> T
    T --> G["AiGateway<br/>switch, permission, limits, record"]
    G --> A["Adapter<br/>Cloudflare or Groq, not connected"]
    A --> C{"SuggestionCheck"}
    C -->|"wrong"| T
    C -->|"right"| D[("Suggestions")]
    D --> H{{"A person answers"}}
    H --> W2["Worker writes the plan from<br/>registered operations"]
    W2 --> H2{{"A person approves"}}
    H2 --> R["Sandbox runs it"]
```

| Place | Weak point |
|---|---|
| `DataSummary` | Hides a column without saying so. Facts aren't grouped by column |
| Form | One form for columns, values, dates, numbers and ids |
| Model | Repeats measurements that Verity already has |

### Ask

```mermaid
flowchart TB
    Q["Question"] --> R{"AskReader<br/>fixed rules"}
    R -->|"reads it"| V["Answer, no AI"]
    R -->|"can't"| O["AskOutline<br/>parts, limits kept back"]
    O --> P["AskPlanner"]
    P --> G["AiTalk and AiGateway"]
    G --> A["Adapter, not connected"]
    A --> C{"Contract.Check<br/>is the form right?"}
    C --> S{"Contract.Strays, new<br/>is it about the question?"}
    S --> B["AskFilters<br/>puts the limits back"]
    B --> X["AskRunner<br/>read-only queries, own arithmetic"]
    X --> E["Answer in Verity's words"]
```

| Place | Weak point |
|---|---|
| Form of a plan | 7,079 characters of nested steps, ids and empty fields |
| `Contract.Check` | Saw only the form. **Closed now** |
| Model | Builds steps that follow from the question anyway |

The gateway, permissions, limits, adapters, runner and approvals showed no fault, and weren't changed.

## Frameworks

Read on 31 December 2026, from the projects' own pages:

| | State | Python | .NET | What it is for |
|---|---|---|---|---|
| [LangChain](https://github.com/langchain-ai/langchain) 1.7.1 | Active, MIT | 3.11 or newer | None | Prompts, output parsing, agents |
| [LangGraph](https://github.com/langchain-ai/langgraph) 1.3.6 | Active, MIT | 3.11 or newer | None | Order of steps, saved state. Doesn't write prompts |
| [AutoGen](https://github.com/microsoft/autogen) 0.7.5 | **Archived on 20 November 2026.** No fixes, also none for security | 3.10 or newer | Not looked at | Several agents that talk |
| [Agent Framework](https://github.com/microsoft/agent-framework) 1.29.0 | Active, MIT. Microsoft's successor to AutoGen | 3.11 or newer | **Yes** | Agents and workflows |

### The same ten cases in each

The [prototypes](../../experiments/v3-frameworks/README.md) get the same instructions, input, form and hand-written replies. One reply of each case is right and seven are bad. A stand-in plays the model and stops at 6 requests.

**Six of the seven have a wrong form, 60 in all.** The seventh has the right form and a wrong meaning. Only Verity's own check can find that one, and no framework did.

| Way | Wrong forms let through | Requests for the 70 bad replies | Most for one question | Packages | Start | Memory |
|---|---|---|---|---|---|---|
| **A.** Verity, in .NET | **0** | Not measured here | Not measured here | 0 new | Not measured | Not measured |
| The same in plain Python | 0 | 70 | 1 | Pydantic | 0 s | 43 MB |
| **B.** LangChain, template and strict parser | 20 | 70 | 1 | 39 | 1.6 s | 88 MB |
| LangChain with its JSON parser | **60** | 70 | 1 | 39 | 1.6 s | 87 MB |
| LangChain agent, default settings | 10 | **320** | **6, stopped by the stand-in** | 39 | 2.1 s | 98 MB |
| LangChain agent, error handling off | 10 | 170 | **6, stopped by the stand-in** | 39 | 2.1 s | 97 MB |
| **C.** LangGraph, one question and one check | 0, by the same check as in plain Python | 70 | 1 | 38 | 1.0 s | 74 MB |
| **D.** AutoGen, one agent | 10 | 70 | 1 | 11 | 0.3 s | 48 MB |
| AutoGen, planner and reviewer | 0, by the same check as in plain Python | **140** | **2, also for a right reply** | 11 | 0.4 s | 48 MB |
| **E.** Agent Framework, one agent | 10 | 70 | 1 | 11 | 0.2 s | 55 MB |

- **The request was the same everywhere,** letter by letter. So a LangChain template can't make a model answer better by itself.
- **Hidden requests are the main risk.** LangChain's agent asks again by itself after a bad reply. Without its error handling it still did so when a reply wasn't JSON at all. Verity counts and allows each request, so nothing may ask behind its back.
- **What was let through:** a field written twice, by the parsing of LangChain, AutoGen and Agent Framework, and a reply inside a code block, by LangChain's parsers. LangChain's JSON parser doesn't check the form, and even repairs a reply that was cut off.
- **No connection was tried** by any of them. LangChain's tracing service was switched off.
- **Start, memory and time are from one run on one computer,** with several running at once. Take them as a rough size.

### Fit with Verity

| | Verity's gateway | LangChain | LangGraph | AutoGen | Agent Framework |
|---|---|---|---|---|---|
| Runs in the .NET API | Yes | No, needs a Python service | No, the same | Python was tried | Yes, 19 packages |
| Every request through the gateway | Yes | Only with an own model class and no agent | Yes, if a step calls it | Only with an own client | Only with an own client |
| Prompt versions | Files and [list](#prompts-and-versions) | Its hub is a hosted service | None | None | None |
| Finds a wrong meaning | Yes | No | No | No | No |
| Work to add it | None | High | High | **Ruled out** | Medium |
| What Verity would gain | | Nothing it lacks | Saved steps, which Ask doesn't have | Nothing | Workflows, if there are ever many steps |

**Where it could run:** a Python service beside the API would need hosting, a login between the two and a second place for keys. The existing workers have no AI key and shouldn't get one. Neither solves a problem that was found.

The .NET packages of Agent Framework were installed and counted. Its prototype is in Python, so nothing was built with the .NET version.

### LangChain once more

The owner asked for a second look, and not to judge LangChain by its parsers alone. So on 31 December 2026 its own [provider class](../../experiments/v3-frameworks/request.py), `langchain-openai` 1.8.11, was tried with the new prompts. **No request left the computer.**

**What it would send,** compared with Verity's request:

| Way to get structured output | Difference from Verity's request |
|---|---|
| `json_schema` | **None** in the body. It adds nine headers about the computer and the library |
| `function_calling` | The form goes along as a tool |
| `json_mode` | The form isn't sent at all |

**Why bad replies got through:**

| Bad reply | LangChain with `json_schema`, strict, form as JSON |
|---|---|
| In a code block, cut off, a field written twice | Handed over. Its JSON parser repairs what it can, and nobody is told |
| A field too many, one missing, or a name that isn't offered | Handed over. "Strict" is a wish to the provider. LangChain doesn't check the reply against it |
| Right form, wrong meaning | Handed over. Only Verity knows the question |

With the form as a Python class it does check fields and names. A field written twice and a code block [still got through](#the-same-ten-cases-in-each). So Verity's own check stays, whatever writes the prompt.

**Hidden requests:** with its default settings it sent 3 requests when the provider was busy. `max_retries=0` stops that.

**So one thing is left to test:** the examples as turns of a conversation, which LangChain's few-shot template writes. [`candidate-2.json`](../../experiments/v3-frameworks/candidate-2.json) has the new prompt letter by letter, and its examples once more as 4 pairs of turns for Ask and 3 for columns. [A test](../../worker/tests/test_example_turns.py) shows that a plain loop writes the same turns, and another that nothing else differs. The request goes through Verity's gateway, limits and checks, with no LangChain in the API.

- **If it does better, the turns are the reason, not the framework.** Verity's request can hold them too, and does so in this test.
- **What it costs in the product:** a Python service beside the .NET API, or nothing if only the turns are taken over. `langchain-core` and `langchain-openai` bring about 38 packages and 52 MB.
- **What it would save:** nothing so far. The loop that writes the same turns is one line, and the check, the limits and the record have to stay in Verity.
- **Recommendation: keep the native way,** and LangChain only as a tool of the experiment. The [next evaluation](next-evaluation.md#the-arms) tries such turns, written by a plain loop.

## The smaller contracts

No model has seen these first versions, and only tests use them. The second ones say the same under fixed headings. They were [tried](prompt-comparison.md) and are in the code since, for [columns](../../backend/Verity.Api/Application/Columns.cs) and for [Ask](../../backend/Verity.Api/Application/Agent/AskRecipe.cs).

### Data Preparation: `cleaning-columns-1`

1. **Verity settles** each field that only one column fits, also with a column that it keeps private.
2. **It leaves to the person** what nothing can tell apart.
3. **The model gets the rest:** a few columns, each with its own facts, and for each question a choice of columns or `unclear`.
4. **Verity adds the evidence** from its own facts about the chosen column.

| A choice is | When | What happens |
|---|---|---|
| Supported | It has facts, and no other choice has the same ones | Shown as a suggestion with evidence |
| Ambiguous | Another choice has the same facts, or one column was taken for two fields | Becomes an open question |
| Unsupported | There is no fact about the column | Becomes an open question |
| Invalid | It wasn't offered | The whole reply is refused |

**"Supported" doesn't mean right.** Whether the facts fit the field is the model's judgement, and the person still decides. A fact about one column can't support another, because the model writes no evidence at all. Codes, dates and numbers aren't in this contract. They need one of their own.

### Ask: `ask-recipe-1`

The model fills in five fields: version, shape, first measure, second measure, group. Verity turns that into today's plan, and today's checks and runner do the rest.

```json
{"version":1,"shape":"at_highest","first":"largest_amount","second":"average_premium","group":"type"}
```

- **Table, field and calculation are one choice,** such as `average_premium`. "Premium of customers" can't be written.
- **No steps, ids, limits or order** come from the model.
- **It can say less than a plan.** Two groups at once and asking back aren't in it yet.

## What the tests say

All of it is Verity's own code against invented cases.

| Data Preparation, column questions | Known cases, 32 | [New cases](../../backend/Verity.Api.Tests/Benchmark/columns-holdout.json), 32 |
|---|---|---|
| Settled by Verity, and right | **24 of 24** | **13 of 13** |
| Left to the model | 6 | 16 |
| Left to the person | 2 | 3 |

In the new cases many columns look alike on purpose. The same author wrote them and the rules, so they are no independent proof.

**K6 with the old choices put into the new form.** This is a replay, and nobody was asked again:

| | Then | In the smaller contract |
|---|---|---|
| Gemma | 2 right, 1 guess | 1 right, no guess, 2 open. Verity settles `customer_id`, where it had guessed, and `gender` |
| GPT-OSS | Refused | 1 right, no guess, 2 open. Verity settles the same two |

**It isn't a new score.** The old results stay as they are: Gemma 2 of 5 with a guess, GPT-OSS refused, GLM 0 of 8.

| Ask | 30 known cases | 12 unseen cases for a model |
|---|---|---|
| Every case has a right recipe | 30 | 12 |
| Fixed rules pick a right one | **30** | **7** |
| Of the others: wrong answer, no answer | 0, 0 | **2, 3** |

The rules were written with the 30 in view, tried once on the 12, and not changed after that. **Seven of twelve with two wrong answers is why rules alone aren't enough,** and it is what a model has to beat. The 12 were used here only by Verity's own code. No model has seen them, and the file is unchanged.

**The gap in Ask's check.** All recipes there can be were tried on all cases:

| Plans, over all cases | 30 known | 12 unseen |
|---|---|---|
| Passed before | 208,210 | 116,301 |
| Pass if they keep to what is named | 452 | 209 |
| Pass now: also the right end, and the kind of answer that was asked for | **262** | **116** |
| Of these, give the right answer | 40 | 32 |

Every case still has a right plan that passes. Some plans that happened to give the right numbers in another form, such as a yes or no that nobody asked for, don't pass any more. A wrong plan can still pass, such as "more" where "less" was asked. The page still has to show what was calculated.

**Sizes,** in characters:

| | Today | Smaller |
|---|---|---|
| Form for Ask | 7,079 | 1,323 |
| Form for the columns of K6 | 1,998 | 260 |
| Input for K6 | 2,602 | 642 |
| Instructions for Data Preparation | 3,356 | 1,905 |
| Instructions for Ask | 6,539 | 3,292 |

Time and tokens with a model are known only for the [old requests](ai-provider-integration-readiness.md#both-models-on-31-december-2026). For the smaller ones they are **unknown**.

## Prompts and versions

[`registry.json`](../../backend/Verity.Api/Prompts/registry.json) lists all fourteen prompts there have been, with hash, input, form, change and the results of exactly that version. It also names the models, and the prompts that passed the marks: **none**. A test fails if a file changes, is missing, or isn't in the list. An entry with a result never changes: a new wording is a new entry.

`cleaning-columns-2` and `ask-recipe-2` say the same as the first candidates, under eleven fixed headings: role, task, what you get, terms, rules, evidence, allowed, not allowed, when you are unsure, reply, examples. They are longer. [A comparison with real models](prompt-comparison.md) found them better than the old prompts with two of three models. Nobody compared them with the first candidates.

Templates stay out. The instructions are fixed text and the input is a separate JSON message, so there is nothing to fill in and nothing to inject.

## Recommendation

**Looked at again on 1 January 2027, with the same result.** The newer work makes a framework less useful, not more: Ask [needs no model](ask.md#does-ask-need-a-model) for what was tested, and Data Preparation sends one request for a whole file and allows no second try. There are no steps to direct.

**Keep Verity's gateway, and go on with the smaller contracts.** Add no framework.

| Option | |
|---|---|
| **Own gateway, smaller contracts** | **Recommended.** It removes the causes that were found |
| Own gateway with LangChain's prompt parts | No. The request is the same, the check is weaker, and it needs Python beside the API |
| Move to Agent Framework | Not now. The best fit if Verity ever needs many steps with a model, since it runs in .NET |
| Pause AI | Not needed. The next evaluation [didn't pass either](prompt-comparison.md), but came much closer. If a new one fails too, let Verity settle the columns itself and leave the rest to people |

**One step helps without any AI, and is built since:** Verity suggests a column by its values alone if it is an id or a category and nothing else fits. [The limits](transformations.md#what-it-cant-read) are strict, and a person decides.

## What needs a new yes

Each line is a decision of its own. None is made here. The owner said yes to the new column cases and the 12 unseen questions, and [both were played](prompt-comparison.md) with the second versions.

| Step | Why |
|---|---|
| One request with `cleaning-columns-1` for the columns of K6 | Shows whether a model can use the form. K6 was seen before, so it proves no quality |
| The six new column cases | They are the real test. Pass marks have to be fixed first |
| `ask-recipe-1` on development cases, then on the 12 unseen ones | The marks for the 12 are [fixed](ai-provider-integration-readiness.md#new-cases-for-ask), but were approved for `ask-agent-4` |
| Switch AI on with one of them | Only after a model has passed. They are in the code since 31 December 2026, because the owner asked for that, and AI stays off |
| The [next evaluation](next-evaluation.md) | New cases, because all of these are known now |

**Risks that stay:** the cases were written by the person who wrote the rules. A smaller form prevents wrong forms, not wrong choices. And "highest" can still mean another measure than the person had in mind.
