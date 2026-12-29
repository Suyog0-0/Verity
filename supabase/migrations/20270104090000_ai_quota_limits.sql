-- V3: other lengths than a day and a minute, and a provider's health, shared by every copy of the API and kept over a restart. No provider is connected.
-- NOT for the live database before V3 is released: docs/v3/roadmap.md. It replaces the two functions of 20270103090000_ai_quota.sql and changes nothing else that exists.
-- Explained in docs/v3/ai-provider-integration-readiness.md.
-- To go back, with AI off, because the count is lost: drop function app.reserve_ai_quota(uuid, text, int, float8, float8, int, int, int, int, int), app.settle_ai_quota(uuid, int, float8, int, text); drop table app.ai_quota_uses, app.ai_quota_pools;
-- and then 20270103090000_ai_quota.sql again.
-- Only a database that calls itself disposable takes this (scripts/setup_test_db.sh). The live one doesn't, so a mistaken "supabase db push" stops here and changes nothing.
do $$ begin
  if coalesce(current_setting('verity.disposable', true), '') <> 'yes' then raise exception 'V3 migrations are only for disposable databases: docs/v3/architecture.md'; end if;
end $$;

alter table app.ai_quota_pools
  add column failures     timestamptz[] not null default '{}',  -- of the last five minutes
  add column pauses       int not null default 0,               -- in a row, without a reply between them. Each lasts twice as long
  add column paused_until timestamptz,                          -- empty: it works. In the past: one call may try it
  add column trial        uuid,                                 -- that call
  add column blocked      text check (blocked in ('key_rejected', 'overrun'));  -- until a person has looked. Never by itself, and not by a restart
-- One account for each provider. Another name in the settings would otherwise begin with an empty count. Only the owner changes it, here, and the count goes along.
create unique index ai_quota_pools_provider on app.ai_quota_pools (split_part(pool, ':', 1));
alter table app.ai_quota_uses drop constraint ai_quota_uses_pool_fkey,
  add constraint ai_quota_uses_pool_fkey foreign key (pool) references app.ai_quota_pools on update cascade;

grant create on schema app to verity_fn_owner;
set role verity_fn_owner;
drop function app.reserve_ai_quota(uuid, text, int, float8, float8, int, int, int), app.settle_ai_quota(uuid, int, float8, int);

-- Takes room for the caller's own open call. Only 'ok' allows the call. Otherwise the reason: 'used_up', 'rate_limited', 'paused', 'key_rejected', 'overrun', 'other_account', 'duplicate' or 'not_allowed'.
-- The limits and the two lengths come from the API's settings, because a provider can change its plan. A null for requests of the long or tokens of the short time: this provider has no such limit.
-- Both lengths end now and move with the clock, so no time zone and no provider's midnight matters.
create function app.reserve_ai_quota(p_call uuid, p_pool text, p_tokens int, p_units float8, p_long_units float8, p_short_requests int, p_long_requests int, p_short_tokens int,
  p_short_seconds int, p_long_seconds int) returns text
language plpgsql security definer set search_path = '' as $$
declare
  account app.ai_quota_pools%rowtype;
  at      timestamptz;
  used    record;
