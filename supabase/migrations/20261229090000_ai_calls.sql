-- V3, milestone M1: one row per call to an AI model, and a limit per person and day. Nothing calls a model yet.
-- NOT for the live database before V3 is released: docs/v3/roadmap.md. Additive only: no existing table, function or policy is changed.
-- Explained in docs/v3/architecture.md.
-- Only a database that calls itself disposable takes this (scripts/setup_test_db.sh). The live one doesn't, so a mistaken "supabase db push" stops here and changes nothing.
do $$ begin
  if coalesce(current_setting('verity.disposable', true), '') <> 'yes' then raise exception 'V3 migrations are only for disposable databases: docs/v3/architecture.md'; end if;
end $$;

-- It has no place for a question, a prompt, a reply or an error message, and the short texts can't hold a sentence.
create table app.ai_calls (
  id             uuid primary key,
  owner_id       uuid not null,
  purpose        text not null check (purpose in ('cleaning_plan', 'ask')),
  batch_id       uuid,
  correlation_id uuid not null,  -- the same for every call that serves one request of a person
  provider       text not null check (provider ~ '^[A-Za-z0-9._-]{1,40}$'),
  model          text not null check (model ~ '^[A-Za-z0-9._:/-]{1,80}$'),
  prompt_version text not null check (prompt_version ~ '^[a-z0-9._-]{1,40}$'),
  created_at     timestamptz not null default now(),
  finished_at    timestamptz,
  -- Empty while the call runs. It stays empty if the API stops in the middle.
  outcome        text check (outcome in ('succeeded', 'invalid_response', 'timed_out', 'cancelled', 'provider_failed', 'internal_error')),
  duration_ms    int check (duration_ms >= 0),
  input_tokens   int check (input_tokens >= 0),
  output_tokens  int check (output_tokens >= 0),
  foreign key (owner_id, batch_id) references app.batches (owner_id, id),  -- never someone else's batch
  check ((purpose = 'cleaning_plan') = (batch_id is not null)),
  check ((finished_at is null) = (outcome is null) and (finished_at is null) = (duration_ms is null))
);
create index ai_calls_owner_day on app.ai_calls (owner_id, created_at);
create index ai_calls_batch on app.ai_calls (batch_id) where batch_id is not null;

alter table app.ai_calls enable row level security;
alter table app.ai_calls force  row level security;
create policy api_own_rows on app.ai_calls for select to verity_api      using (owner_id = (select app.current_user_id()));
create policy ai_functions on app.ai_calls for all    to verity_fn_owner using (true) with check (true);
grant select on app.ai_calls to verity_api;
grant select, insert, update on app.ai_calls to verity_fn_owner;

grant create on schema app to verity_fn_owner;
set role verity_fn_owner;

-- The only way to begin a call: 'ok', 'not_allowed' or 'limit_reached'. Who is asking comes from the API's verified token, never from an argument.
-- Every call that began counts, also a failed one, because a provider may count it too. The day is a day in UTC.
create function app.start_ai_call(p_id uuid, p_purpose text, p_batch uuid, p_correlation uuid, p_provider text, p_model text, p_prompt_version text) returns text
language plpgsql security definer set search_path = '' as $$
declare
  daily_limit constant int := 50;  -- here and not in a setting, so that no caller can raise it
  me constant uuid := app.current_user_id();
begin
  if me is null or p_purpose is null or p_purpose not in ('cleaning_plan', 'ask') or (p_purpose = 'cleaning_plan') <> (p_batch is not null)
     or (p_batch is not null and not exists (select 1 from app.batches b where b.id = p_batch and b.owner_id = me)) then return 'not_allowed'; end if;
  -- One at a time for each person: the second waits until the first is saved, and then counts it.
  perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended('ai_calls:' || me, 0));
  if (select count(*) from app.ai_calls c where c.owner_id = me and c.created_at >= date_trunc('day', now(), 'UTC')) >= daily_limit then return 'limit_reached'; end if;
  insert into app.ai_calls (id, owner_id, purpose, batch_id, correlation_id, provider, model, prompt_version)
    values (p_id, me, p_purpose, p_batch, p_correlation, p_provider, p_model, p_prompt_version);
  return 'ok';
end $$;

-- Ends the caller's own call, once. False: there is no such open call.
create function app.finish_ai_call(p_id uuid, p_outcome text, p_duration_ms int, p_input_tokens int, p_output_tokens int) returns boolean
language plpgsql security definer set search_path = '' as $$
begin
  update app.ai_calls set finished_at = now(), outcome = p_outcome, duration_ms = p_duration_ms, input_tokens = p_input_tokens, output_tokens = p_output_tokens
   where id = p_id and owner_id = app.current_user_id() and finished_at is null;
  return found;
end $$;

revoke all on function app.start_ai_call(uuid, text, uuid, uuid, text, text, text), app.finish_ai_call(uuid, text, int, int, int) from public;
grant execute on function app.start_ai_call(uuid, text, uuid, uuid, text, text, text), app.finish_ai_call(uuid, text, int, int, int) to verity_api;
set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema app from verity_fn_owner;
