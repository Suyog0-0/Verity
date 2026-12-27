# Phase 6: Ask questions in plain English

> **In simple words:** People can type a question about their approved data and get an answer with a table and often a chart. The AI writes the search, but the numbers always come from the data itself.

| | |
|---|---|
| **Status** | Completed |
| **Built** | 22 December 2026, commits `955a4b1` to `63704f8`. Fully live since 23 December 2026 |

> **Version:** this page is part of [V1](../versions.md#v1-ai-assisted-original). V2, the live version, uses no AI model.

> **Changed on 24 December 2026 (phase 0C), live since 25 December.** Ask no longer asks an AI model. Fixed rules read the question, and trusted code writes the SQL: see [How Ask works](technical/ask.md). The rest of this page describes the version from 22 December. Whose data is read (section 2) and the layers around the SQL (section 3) are the same in both.

## Goals and requirements

**Goals**

- Answer everyday questions without formulas or code.
- Show the result as a sentence, a table and a fitting chart.
- Say so when the data can't answer.

**Requirements**

- The AI never receives rows or results.
- A question can only read, and only the person's own approved data.
- Every number comes from the database.
- Time, cost and size have limits.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | Several independent safety layers, so that one mistake isn't enough. The API works out sentence and chart, not the model |
| APIs and integrations | Gemini. [`POST /api/ask` and `/api/ask/stream`](technical/api.md#ask) |
| Database changes | Schema `ask` with three views, the tenant function, and the read-only login `verity_reader` |

## How it was built

A person types a question. An AI model writes one SQL query, Verity checks it, and only then does it run on that person's own approved data. The model never sees a result, and it never works out a number.

| Part | Where |
|---|---|
| Views, roles and the tenant function | `supabase/migrations/20261222230000_ask.sql` |
| The SQL checker | `backend/Verity.Api/Application/SqlCheck.cs` |
| Running a query safely | `backend/Verity.Api/Infrastructure/AskDb.cs` |
| Calling the models | `ModelService.cs`, removed in phase 0C |
| Order of steps, headline, chart choice | `backend/Verity.Api/Application/AskService.cs` |
| The screen | `frontend/src/app/ask/` |
| Tests | `SqlCheckTests.cs`, `AskTests.cs`, `ask-page.spec.ts`, `ask-api.spec.ts` |

## 1. The path of one question

```
question ─▶ model writes SQL ─▶ checker ─▶ plan check ─▶ run, then roll back ─▶ headline, chart, table
                 ▲                 │            │              │
                 └── the reason ───┴────────────┴──────────────┘   at most 3 retries, then a clear "no answer"
```

`POST /api/ask` takes `{ "question": "..." }`. The user comes from the verified token. Nothing in the address or body can name another user.

`POST /api/ask/stream` does the same work under the same rules and rate limit, and tells what happens on the way. It answers with server-sent events:

| Event | Holds |
|---|---|
| `step` | The stage (`model`, `check`, `plan` or `run`), its state (`active`, `done` or `failed`), and for `model` which one was asked and why an earlier one failed |
| `answer` | The same answer as `POST /api/ask`. It ends the stream |
| `problem` | The status, code and message `POST /api/ask` would have refused with. It ends the stream |

A step is sent when the work reaches it, never on a timer. The events never hold the prompt, a refused query, rows or a provider's own error text. Nothing is stored, and closing the connection stops the model call and the query.

## 2. Whose data is it?

Phases 3 to 5 tell Postgres who the user is with a setting. That isn't safe here, because AI-written SQL could try to change a setting. So each question is one transaction:

```sql
begin read write;
select ask.set_tenant('<user id>');   -- writes one row that is never committed
set transaction read only;            -- from here on, nothing can write, so the user can't be changed
set local statement_timeout = '5s';
-- check the plan, then run the query
rollback;                             -- always
```

The row-level security rule on each table calls `analytics.current_tenant()`, which reads that row. No row, or two rows, is an **error**. It never means "show everything".

| Role | May do |
|---|---|
| `verity_reader` (the login) | Read `ask.customers`, `ask.policies`, `ask.claims`, and call `ask.set_tenant` |
| `verity_ask_owner` (can't log in) | Owns the views and reads the three tables, held to the row-level rule |

## 3. Five layers around the SQL

1. **Checker.** It splits the text into words and symbols and accepts only listed ones. Unknown functions, tables, comments and second statements are refused.
2. **Protocol.** The query is sent in a way that lets Postgres refuse more than one statement.
3. **Plan.** `EXPLAIN` must show only the three tables, and a cost below a limit.
4. **Rights.** The login can't read any table, only the views.
5. **Limits.** 5 seconds, 1,000 rows, 1 million characters of result, 4 MB of working memory, 2 connections, 20 questions a minute per person.

The tests also send hostile SQL straight to layers 2 to 5, skipping the checker, to prove that they hold without it.

The checker also refuses one query that is safe but wrong. `count(status = 'rejected')` counts *every* row, because `count` counts anything that isn't null, and `false` isn't null. The local model wrote exactly that during testing, and every region came out as 100% rejected.

A security review on 2026-12-22 got past the checker once. Postgres treats `('x').md5` as another way to write `md5('x')`, and the checker took `md5` for a column because the same query used it as a name (`1 as md5`). The other layers held: the login could still read only the views. Now nothing but a view or its alias may stand before a dot, and names of functions that accept a whole row are refused.

The same review found that a query could join a text to itself until the answer filled the API's memory. A query may now join at most 8 pieces of text.

## 4. Where the numbers come from

- The headline, key numbers and chart are worked out in C# from the rows Postgres returned.
- The model's explanation was written before the query ran. If it states a number that is in neither the question nor the query, the explanation is dropped.
- A result cut off at 1,000 rows gets no "highest" or "lowest" and no chart, because they could be wrong.
- A result made only of values written in the query, such as `select 5000 as total_claims`, is refused: the model made it up.

**What this can't promise:** the query is safe, but it may still not mean what you meant. That's why the screen shows it under **The query that was run**.

## 5. Which model answers

The same `MODEL_CHAIN` as the worker, with the same rules: one call each, one corrective call if the reply doesn't match the schema, then the next model. The prompt holds the question, the view columns and, after a refusal, the refused query and the reason. It never holds rows from your data.

One setting differs from the worker: 8,192 reply tokens instead of 2,048. Thinking counts towards that limit, and one ordinary question used all 2,048 before writing anything.

## 6. Choices the specification left open

| Question | Choice |
|---|---|
| Columns | The business columns, without owner, load id or source row |
| Age groups | 0-17, 18-29, 30-39, 40-49, 50-59, 60-69, 70+ |
| Plan cost limit | 100,000 |
| History | None is kept, and each follow-up is a complete question |
| Chart | A line for three or more periods in order, bars for up to 20 groups, otherwise only the table |

## 7. Putting it live

Each step needs its own approval, in this order:

1. **Done.** Back up the hosted database, then apply the migration. It only adds things. Check that every existing row is unchanged.
2. **Done.** Run `VERITY_ALLOW_HOSTED=yes uv run --project worker python scripts/provision_db_roles.py`. It gives `verity_reader` a password and writes `VERITY_READER_DB` to `.env`. Check on the hosted database that the login sees one person's rows and can't write.
3. **Done.** Add the [three settings](../deployment.md#settings-for-ask) in Render and deploy the API.
4. **Done.** Ask the ten questions below through the live API, on two separate days. At least nine must be answered correctly each day.
5. **Done, 2026-12-23.** Deploy the website, only after step 4.

The ten questions, compared with a separate calculation from the tables:

1. What is the average claim amount by age group?
2. How many claims were made each month in 2025?
3. Which policy type has the highest total premium?
4. What share of claims is rejected in each region?
5. How many customers have no policy?
6. Claims by region and status
7. What is the median claim amount for motor policies?
8. Top 5 customers by total claim amount
9. What is the average premium by region?
10. How many policies are there of each policy type?

| Day | Correct | Answered by | Time per question |
|---|---|---|---|
| 2026-12-22 | 10 of 10 | `gemini-3.5-flash-lite` 5, `gemini-3.1-flash-lite` 5 | 1.3 to 11.3 seconds, 4.4 on average |
| 2026-12-23 | 10 of 10 | `gemini-3.5-flash-lite` 10 | 1.0 to 1.6 seconds, 1.2 on average |

On the first day the first model was often overloaded (error 503), so the second one answered half the questions. The third, `gemini-helium`, wasn't needed, so its turn is covered only by the automated tests. In earlier tests its free limit was 20 requests a day. On both days six more questions, which the data can't answer or which tried to get around the rules, were all declined without running a query.

The local model isn't available when hosted. If every Gemini model fails, the screen says that no model is available.

## Try it

```bash
scripts/test_db.sh                                  # every API, database and worker test
cd frontend && npx ng test --watch=false            # the screen
```

## Testing and validation

Tests send hostile SQL to the checker and straight to the database. Ten questions were compared with separate calculations on two days, and all were right (section 7).

## Outcome

Ask is live and answers from the approved data only.

## Known limitations

- A safe query can still misread a question, so the app shows how it was understood.
- No history is kept.
- The check before sending works word by word. It can't recognise every name, and it refuses some harmless questions.
- The limit of 20 questions a minute is counted in the API's memory, so a restart resets it.

## What changed later

- Live progress (`/api/ask/stream`), new charts and one number format for each column came in [Phase 7](phase-7.md), commits `17f8951` and `acad089`.
- A security review on 22 December closed gaps in the checker (section 3).
- On 24 December 2026 a word list was added in front of the model (phase 0B). On the same day the model was taken out of Ask altogether (phase 0C). What that changed:

| | Before | Now |
|---|---|---|
| Reads the question | An AI model outside Verity | `AskReader`, fixed rules in the API |
| Writes the SQL | The model | `AskSql`, with every value as a parameter |
| A question with several meanings | The model picked one | Verity asks which one |
| An unknown word | The model guessed, or the word list refused it | Refused with its position |
| Range of questions | Wide | Narrower: 102 of 150 everyday test questions are answered, 10 are asked back and 38 are declined |
| Depends on | Free limits of outside models | Nothing outside Verity |

## Related

[Phase summary](phase-summary.md) · [How Ask works, with diagrams](technical/ask.md) · [User manual: asking questions](user-manual/asking-questions.md) · Previous: [Phase 5](phase-5.md) · Next: [Phase 7](phase-7.md)
