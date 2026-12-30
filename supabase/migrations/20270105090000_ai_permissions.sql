-- V3: a person's own yes before anything goes to an AI provider. Without it no call begins, whatever the switches say.
-- NOT for the live database before V3 is released: docs/v3/roadmap.md. It adds two tables and three functions, and changes one function, all of V3.
-- Only a database that calls itself disposable takes this (scripts/setup_test_db.sh). The live one doesn't, so a mistaken "supabase db push" stops here and changes nothing.
do $$ begin
  if coalesce(current_setting('verity.disposable', true), '') <> 'yes' then raise exception 'V3 migrations are only for disposable databases: docs/v3/architecture.md'; end if;
end $$;

-- What people are told, for one use, one provider and one model. It is empty: a text comes in only by a migration, after the owner approved its words. Until then nobody can say yes.
-- A text is never edited. A new one ends the old one, and every yes to the old one with it.
create table app.ai_notices (
  id         text primary key check (id ~ '^[a-z0-9._-]{1,80}$'),
  purpose    text not null check (purpose in ('cleaning_plan', 'explanation', 'ask')),
  provider   text not null check (provider ~ '^[A-Za-z0-9._-]{1,40}$'),
  model      text not null check (length(model) <= 80  -- the same rule as for app.ai_calls
    and model ~ '^(?:@[A-Za-z0-9]+(?:[._:-][A-Za-z0-9]+)*/)?[A-Za-z0-9]+(?:[._:-][A-Za-z0-9]+)*(?:/[A-Za-z0-9]+(?:[._:-][A-Za-z0-9]+)*)*$'),
  body       text not null check (length(body) between 1 and 4000),
  created_at timestamptz not null default now(),
  ended_at   timestamptz check (ended_at >= created_at)
);
create unique index ai_notices_current on app.ai_notices (purpose, provider, model) where ended_at is null;

-- A row stays after the yes is taken back, so it can be shown what was allowed and when.
create table app.ai_permissions (
  id           uuid primary key default gen_random_uuid(),
  owner_id     uuid not null,
  notice_id    text not null references app.ai_notices (id),
  given_at     timestamptz not null default now(),
  withdrawn_at timestamptz check (withdrawn_at >= given_at)
);
create unique index ai_permissions_current on app.ai_permissions (owner_id, notice_id) where withdrawn_at is null;

alter table app.ai_notices enable row level security;
alter table app.ai_notices force  row level security;
alter table app.ai_permissions enable row level security;
alter table app.ai_permissions force  row level security;
create policy api_reads    on app.ai_notices     for select to verity_api      using (true);  -- the same text for everybody
create policy ai_functions on app.ai_notices     for select to verity_fn_owner using (true);
create policy api_own_rows on app.ai_permissions for select to verity_api      using (owner_id = (select app.current_user_id()));
create policy ai_functions on app.ai_permissions for all    to verity_fn_owner using (true) with check (true);
grant select on app.ai_notices, app.ai_permissions to verity_api;
grant select on app.ai_notices to verity_fn_owner;
grant select, insert, update on app.ai_permissions to verity_fn_owner;

grant create on schema app to verity_fn_owner;
set role verity_fn_owner;

-- Whose yes it is comes from the API's verified token, never from an argument. The same for all functions here.
create function app.has_ai_permission(p_purpose text, p_provider text, p_model text) returns boolean
language sql stable security definer set search_path = '' as $$
  select exists (select 1 from app.ai_permissions p join app.ai_notices n on n.id = p.notice_id
                  where p.owner_id = app.current_user_id() and p.withdrawn_at is null and n.ended_at is null
                    and n.purpose = p_purpose and n.provider = p_provider and n.model = p_model)
$$;

-- False: there is no such text any more, so the person has to read the new one.
create function app.give_ai_permission(p_notice text) returns boolean
language plpgsql security definer set search_path = '' as $$
declare me constant uuid := app.current_user_id();
begin
  if me is null or not exists (select 1 from app.ai_notices n where n.id = p_notice and n.ended_at is null) then return false; end if;
  insert into app.ai_permissions (owner_id, notice_id) values (me, p_notice) on conflict do nothing;  -- pressed twice
  return true;
end $$;

-- Takes back every yes for this use, also to texts that have ended. The next call, also a correction of a running one, doesn't begin.
create function app.withdraw_ai_permission(p_purpose text) returns int
language sql security definer set search_path = '' as $$
  with ended as (update app.ai_permissions p set withdrawn_at = now()
                   from app.ai_notices n
                  where n.id = p.notice_id and n.purpose = p_purpose and p.owner_id = app.current_user_id() and p.withdrawn_at is null returning 1)
  select count(*)::int from ended
$$;

-- As before, and 'no_permission' without the person's yes to exactly this use, provider and model.
create or replace function app.start_ai_call(p_id uuid, p_purpose text, p_batch uuid, p_correlation uuid, p_provider text, p_model text, p_prompt_version text) returns text
language plpgsql security definer set search_path = '' as $$
declare
  daily_limit constant int := 50;  -- here and not in a setting, so that no caller can raise it
  me constant uuid := app.current_user_id();
begin
  if me is null or p_purpose is null or p_purpose not in ('cleaning_plan', 'explanation', 'ask') or (p_purpose = 'ask') <> (p_batch is null)
     or (p_batch is not null and not exists (select 1 from app.batches b where b.id = p_batch and b.owner_id = me)) then return 'not_allowed'; end if;
  if not app.has_ai_permission(p_purpose, p_provider, p_model) then return 'no_permission'; end if;
  -- One at a time for each person: the second waits until the first is saved, and then counts it.
  perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended('ai_calls:' || me, 0));
  if (select count(*) from app.ai_calls c where c.owner_id = me and c.created_at >= date_trunc('day', now(), 'UTC')) >= daily_limit then return 'limit_reached'; end if;
  insert into app.ai_calls (id, owner_id, purpose, batch_id, correlation_id, provider, model, prompt_version)
    values (p_id, me, p_purpose, p_batch, p_correlation, p_provider, p_model, p_prompt_version);
  return 'ok';
end $$;

revoke all on function app.has_ai_permission(text, text, text), app.give_ai_permission(text), app.withdraw_ai_permission(text) from public;
grant execute on function app.has_ai_permission(text, text, text), app.give_ai_permission(text), app.withdraw_ai_permission(text) to verity_api;
set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema app from verity_fn_owner;
