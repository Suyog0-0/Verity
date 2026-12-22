-- Phase 6 (Ask): questions in plain English are answered from three read-only views of the caller's own approved data.
-- Additive only: new roles, one table, two functions, three views and three policies. No existing row, policy or function is changed.
-- Explained in docs/learn/phase-6.md.

create role verity_ask_owner nologin noinherit nocreatedb nocreaterole;
create role verity_reader    login   noinherit nocreatedb nocreaterole connection limit 5;  -- the API's pool uses 3
alter role verity_reader set default_transaction_read_only = on;
alter role verity_reader set statement_timeout = '5s';
alter role verity_reader set work_mem = '4MB';
alter role verity_reader set max_parallel_workers_per_gather = 0;
alter role verity_reader set search_path = '';

create schema ask;
revoke all on schema ask from public;
grant usage on schema ask to verity_reader, verity_ask_owner;

-- ---------- Whose question is this? ----------
-- One row, written at the start of a question's transaction and never committed, so no other transaction can see it.
-- Not a setting, because AI-written SQL could change a setting with set_config.
create table app.ask_context (owner_id uuid not null);
alter table app.ask_context enable row level security;
alter table app.ask_context force  row level security;
create policy ask_functions on app.ask_context for all to verity_fn_owner using (true) with check (true);
grant select, insert on app.ask_context to verity_fn_owner;

create function ask.set_tenant(p_user uuid) returns void
language sql security definer set search_path = '' as
$$ insert into app.ask_context (owner_id) values (p_user) $$;

-- Anything but exactly one row is an error, never "everyone's rows".
create function analytics.current_tenant() returns uuid
language plpgsql stable security definer set search_path = '' as
$$
declare v_owner uuid;
begin
  select owner_id into strict v_owner from app.ask_context;
  return v_owner;
exception when no_data_found or too_many_rows then
  raise exception 'no single tenant is set for this question';
end $$;

-- ---------- The only data Ask can reach ----------
grant usage on schema analytics to verity_ask_owner;
grant select on analytics.customers, analytics.policies, analytics.claims to verity_ask_owner;
create policy ask_own_rows on analytics.customers for select to verity_ask_owner using (owner_id = (select analytics.current_tenant()));
create policy ask_own_rows on analytics.policies  for select to verity_ask_owner using (owner_id = (select analytics.current_tenant()));
create policy ask_own_rows on analytics.claims    for select to verity_ask_owner using (owner_id = (select analytics.current_tenant()));

create view ask.customers as
select customer_id, age,
       case when age < 18 then '0-17' when age < 30 then '18-29' when age < 40 then '30-39' when age < 50 then '40-49'
            when age < 60 then '50-59' when age < 70 then '60-69' else '70+' end as age_group,
       gender, region, join_date
from analytics.customers;
create view ask.policies as
select policy_id, customer_id, type, premium, start_date, end_date from analytics.policies;
create view ask.claims as
select claim_id, policy_id, claim_date, amount, status from analytics.claims;

-- The views run as their owner, which is held to the policies above. The reader has no right to any table.
grant verity_ask_owner to postgres with set true, inherit false;
grant create on schema ask to verity_ask_owner, verity_fn_owner;
grant create on schema analytics to verity_fn_owner;
alter view ask.customers owner to verity_ask_owner;
alter view ask.policies  owner to verity_ask_owner;
alter view ask.claims    owner to verity_ask_owner;
-- Rights on a view belong to its owner, so its owner hands them out.
set role verity_ask_owner;
grant select on ask.customers, ask.policies, ask.claims to verity_reader;
set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role

revoke all on function ask.set_tenant(uuid), analytics.current_tenant() from public;
grant execute on function ask.set_tenant(uuid) to verity_reader;
-- Postgres checks a function inside a view against the person asking, so the reader needs this too. It has no right to the schema, so it can't call it by name.
grant execute on function analytics.current_tenant() to verity_ask_owner, verity_reader;
alter function ask.set_tenant(uuid)         owner to verity_fn_owner;
alter function analytics.current_tenant()   owner to verity_fn_owner;
revoke create on schema ask from verity_ask_owner, verity_fn_owner;
revoke create on schema analytics from verity_fn_owner;
