-- V3: what is left at an AI provider, shared by every copy of the API and kept over a restart. No provider is connected.
-- NOT for the live database before V3 is released: docs/v3/roadmap.md. Additive only: no existing table, function or policy is changed.
-- Explained in docs/v3/ai-provider-integration-readiness.md.
-- To go back: drop function app.reserve_ai_quota(uuid, text, int, float8, float8, int, int, int), app.settle_ai_quota(uuid, int, float8, int); drop table app.ai_quota_uses, app.ai_quota_pools;
-- Only a database that calls itself disposable takes this (scripts/setup_test_db.sh). The live one doesn't, so a mistaken "supabase db push" stops here and changes nothing.
do $$ begin
  if coalesce(current_setting('verity.disposable', true), '') <> 'yes' then raise exception 'V3 migrations are only for disposable databases: docs/v3/architecture.md'; end if;
end $$;

-- One row for each account at a provider. Whoever wants room locks it, so the copies of the API take turns.
create table app.ai_quota_pools (
  pool         text primary key check (pool ~ '^[a-z0-9-]{1,20}:[a-z0-9-]{1,40}$'),  -- a name such as groq:main, never a key
  closed_until timestamptz  -- the provider itself said "not before"
);
-- One row for each call of the last 24 hours. No person, question, text or reply. The id is the call's in app.ai_calls: without a foreign key,
-- because the provider's count stays true when somebody's records are deleted.
create table app.ai_quota_uses (
  call_id    uuid primary key,  -- so no call is counted twice
  pool       text not null references app.ai_quota_pools,
  created_at timestamptz not null,
  tokens     int not null check (tokens >= 0),
  units      float8 not null check (units >= 0 and units < 'infinity'),  -- what the provider counts for a day: neurons or tokens
  settled_at timestamptz  -- empty: the real size is unknown, and the whole reservation stays counted
);
create index ai_quota_uses_pool on app.ai_quota_uses (pool, created_at);

alter table app.ai_quota_pools enable row level security;
alter table app.ai_quota_pools force  row level security;
alter table app.ai_quota_uses  enable row level security;
alter table app.ai_quota_uses  force  row level security;
create policy ai_functions on app.ai_quota_pools for all to verity_fn_owner using (true) with check (true);
create policy ai_functions on app.ai_quota_uses  for all to verity_fn_owner using (true) with check (true);
grant select, insert, update on app.ai_quota_pools to verity_fn_owner;
grant select, insert, update, delete on app.ai_quota_uses to verity_fn_owner;

grant create on schema app to verity_fn_owner;
set role verity_fn_owner;

-- Takes room for the caller's own open call: 'ok', 'used_up', 'rate_limited', 'duplicate' or 'not_allowed'. Only 'ok' allows the call.
-- The limits come from the API's settings, because a provider can change its plan. A null for the last two: this provider has no such limit.
create function app.reserve_ai_quota(p_call uuid, p_pool text, p_tokens int, p_units float8,
  p_units_per_day float8, p_requests_per_minute int, p_requests_per_day int, p_tokens_per_minute int) returns text
language plpgsql security definer set search_path = '' as $$
declare
  closed timestamptz;
  at     timestamptz;
  used   record;
begin
  if p_tokens is null or p_units is null or coalesce(p_units_per_day, 0) <= 0 or coalesce(p_requests_per_minute, 0) <= 0
     or not exists (select 1 from app.ai_calls c where c.id = p_call and c.owner_id = app.current_user_id() and c.finished_at is null) then return 'not_allowed'; end if;
  insert into app.ai_quota_pools (pool) values (p_pool) on conflict do nothing;
  -- One at a time for each account, until the transaction ends. The next one then counts this reservation too.
  select closed_until into strict closed from app.ai_quota_pools where pool = p_pool for update;
  at := clock_timestamp();  -- after the wait. now() is when the transaction began
  if exists (select 1 from app.ai_quota_uses u where u.call_id = p_call) then return 'duplicate'; end if;
  -- Any 24 hours, so it holds whenever the provider's day begins. Older rows have no use.
  delete from app.ai_quota_uses u where u.pool = p_pool and u.created_at <= at - interval '24 hours';
  select count(*) as day_requests, coalesce(sum(u.units), 0) as day_units,
         count(*) filter (where u.created_at > at - interval '1 minute') as minute_requests,
         coalesce(sum(u.tokens) filter (where u.created_at > at - interval '1 minute'), 0) as minute_tokens
    into used from app.ai_quota_uses u where u.pool = p_pool;
  if at < closed or used.day_units + p_units > p_units_per_day or used.day_requests >= p_requests_per_day then return 'used_up'; end if;
  if used.minute_requests >= p_requests_per_minute or used.minute_tokens + p_tokens > p_tokens_per_minute then return 'rate_limited'; end if;
  insert into app.ai_quota_uses (call_id, pool, created_at, tokens, units) values (p_call, p_pool, at, p_tokens, p_units);
  return 'ok';
end $$;

-- After the caller's own call, once. With sizes: they replace the reservation, also if they are larger. Without: it stays.
-- With seconds: the provider said "not before", for a day at most. A shorter time never opens what a longer one closed.
create function app.settle_ai_quota(p_call uuid, p_tokens int, p_units float8, p_close_seconds int) returns boolean
language plpgsql security definer set search_path = '' as $$
declare its_pool text;
begin
  update app.ai_quota_uses u set tokens = coalesce(p_tokens, u.tokens), units = coalesce(p_units, u.units), settled_at = case when p_tokens is not null and p_units is not null then clock_timestamp() end
   where u.call_id = p_call and u.settled_at is null and exists (select 1 from app.ai_calls c where c.id = p_call and c.owner_id = app.current_user_id())
   returning u.pool into its_pool;
  if its_pool is null then return false; end if;
  if p_close_seconds > 0 then
    update app.ai_quota_pools set closed_until = greatest(closed_until, clock_timestamp() + make_interval(secs => least(p_close_seconds, 86400))) where pool = its_pool;
  end if;
  return true;
end $$;

revoke all on function app.reserve_ai_quota(uuid, text, int, float8, float8, int, int, int), app.settle_ai_quota(uuid, int, float8, int) from public;
grant execute on function app.reserve_ai_quota(uuid, text, int, float8, float8, int, int, int), app.settle_ai_quota(uuid, int, float8, int) to verity_api;
set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema app from verity_fn_owner;
