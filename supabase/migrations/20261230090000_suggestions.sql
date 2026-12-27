-- V3, milestone M2: suggestions for the questions a preparation waits with. No worker reads them, and nothing here can answer a question.
-- NOT for the live database before V3 is released: docs/v3/roadmap.md. Additive only: no existing table, function or policy is changed.
-- Only a database that calls itself disposable takes this (scripts/setup_test_db.sh). The live one doesn't, so a mistaken "supabase db push" stops here and changes nothing.
do $$ begin
  if coalesce(current_setting('verity.disposable', true), '') <> 'yes' then raise exception 'V3 migrations are only for disposable databases: docs/v3/architecture.md'; end if;
end $$;

-- One row each time a person asks for suggestions. The run fixes the batch, its revision and the exact files, because a changed upload always gets another run.
create table app.suggestions (
  id             uuid primary key,  -- also the correlation_id of its calls in app.ai_calls
  owner_id       uuid not null,
  run_id         uuid not null,
  prompt_version text not null check (prompt_version ~ '^[a-z0-9._-]{1,40}$'),
  schema_version int  not null check (schema_version >= 1),
  summary_sha256 text not null check (summary_sha256 ~ '^[0-9a-f]{64}$'),  -- what the model was told. The text itself isn't kept
  created_at     timestamptz not null default now(),
  finished_at    timestamptz,
  status         text not null default 'working' check (status in ('working', 'ready', 'failed', 'outdated')),
  failure        text check (failure ~ '^[a-z_]{1,30}$'),
  body           jsonb check (jsonb_typeof(body) = 'object' and octet_length(body::text) <= 40000),  -- the checked reply. It names questions and facts by number
  foreign key (owner_id, run_id) references app.runs (owner_id, id),  -- never someone else's
  check ((status = 'working') = (finished_at is null) and (status = 'ready') = (body is not null) and (status = 'failed') = (failure is not null))
);
create unique index suggestions_one_at_work on app.suggestions (run_id) where status = 'working';
create unique index suggestions_one_ready on app.suggestions (run_id, summary_sha256) where status = 'ready';
create index suggestions_run on app.suggestions (run_id, created_at);
create index ai_calls_correlation on app.ai_calls (correlation_id);

alter table app.suggestions enable row level security;
alter table app.suggestions force  row level security;
create policy api_own_rows         on app.suggestions for select to verity_api      using (owner_id = (select app.current_user_id()));
create policy suggestion_functions on app.suggestions for all    to verity_fn_owner using (true) with check (true);
grant select on app.suggestions to verity_api;
grant select, insert, update on app.suggestions to verity_fn_owner;

grant create on schema app to verity_fn_owner;
set role verity_fn_owner;

-- 'ok': go ahead. 'ready' or 'working': there already is one for these questions, or one is being made. Otherwise 'not_found', 'stale' or 'limit_reached'.
create function app.start_suggestion(p_id uuid, p_run uuid, p_prompt_version text, p_schema_version int, p_summary text) returns text
language plpgsql security definer set search_path = '' as $$
declare
  most_per_run constant int := 4;  -- two rounds of questions, and one more try for each. Failed ones count too
  me constant uuid := app.current_user_id(); r app.runs;
begin
  select x.* into r from app.runs x where x.id = p_run and x.owner_id = me for update;  -- one at a time for each run
  if r.id is null then return 'not_found'; end if;
  if r.status <> 'awaiting_answers' or not exists (select 1 from app.batches b where b.id = r.batch_id and b.status = 'ready_for_processing' and b.revision = r.revision) then return 'stale'; end if;
  if exists (select 1 from app.suggestions s where s.run_id = r.id and s.status = 'ready' and s.summary_sha256 = p_summary) then return 'ready'; end if;
  update app.suggestions s set status = 'failed', failure = 'internal', finished_at = now()  -- the API stopped in the middle
   where s.run_id = r.id and s.status = 'working' and s.created_at < now() - interval '2 minutes';
  if exists (select 1 from app.suggestions s where s.run_id = r.id and s.status = 'working') then return 'working'; end if;
  if (select count(*) from app.suggestions s where s.run_id = r.id) >= most_per_run then return 'limit_reached'; end if;
  insert into app.suggestions (id, owner_id, run_id, prompt_version, schema_version, summary_sha256) values (p_id, me, r.id, p_prompt_version, p_schema_version, p_summary);
  return 'ok';
end $$;

-- Ends the caller's own, once: with a reply, or with the reason there is none. If the run has moved on meanwhile, the reply isn't kept.
create function app.finish_suggestion(p_id uuid, p_failure text, p_body jsonb) returns boolean
language plpgsql security definer set search_path = '' as $$
declare s app.suggestions; waits boolean;
begin
  select x.* into s from app.suggestions x where x.id = p_id and x.owner_id = app.current_user_id();
  select r.status = 'awaiting_answers' and b.status = 'ready_for_processing' and b.revision = r.revision into waits
    from app.runs r join app.batches b on b.id = r.batch_id where r.id = s.run_id for update of r;
  update app.suggestions x set finished_at = now(), failure = p_failure, body = case when waits then p_body end,
         status = case when p_failure is not null then 'failed' when waits then 'ready' else 'outdated' end
   where x.id = s.id and x.status = 'working';
  return found;
end $$;

revoke all on function app.start_suggestion(uuid, uuid, text, int, text), app.finish_suggestion(uuid, text, jsonb) from public;
grant execute on function app.start_suggestion(uuid, uuid, text, int, text), app.finish_suggestion(uuid, text, jsonb) to verity_api;
set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema app from verity_fn_owner;
