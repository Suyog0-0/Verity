# Phase 6: ask a question in plain English

A person types a question. An AI model writes one SQL query, Verity checks it, and only then does it run on that person's own approved data. The model never sees a result, and it never works out a number.

**Status:** built and tested on a throwaway database. The hosted database, API and website don't have it yet. See [Putting it live](#7-putting-it-live).

| Part | Where |
|---|---|
| Views, roles and the tenant function | `supabase/migrations/20261222230000_ask.sql` |
| The SQL checker | `backend/Verity.Api/Application/SqlCheck.cs` |
| Running a query safely | `backend/Verity.Api/Infrastructure/AskDb.cs` |
| Calling the models | `backend/Verity.Api/Infrastructure/ModelService.cs` |
| Prompt, retries, headline, chart choice | `backend/Verity.Api/Application/AskService.cs` |
| The screen | `frontend/src/app/ask/` |
| Tests | `SqlCheckTests.cs`, `AskTests.cs`, `ask-page.spec.ts` |

## 1. The path of one question

```
question ─▶ model writes SQL ─▶ checker ─▶ plan check ─▶ run, then roll back ─▶ headline, chart, table
                 ▲                 │            │              │
                 └── the reason ───┴────────────┴──────────────┘   at most 3 retries, then a clear "no answer"
```

`POST /api/ask` takes `{ "question": "..." }`. The user comes from the verified token. Nothing in the address or body can name another user.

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
5. **Limits.** 5 seconds, 1,000 rows, 4 MB of working memory, 3 connections, 20 questions a minute per person.

The tests also send hostile SQL straight to layers 2 to 5, skipping the checker, to prove that they hold without it.

The checker also refuses one query that is safe but wrong. `count(status = 'rejected')` counts *every* row, because `count` counts anything that isn't null, and `false` isn't null. The local model wrote exactly that during testing, and every region came out as 100% rejected.

## 4. Where the numbers come from

- The headline, key numbers and chart are worked out in C# from the rows Postgres returned.
- The model's explanation was written before the query ran. If it states a number that is in neither the question nor the query, the explanation is dropped.
- A result cut off at 1,000 rows gets no "highest" or "lowest" and no chart, because they could be wrong.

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

1. Apply the migration to the hosted project. It only adds things.
2. Run `uv run --project worker python scripts/provision_db_roles.py`. It gives `verity_reader` a password and writes `VERITY_READER_DB` to `.env`.
3. In Render, add `VERITY_READER_DB` (with the certificate path `/app/prod-ca-2021.crt`), `GEMINI_API_KEY` and `MODEL_CHAIN` (`gemini-helium,gemini-3.8-flash`), then press **Manual Deploy**.
4. Deploy the website.

The local model isn't available when hosted. If both Gemini models are busy, which happened during testing, the screen says that no model is available.

## Try it

```bash
scripts/test_db.sh                                  # every API, database and worker test
cd frontend && npx ng test --watch=false            # the screen
```
