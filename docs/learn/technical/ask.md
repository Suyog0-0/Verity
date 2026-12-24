# How Ask works

What happens between a typed question and its answer, including what can go wrong. Why it was built this way is in [Phase 6](../phase-6.md). How to use it is in the [user manual](../user-manual/asking-questions.md).

## One question, message by message

```mermaid
sequenceDiagram
    actor P as Person
    participant W as Website
    participant A as API
    participant M as AI model
    participant D as Database

    P->>W: Type a question
    W->>A: POST /api/ask/stream with the token
    A->>A: Check sign-in, rate limit and length
    A->>A: Check that every word may be sent
    A-->>W: step: model, active
    A->>M: Question and column names, never rows
    M-->>A: One SQL query, or "can't be answered"
    A-->>W: step: check, active
    A->>A: Check the SQL text
    A-->>W: step: plan, active
    A->>D: Open a read-only transaction for this user
    A->>D: EXPLAIN the query
    D-->>A: Tables used and estimated cost
    A-->>W: step: run, active
    A->>D: Run the query
    D-->>A: Rows
    A->>D: Roll back
    A->>A: Work out sentence, key numbers and chart
    A-->>W: answer
    W-->>P: Sentence, chart and table
```

*A question that succeeds at the first try. Each step also gets a "done" message, left out here.*

## Every way it can go

```mermaid
flowchart TB
    Q["Question"] --> V{"3 to 500 characters,<br/>under 20 a minute?"}
    V -->|no| E1["Refused with a reason"]
    V -->|yes| G{"May every word<br/>be sent?"}
    G -->|no| E4["Question not sent"]
    G -->|yes| M["Write the query"]
    M -->|"no usable reply"| F{"Another model left?"}
    F -->|yes| M2["Ask the next model"]
    M2 --> M
    F -->|no| E2["No model is available"]
    M -->|"the data can't answer it"| N["Not in the data"]
    M -->|"SQL"| C{"Check the query"}
    C -->|passes| P{"Check the plan"}
    P -->|passes| R{"Run the query"}
    R -->|works| S["Sentence, chart and table"]
    C -->|refused| T{"Retries left?<br/>three at most"}
    P -->|refused| T
    R -->|fails| T
    T -->|"yes, with the reason"| M
    T -->|no| E3["No valid query"]
    X["Person selects Stop<br/>or leaves the page"] -.-> Y["Model call and query are stopped,<br/>nothing is saved"]
```

*Success, failure, model fallback, retries and stopping. A model gives no usable reply when it's busy, too slow or answers in the wrong form. After 150 seconds the whole question ends with a time-out, wherever it is.*

## The four steps on screen

| Step | API stage | What really happens | Can fail because |
|---|---|---|---|
| Write the query | `model` | Models in `MODEL_CHAIN` are asked in order. The reply must fit a JSON schema | Every model is busy or replies badly |
| Check the query | `check` | `SqlCheck` accepts only listed words, functions and views, and one statement | The SQL uses something that isn't allowed |
| Check the plan | `plan` | PostgreSQL's plan may read only the three tables, below a cost of 100,000 | The query would read too much |
| Run the query | `run` | The query runs with limits and is always rolled back | It takes over 5 seconds or gives an error |

These are the only stages. The website moves a step only when the API reports it, so there is no timer and no percentage. A step that was never needed says **Not reached**. If a query is refused, the failed step shows it and the first step starts again.

The name of the model and the reason for a fallback are shown. The prompt, a refused query and a provider's own error text are not.

## What the person sees at the end

| Result | On screen | API |
|---|---|---|
| Answered | **Answer**, with a sentence, table, sometimes a chart, and the query on request | 200, `answered: true` |
| The data doesn't hold it | **Not in the data**, with the reason. No query is run | 200, `answered: false` |
| No query passed after three retries | **No answer this time** | 422 `no_valid_query` |
| The question may hold something personal | **Question not sent**, with what to change. No model is called | 400 `question_not_sent` |
| Too many questions | **No answer this time** | 429 `too_many_questions` |
| No model answered | **No answer this time** | 503 `models_unavailable` |
| Longer than 150 seconds | **No answer this time** | 504 `ask_timeout` |
| Stopped by the person | Back to the question | The connection closes |

On the stream, each of these problems arrives as a `problem` event with the same status and code. Only `too_many_questions` is refused before the stream opens. The [API page](api.md#ask) lists the events.

## What may be sent

`AskGate` reads the question before any model does. It never changes a question: it sends it as typed, or not at all. If it isn't sure, the answer is no.

| Refused | Example |
|---|---|
| An exact day, in any common way of writing it | `2025-03-14`, `3/14`, `14 March`, `the first of March` |
| An id, a contact detail, a long number or an unusual symbol | `C00042`, `customer 42`, `name@example.com` |
| Any word that isn't on the list | `Miller`, `rose`, `password` |
| A capital letter inside a sentence, except for months and values such as `North` | `What does Price pay?` |
| April, June, August or May where no month belongs | `What did June claim?` |

Months, years, quarters, age ranges and amounts are fine: `in June 2025`, `aged 30-39`, `over 1,000`.

The message gives the position of the word, never the word itself. The log only says that a question was refused. Follow-up questions that a model suggests must pass the same check before they're shown.

**What it can't do.** This is a list of words, not an understanding of people. It lowers the chance that something personal is sent, but it can't rule it out:

- A listed word can also be a name. `What is the premium for West?` passes, because West is a region. So does a surname such as `price` in lower case, or any listed word that begins a sentence.
- A description can point to one person without a name, such as `the oldest woman in the North`.
- It refuses harmless questions too. *How many claims rose in 2025?* is refused, because Rose is also a name. Write *increased* instead.

**To allow another word,** add it to `Words` in `AskGate.cs`, and a question that uses it to `AskGateTests.cs`. Ask first whether the word is also a first name or surname. If it is a common one, leave it out.

## What keeps it safe

1. **The checker** refuses unknown functions, tables, comments and second statements.
2. **The protocol** lets PostgreSQL refuse more than one statement.
3. **The plan** must stay within three tables and the cost limit.
4. **The login** `verity_reader` can read three views and nothing else.
5. **The limits:** 5 seconds, 1,000 rows, 1 million characters, 4 MB of working memory.

The user is fixed before the transaction becomes read-only, so a query can't change whose data it reads. All numbers in the sentence come from the returned rows. If the model's explanation states a number that is in neither the question nor the query, the explanation is dropped.

A safe query can still misread the question. That's why the text under the sentence says how it was understood, and the query itself can be opened.

## Code

| Part | File |
|---|---|
| Order of steps, retries, sentence, chart choice | `backend/Verity.Api/Application/AskService.cs` |
| What may be sent to a model | `backend/Verity.Api/Application/AskGate.cs` |
| SQL checker | `backend/Verity.Api/Application/SqlCheck.cs` |
| Transaction, plan and limits | `backend/Verity.Api/Infrastructure/AskDb.cs` |
| Model calls and fallback | `backend/Verity.Api/Infrastructure/ModelService.cs` |
| Screen and chart | `frontend/src/app/ask/` |
