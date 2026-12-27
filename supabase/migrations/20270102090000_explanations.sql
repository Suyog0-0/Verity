-- V3, milestone M4: an AI call may also be for an explanation. Like cleaning, it belongs to a batch of the person who asks.
-- NOT for the live database before V3 is released: docs/v3/roadmap.md. It changes two rules of app.ai_calls and one function, all of V3.
-- Only a database that calls itself disposable takes this (scripts/setup_test_db.sh). The live one doesn't, so a mistaken "supabase db push" stops here and changes nothing.
do $$ begin
  if coalesce(current_setting('verity.disposable', true), '') <> 'yes' then raise exception 'V3 migrations are only for disposable databases: docs/v3/architecture.md'; end if;
end $$;

alter table app.ai_calls
  drop constraint ai_calls_purpose_check, drop constraint ai_calls_check,
  add constraint ai_calls_purpose_check check (purpose in ('cleaning_plan', 'explanation', 'ask')),
  add constraint ai_calls_check check ((purpose = 'ask') = (batch_id is null));

grant create on schema app to verity_fn_owner;
set role verity_fn_owner;

-- As before, with one more purpose. The limit is still for everything together.
create or replace function app.start_ai_call(p_id uuid, p_purpose text, p_batch uuid, p_correlation uuid, p_provider text, p_model text, p_prompt_version text) returns text
language plpgsql security definer set search_path = '' as $$
declare
  daily_limit constant int := 50;  -- here and not in a setting, so that no caller can raise it
  me constant uuid := app.current_user_id();
begin
  if me is null or p_purpose is null or p_purpose not in ('cleaning_plan', 'explanation', 'ask') or (p_purpose = 'ask') <> (p_batch is null)
     or (p_batch is not null and not exists (select 1 from app.batches b where b.id = p_batch and b.owner_id = me)) then return 'not_allowed'; end if;
  -- One at a time for each person: the second waits until the first is saved, and then counts it.
  perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended('ai_calls:' || me, 0));
  if (select count(*) from app.ai_calls c where c.owner_id = me and c.created_at >= date_trunc('day', now(), 'UTC')) >= daily_limit then return 'limit_reached'; end if;
  insert into app.ai_calls (id, owner_id, purpose, batch_id, correlation_id, provider, model, prompt_version)
    values (p_id, me, p_purpose, p_batch, p_correlation, p_provider, p_model, p_prompt_version);
  return 'ok';
end $$;

set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema app from verity_fn_owner;
