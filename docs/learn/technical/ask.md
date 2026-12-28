# How Ask works

What happens between a typed question and its answer, including what can go wrong. Why it was built this way is in [Phase 6](../phase-6.md). How to use it is in the [user manual](../user-manual/asking-questions.md).

> Everything on this page has been live since 25 December 2026.

## One question, message by message

No AI model takes part. Fixed rules in the API read the question, and nothing about it leaves the API and its database.

```mermaid
sequenceDiagram
    actor P as Person
    participant W as Website
    participant A as API
    participant D as Database

    P->>W: Type a question
    W->>A: POST /api/ask/stream with the token
    A->>A: Check sign-in, rate limit and length
    A->>A: Look for ids, contact details and exact days
    A-->>W: step: read, active
    A->>A: Read the question as a typed query
    A-->>W: step: check, active
    A->>A: Check the fields, build the SQL, check the SQL
    A-->>W: step: plan, active
    A->>D: Open a read-only transaction for this user
    A->>D: EXPLAIN the query
    D-->>A: Tables used and estimated cost
    A-->>W: step: run, active
    A->>D: Run the query, with the values as parameters
    D-->>A: Rows
    A->>D: Roll back
    A->>A: Work out sentence, key numbers and chart
    A-->>W: answer
    W-->>P: Sentence, chart and table
```

*Each step also gets a "done" message, left out here.*

## Every way it can go

```mermaid
flowchart TB
    Q["Question"] --> V{"3 to 500 characters,<br/>under 20 a minute?"}
    V -->|no| E1["Refused with a reason"]
    V -->|yes| G{"An id, contact detail<br/>or exact day?"}
    G -->|yes| E4["Please change the question"]
    G -->|no| M{"Every word understood?"}
    M -->|no| N["No answer to that,<br/>with the reason"]
    M -->|"yes, one meaning"| C["Build and check the query"]
    M -->|"yes, several meanings"| U["Which do you mean?<br/>up to four choices"]
    U -->|"a choice"| Q
    C --> P{"Plan within limits?"}
    P -->|yes| R["Run the query"]
    P -->|no| E3["No answer this time"]
    R -->|works| S["Sentence, chart and table"]
    R -->|"fails or is too slow"| E3
```

*There is no retry and no fallback. After 30 seconds the whole question ends with a time-out, wherever it is.*

## The four steps on screen

| Step | API stage | What really happens |
|---|---|---|
| Understand the question | `read` | `AskReader` turns the words into a typed query, choices, or a reason |
| Prepare a safe query | `check` | `Schema.Validate` checks the query, `AskSql` writes the SQL, `SqlCheck` looks at it again |
| Check the plan | `plan` | PostgreSQL's plan may read only the three tables, below a cost of 100,000 |
| Run the query | `run` | It runs with limits and is always rolled back |

The website moves a step only when the API reports it, so there is no timer and no percentage. A step that was never needed says **Not reached**.

## What the person sees at the end

| Result | On screen | API |
|---|---|---|
| Answered | **Answer**, with a sentence, how it was read, a table, sometimes a chart, how it was worked out, what to keep in mind, and the query on request | 200, `answered: true` |
| Several meanings | **Which do you mean?**, with up to four choices. No query is run | 200, `answered: false`, `unclear: true` |
| Not understood, or not in the data | A title for the kind of reason, such as **Not in the loaded data** or **One question at a time**, then the exact reason. No query is run | 200, `answered: false`, `reason` |
| An id, a contact detail or an exact day | **Please change the question** | 400 `question_refused` |
| Too many questions | **No answer this time** | 429 `too_many_questions` |
| The database refused or stopped the query | **No answer this time** | 422 `no_valid_query` |
| Longer than 30 seconds | **No answer this time** | 504 `ask_timeout` |