begin
  if p_tokens is null or p_units is null or coalesce(p_long_units, 0) <= 0 or coalesce(p_short_requests, 0) <= 0
     or (p_short_seconds between 1 and 3600 and p_long_seconds between p_short_seconds and 2678400) is not true
     or not exists (select 1 from app.ai_calls c where c.id = p_call and c.owner_id = app.current_user_id() and c.finished_at is null) then return 'not_allowed'; end if;
  insert into app.ai_quota_pools (pool) values (p_pool) on conflict do nothing;
  -- One at a time for each account, until the transaction ends. The next one then counts this reservation too.
  select * into account from app.ai_quota_pools where pool = p_pool for update;
  if not found then return 'other_account'; end if;
  at := clock_timestamp();  -- after the wait. now() is when the transaction began
  if exists (select 1 from app.ai_quota_uses u where u.call_id = p_call) then return 'duplicate'; end if;
  if account.blocked is not null then return account.blocked; end if;
  if at < account.closed_until then return 'used_up'; end if;
  if at < account.paused_until then return 'paused'; end if;
  -- Kept for the longest length that can be set, so a longer one doesn't begin with an empty count.
  delete from app.ai_quota_uses u where u.pool = p_pool and u.created_at <= at - interval '31 days';
  select count(*) as long_requests, coalesce(sum(u.units), 0) as long_units,
         count(*) filter (where u.created_at > at - make_interval(secs => p_short_seconds)) as short_requests,
         coalesce(sum(u.tokens) filter (where u.created_at > at - make_interval(secs => p_short_seconds)), 0) as short_tokens
    into used from app.ai_quota_uses u where u.pool = p_pool and u.created_at > at - make_interval(secs => p_long_seconds);
  if used.long_units + p_units > p_long_units or used.long_requests >= p_long_requests then return 'used_up'; end if;
  if used.short_requests >= p_short_requests or used.short_tokens + p_tokens > p_short_tokens then return 'rate_limited'; end if;
  insert into app.ai_quota_uses (call_id, pool, created_at, tokens, units) values (p_call, p_pool, at, p_tokens, p_units);
  -- After a pause one call tries it, and the others wait for what it finds. 30 seconds, because a call may take 20 and its copy of the API can stop.
  if account.paused_until is not null then update app.ai_quota_pools set paused_until = at + interval '30 seconds', trial = p_call where pool = p_pool; end if;
  return 'ok';
end $$;

-- After the caller's own call, once, and before app.finish_ai_call in the same transaction.
-- With sizes: they replace the reservation. More than was reserved means that Verity's sum for this provider is wrong, so the account stops until a person has looked. Without: all of it stays.
-- With seconds: the provider said "not before", for a day at most. A shorter time never opens what a longer one closed.
-- Health: 'worked', 'failed', 'key_rejected', or null if the call says nothing about the provider.
create function app.settle_ai_quota(p_call uuid, p_tokens int, p_units float8, p_close_seconds int, p_health text) returns boolean
language plpgsql security definer set search_path = '' as $$
declare
  account  app.ai_quota_pools%rowtype;
  reserved float8;
  at       timestamptz;
begin
  -- First the account, as above, so the two never wait for each other. What follows then sees what an earlier settlement did.
  select p.* into account from app.ai_quota_pools p where p.pool = (select u.pool from app.ai_quota_uses u where u.call_id = p_call) for update;
  at := clock_timestamp();
  select u.units into reserved from app.ai_quota_uses u join app.ai_calls c on c.id = u.call_id
   where u.call_id = p_call and u.settled_at is null and c.owner_id = app.current_user_id() and c.finished_at is null;
  if not found then return false; end if;
  if p_tokens is not null and p_units is not null then
    update app.ai_quota_uses set tokens = p_tokens, units = p_units, settled_at = at where call_id = p_call;
  end if;

  if p_health = 'worked' then
    account.failures := '{}'; account.pauses := 0; account.paused_until := null; account.trial := null;
  elsif p_health = 'failed' then
    account.failures := array(select f from unnest(account.failures) f where f > at - interval '5 minutes') || at;
    -- Three failures, or the one call that tried it. Others that were still on their way don't make a pause longer.
    if account.trial = p_call or account.paused_until is null and cardinality(account.failures) >= 3 then
      account.paused_until := at + make_interval(mins => least(10 * 2 ^ least(account.pauses, 10), 1440)::int);
      account.pauses := account.pauses + 1; account.trial := null;
    end if;
  end if;
  update app.ai_quota_pools set failures = account.failures, pauses = account.pauses, paused_until = account.paused_until, trial = account.trial,
    closed_until = case when p_close_seconds > 0 then greatest(closed_until, at + make_interval(secs => least(p_close_seconds, 86400))) else closed_until end,
    blocked = coalesce(blocked, case when p_health = 'key_rejected' then 'key_rejected' when p_units > reserved then 'overrun' end)
   where pool = account.pool;
  return true;
end $$;

revoke all on function app.reserve_ai_quota(uuid, text, int, float8, float8, int, int, int, int, int), app.settle_ai_quota(uuid, int, float8, int, text) from public;
grant execute on function app.reserve_ai_quota(uuid, text, int, float8, float8, int, int, int, int, int), app.settle_ai_quota(uuid, int, float8, int, text) to verity_api;
set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema app from verity_fn_owner;
