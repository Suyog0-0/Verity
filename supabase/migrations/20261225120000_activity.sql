-- What the Activity pages need that wasn't recorded or readable before. Everything else they show is already in the
-- batches, uploads, events, runs, run steps, reviews, loads and outbox. Explained in docs/activity.md.
-- Additive only: no existing row, column, function or policy is changed, and no waiting email is touched.
-- Needs 20261223200000_worker_status.sql.

-- ---------- One row per try to send an email ----------
create table app.email_attempts (
  id          bigint generated always as identity primary key,
  owner_id    uuid not null,
  email_id    uuid not null references app.email_outbox (id),
  attempt     int  not null,
  started_at  timestamptz not null default now(),
  finished_at timestamptz,
  result      text check (result in ('accepted', 'failed', 'interrupted')),  -- accepted by the mail server, which isn't the same as delivered
  error       text,  -- the worker's own label, never the mail server's words
  check ((finished_at is null) = (result is null))
);
create index email_attempts_email on app.email_attempts (email_id, id);
create unique index email_attempts_one_open on app.email_attempts (email_id) where finished_at is null;

alter table app.email_attempts enable row level security;
alter table app.email_attempts force  row level security;
create policy api_own_rows     on app.email_attempts for select to verity_api      using (owner_id = (select app.current_user_id()));
create policy worker_functions on app.email_attempts for all    to verity_fn_owner using (true) with check (true);
grant select on app.email_attempts to verity_api;
grant select, insert, update on app.email_attempts to verity_fn_owner;

-- Written by the same statement that changes the email, so the two can't disagree.
create function app.record_email_attempt() returns trigger
language plpgsql set search_path = '' as $$
begin
  if new.status = 'sending' then
    insert into app.email_attempts (owner_id, email_id, attempt) values (new.owner_id, new.id, new.attempts);
  else
    update app.email_attempts
       set finished_at = now(),
           result = case when new.status = 'sent' then 'accepted' when new.last_error like '%lock expired%' then 'interrupted' else 'failed' end,
           error  = case when new.status <> 'sent' and new.last_error not like '%lock expired%' then new.last_error end
     where email_id = new.id and finished_at is null;
  end if;
  return null;
end $$;
create trigger email_outbox_attempt after update of status on app.email_outbox
  for each row when (old.status is distinct from new.status and 'sending' in (old.status, new.status)) execute function app.record_email_attempt();
revoke all on function app.record_email_attempt() from public;

-- ---------- What the API may read ----------
-- When a try that failed starts again, and whether a worker still holds the job.
grant select (lease_until) on app.runs, app.loads to verity_api;

-- The subject the worker gives an email, so that a list can show and search it. worker/tests/test_notify.py keeps the two the same.
create function app.email_subject(p_type text, p jsonb) returns text
language sql immutable set search_path = '' as $$
  select 'Verity: ' || case
    when p_type = 'upload_accepted' then format('%s file accepted, batch %s', p ->> 'dataset', left(p ->> 'batchId', 8))
    when p_type = 'preparation_finished' then format('batch %s %s', left(p ->> 'batchId', 8), case p ->> 'status' when 'ready_for_review' then 'is ready for review' else 'could not be prepared' end)
    when p_type = 'load_finished' then format('batch %s %s', left(p ->> 'batchId', 8), case p ->> 'status' when 'loaded' then 'is loaded' else 'could not be loaded' end)
    else p_type end $$;
revoke all on function app.email_subject(text, jsonb) from public;
grant execute on function app.email_subject(text, jsonb) to verity_api;

-- The workers serve everybody, so this is the one thing here that isn't about the caller: three names, two times and a yes or no.
-- A worker can't report while it is busy with a long job, but it renews its claim on the job, which counts as a sign of life too.
grant create on schema app to verity_fn_owner;
set role verity_fn_owner;
create function app.worker_status() returns table (name text, started_at timestamptz, seen_at timestamptz, busy boolean)
language sql stable security definer set search_path = '' as $$
  with claims (name, renewed) as (
    select 'prepare', lease_until - interval '20 minutes' from app.runs where finished_at is null and status <> 'queued' and lease_until > now()
    union all
    select 'load', lease_until - interval '20 minutes' from app.loads where status = 'loading' and lease_until > now()
    union all
    select 'email', lock_until - interval '10 minutes' from app.email_outbox where status = 'sending' and lock_until > now())
  select n.name, w.started_at, greatest(w.seen_at, max(c.renewed)), count(c.name) > 0
    from unnest(array['prepare', 'load', 'email']) with ordinality n (name, place)
    left join app.workers w on w.name = n.name
    left join claims c on c.name = n.name
   group by n.name, n.place, w.started_at, w.seen_at order by n.place $$;
revoke all on function app.worker_status() from public;
grant execute on function app.worker_status() to verity_api;
set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema app from verity_fn_owner;