On the stream, each problem arrives as a `problem` event with the same status and code. Only `too_many_questions` is refused before the stream opens. The [API page](api.md#ask) lists the events.

## How a question is read

First, `AskWording` turns the many ways to say something into one. Its rules look at what a word does in its place. *Among the regions* makes groups, *among health policies* sets a limit, and in *how many claims among* it does neither, so the question is declined. The rules run once, from top to bottom, and each sees what the ones above it wrote.

Then `AskReader` takes over. It has a list of phrases for each thing it knows. Each rule takes its words out of the question. At the end every word must be used up, or be one of a short list of words that change nothing, such as *the* or *show*. If one word is left, there is no answer. That is what stops Verity from answering a different question than the one asked.

| It understands | For example |
|---|---|
| Counts | how many, number of, *claims by region* |
| Averages, totals, medians, largest, smallest, standard deviation | of the premium, the claim amount or the customer's age |
| Shares | *What share of claims is rejected in each region?* |
| One per another | *claims per customer*, *policies per customer*, *claims per policy* |
| Groups, one or two at a time | region, age group, gender, policy type, claim status, year, quarter, month |
| Limits | *over 1,000*, *between 18 and 29*, *women*, *in the North*, *not paid* |
| Who has what | *customers with no policy*, *policies with more than one claim* |
| Time | *in March 2025*, *Q3 2025*, *since 2024*, *from 2023 to 2025*, *last year*, *next year*, *active in 2024* |
| Order | *top 3 regions*, *highest first*, *which region has the fewest* |
| Comparisons | *Are home claims more expensive than motor claims?*, *2024 compared to 2025* |
| Words that connect | *among*, *across*, *within*, *between*, *throughout*, *region-wise*, *for each*, *only*, *either*, *except* |
| Other words for the same thing | client, policyholder, car, house, denied, turned down, payout, avg, cost, expired |

**It asks** when a question has several meanings. *Average premium in 2024* could mean policies that started, ended or were active in 2024. The choices are complete questions, and choosing one asks it.

If a word is one slip away from a word it knows, such as *cliams*, it offers the corrected question. It never assumes it.

**It declines** with a reason when the data has no answer (agents, renewals, reasons, predictions), when a word is unknown, when two numbers are asked for at once, when single customers or claims are asked for, and when joining would count something twice.

It also declines where a quick reading would be wrong:

| Question | Why there's no answer |
|---|---|
| *Customers under 18 and over 65* | No customer is both, so the answer would be a confident 0 |
| *Are women over 60 more expensive than men?* | The limit is about one side only |
| *Claims except the north and women* | It isn't clear how much is left out |
| *Policies at the end of 2024* | Verity works with whole months, quarters and years |
| *Total claim amount and paid claim amount* | Two numbers in one question |
| *Claims over 2000* | It could be an amount or a year |

### Forecasts

Ask describes loaded data. It has no way to forecast, so it must not answer a forecast with a count. *What will our claims be in 2027?* was once read as *claims in 2027* and answered with 0, because *will* was on the list of words that change nothing.

A later date alone doesn't make a forecast. What counts is what the question asks for:

| Question, asked in 2026 | What happens |
|---|---|
| *Predict*, *forecast*, *project*, *expect*, *estimate* or *likely*, about anything | Declined |
| *What will our claims be in 2027?*, *Which region will have the most claims next quarter?* | Declined: *will* or *going to* with a time that isn't over |
| *How many claims in 2027?*, *What will our claims be?*, *How many policies will start in 2027?* | Verity asks whether you mean what is already loaded |
| *How many policies will expire in 2027?*, *Claims with claim date in 2027*, *How many claims are already recorded in 2027?* (the last one only in V3) | Answered: the date is in the data |

A declined forecast runs no query. It offers claims by year, the average claim amount by year, and the policies that end next year. "Today" comes from the API's `TimeProvider`, so the tests use a fixed day.

**The premium** is the agreed price of a policy for one year. The data doesn't say whether it was paid, so questions about collected premium, income, profit or loss ratio are declined.

## The typed query

The result of reading is an `AskQuery`: one measure, up to two groups, the limits, an order and a number of places. It holds only choices from fixed lists, numbers and dates. No text from the person is in it.

`Schema` is the one list of fields, with their view, column, kind and possible values. `Schema.Validate` refuses anything else, and also what would be wrong rather than unsafe:

- Rows may be joined **upwards** only: a claim has one policy, and a policy has one customer. That never repeats a row.
- Joining **downwards** would add a premium once for every claim. So a total premium can't be grouped or limited by claim status.
- *Policies with a claim* is worked out in a sub-query of its own, and customers by policy type are counted with `count(distinct ...)`.
- Limits that no record can meet together are refused, and so is a share that could only be 0% or 100%.
- A group without any records counts as zero, so *the fewest claims* names the right region.

`Schema.Write` turns the query back into a sentence. It is shown with every answer, and the choices are made with it. Tests check that the sentence reads back as the same query.

## What keeps it safe

1. **The typed query** can't express anything but the measures above.
2. **The SQL** is made of fixed text and names from `Schema`. Every value is a parameter, so nothing a person types becomes part of the SQL.
3. **The checker** (`SqlCheck`) refuses unknown functions, tables, comments and second statements. It was made for SQL written by an AI model and stays as a second look.
4. **The protocol** lets PostgreSQL refuse more than one statement.
5. **The plan** must stay within three tables and the cost limit.
6. **The login** `verity_reader` can read three views and nothing else.
7. **The limits:** 5 seconds, 1,000 rows, 1 million characters, 4 MB of working memory.

The user is fixed before the transaction becomes read-only, so a query can't change whose data it reads.

## Privacy

- The API contains no AI client. There is nothing to fall back to. A test watches every connection that is opened while questions are answered, unclear, unknown, refused or failing, and allows only the database.
- The log says that a question was refused, or which rule stopped a query. It never holds the question, a value or a result.
- `AskGate.Sensitive` refuses ids, contact details, long numbers and exact days before anything else happens. The message doesn't repeat them.
- An unknown word is named by its position. It could be a name, so the message doesn't repeat it.

**What this can't do.** Fixed rules can still misread a sentence nobody thought of. That's why every answer says how the question was read. An independent review on 24 December 2026 tried more than 3,300 questions in three rounds, and the ones it found misread are now tests.

Neither the word list nor the reader recognises every person. *Premium for West* is read as the region. A few ordinary limits together, such as an age, a region and a month, can point to one person, and the answer then is about that person. It only ever shows the user's own approved data.

`AskGate.Problem`, the word list from before, isn't used by Ask any more. It stays, with its tests, as the least that any later use of an outside model would have to pass.

## Adding a word

Add it to the phrase it belongs to in `AskReader.cs`, and a question that uses it to `AskReaderTests.cs` with the sentence it should be read as. Add it to `Empty` only if a question means the same without it. A word such as *not*, *only* or *or* never does.

## Code

| Part | File |
|---|---|
| Order of steps, sentence, chart choice | `backend/Verity.Api/Application/AskService.cs` |
| Reading a question | `backend/Verity.Api/Application/AskReader.cs` |
| The typed query, the fields and their rules | `backend/Verity.Api/Application/AskQuery.cs` |
| Writing the SQL | `backend/Verity.Api/Application/AskSql.cs` |
| Ids, contact details, exact days | `backend/Verity.Api/Application/AskGate.cs` |
| SQL checker | `backend/Verity.Api/Application/SqlCheck.cs` |
| Transaction, plan and limits | `backend/Verity.Api/Infrastructure/AskDb.cs` |
| Screen and chart | `frontend/src/app/ask/` |
| Tests | `AskReaderTests.cs`, `AskAccuracyTests.cs`, `AskTests.cs`, `SqlCheckTests.cs`, `AskGateTests.cs` |
