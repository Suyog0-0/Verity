-- Phase 7: a sign of life from each hosted worker, and one view of what is waiting for them.
-- Additive only: one new table and two worker functions. Explained in docs/learn/phase-7.md.

create table app.workers (
  name       text primary key check (name in ('prepare', 'load', 'email')),
  host       text not null check (length(host) <= 100),
  started_at timestamptz not null,
  seen_at    timestamptz not null default now()
);
alter table app.workers enable row level security;
alter table app.workers force  row level security;
create policy worker_functions on app.workers for all to verity_fn_owner using (true) with check (true);
grant select, insert, update on app.workers to verity_fn_owner;

grant usage, create on schema worker_api to verity_fn_owner;
set role verity_fn_owner;

create function worker_api.report_alive(p_name text, p_host text, p_started timestamptz) returns void
language sql security definer set search_path = '' as $$
  insert into app.workers (name, host, started_at) values (p_name, p_host, p_started)
  on conflict (name) do update set host = excluded.host, started_at = excluded.started_at, seen_at = now() $$;

-- Counts and times only: no ids, addresses or messages. A job whose worker stopped counts as waiting once its claim has run out.
create function worker_api.overview()
returns table (worker text, host text, started_at timestamptz, seen_at timestamptz, waiting int, retrying int, oldest_waiting timestamptz,
               working int, failed int, done int, last_done timestamptz)
language sql stable security definer set search_path = '' as $$
  with jobs (worker, state, attempts, since, ended) as (
    select 'prepare', case when r.status in ('failed', 'blocked') then 'failed' when r.status = 'ready_for_review' then 'done' when r.finished_at is not null then 'dropped'
                           when r.status = 'queued' or r.lease_until <= now() then 'waiting' else 'working' end, r.attempt, r.created_at, r.finished_at
      from app.runs r
    union all  -- finished batches the worker hasn't seen yet. The conditions are the ones app.claim_run() queues by.
    select 'prepare', 'waiting', 0, b.sealed_at, null
      from app.batches b
     where b.status = 'ready_for_processing' and b.id <> '7e57e3a1-0000-4000-8000-000000000003'
       and exists (select 1 from app.events e where e.owner_id = b.owner_id and e.batch_id = b.id and e.revision = b.revision and e.type = 'batch_ready')
       and not exists (select 1 from app.runs r where r.batch_id = b.id and r.revision = b.revision)
    union all
    select 'load', case when l.status = 'failed' then 'failed' when l.status = 'loaded' then 'done' when l.status = 'superseded' then 'dropped'
                        when l.status = 'queued' or l.lease_until <= now() then 'waiting' else 'working' end, l.attempt, l.created_at, l.finished_at
      from app.loads l
    union all
    select 'email', case when o.status = 'dead' then 'failed' when o.status = 'sent' then 'done'
                         when o.status = 'pending' or o.lock_until < now() then 'waiting' else 'working' end, o.attempts, o.created_at, o.sent_at
      from app.email_outbox o)
  select n.name, w.host, w.started_at, w.seen_at,
         (count(*) filter (where j.state = 'waiting'))::int, (count(*) filter (where j.state = 'waiting' and j.attempts > 0))::int,
         min(j.since) filter (where j.state = 'waiting'),
         (count(*) filter (where j.state = 'working'))::int, (count(*) filter (where j.state = 'failed'))::int,
         (count(*) filter (where j.state = 'done'))::int, max(j.ended) filter (where j.state = 'done')
    from unnest(array['prepare', 'load', 'email']) with ordinality n (name, place)
    left join app.workers w on w.name = n.name
    left join jobs j on j.worker = n.name
   group by n.name, n.place, w.host, w.started_at, w.seen_at order by n.place $$;

revoke all on function worker_api.report_alive(text, text, timestamptz), worker_api.overview() from public;
grant execute on function worker_api.report_alive(text, text, timestamptz), worker_api.overview() to verity_worker;

set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema worker_api from verity_fn_owner;
