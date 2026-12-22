-- Phase 5: a person approves or rejects a prepared result, and only an approved one is loaded into analytics.
-- Additive only: new tables, functions and one guard trigger. No existing row, column, policy or function is changed.
-- Explained in docs/learn/phase-5.md.

create schema analytics;
revoke all on schema analytics from public;
grant usage on schema analytics to verity_fn_owner;

-- ---------- Review and load records ----------
-- Who may approve or reject. Filled only by scripts/approvers.py; no role in the app can write it.
create table app.approvers (
  user_id  uuid primary key,
  added_at timestamptz not null default now()
);

-- One decision per prepared result, for ever: nobody has the right to update or delete a row.
create table app.reviews (
  id          uuid primary key default gen_random_uuid(),
  owner_id    uuid not null,
  batch_id    uuid not null,
  revision    int  not null,
  run_id      uuid not null unique,
  reviewer_id uuid not null,
  decision    text not null check (decision in ('approved', 'rejected')),
  comment     text check (length(comment) between 1 and 1000),
  snapshot    jsonb not null,  -- exactly what was decided on: plan, files and fingerprints. Holds storage paths, so the API can't read it.
  decided_at  timestamptz not null default now(),
  check (decision = 'approved' or comment is not null),
  unique (owner_id, id),
  foreign key (owner_id, batch_id) references app.batches (owner_id, id),
  foreign key (owner_id, run_id) references app.runs (owner_id, id)
);
create index reviews_batch on app.reviews (owner_id, batch_id);

-- One row per load. "Try again" after a failure adds a row, so the history of every load stays.
create table app.loads (
  id              uuid primary key default gen_random_uuid(),
  owner_id        uuid not null,
  batch_id        uuid not null,
  review_id       uuid not null,
  requested_by    uuid not null,
  status          text not null default 'queued' check (status in ('queued', 'loading', 'loaded', 'failed', 'superseded')),
  attempt         int  not null default 0 check (attempt between 0 and 3),
  claim_token     uuid,
  lease_until     timestamptz,  -- loading: the claim ends then. queued: don't start before then.
  counts          jsonb,        -- per dataset: rows added, and identical rows that were already there
  outcome_code    text,
  outcome_message text,
  created_at      timestamptz not null default now(),
  started_at      timestamptz,
  finished_at     timestamptz,
  foreign key (owner_id, batch_id) references app.batches (owner_id, id),
  foreign key (owner_id, review_id) references app.reviews (owner_id, id)
);
create unique index loads_one_active on app.loads (batch_id) where status in ('queued', 'loading', 'loaded');
create index loads_batch on app.loads (owner_id, batch_id, created_at);

-- Rows wait here, as text, until one transaction moves all of them. A half-filled staging area is harmless.
create table app.staging (
  load_id    uuid not null references app.loads (id),
  dataset    text not null check (dataset in ('customers', 'policies', 'claims')),
  source_row int  not null check (source_row > 0),
  data       jsonb not null,
  primary key (load_id, dataset, source_row)
);

-- ---------- Approved data ----------
-- Columns and limits are the contract in worker/rules/checks.json. The owner is part of every key, so two users can
-- both have a customer C00001 and a policy can never point at someone else's customer.
create table analytics.customers (
  owner_id    uuid not null,
  customer_id text not null check (customer_id ~ '^C[0-9]{5,}$'),
  age         int  not null check (age between 0 and 120),
  gender      text not null check (gender in ('female', 'male', 'other')),
  region      text not null check (region in ('North', 'South', 'East', 'West', 'Central')),
  join_date   date not null,
  load_id     uuid not null references app.loads (id),  -- with source_row: where this row came from
  source_row  int  not null,
  primary key (owner_id, customer_id)
);
create table analytics.policies (
  owner_id    uuid not null,
  policy_id   text not null check (policy_id ~ '^P[0-9]{6,}$'),
  customer_id text not null,
  type        text not null check (type in ('health', 'motor', 'home', 'life')),
  premium     numeric not null check (premium >= 0 and premium < 'Infinity'),  -- NaN counts as larger than everything
  start_date  date not null,
  end_date    date not null check (end_date >= start_date),
  load_id     uuid not null references app.loads (id),
  source_row  int  not null,
  primary key (owner_id, policy_id),
  foreign key (owner_id, customer_id) references analytics.customers (owner_id, customer_id)
);
create index policies_customer on analytics.policies (owner_id, customer_id);
create table analytics.claims (
  owner_id   uuid not null,
  claim_id   text not null check (claim_id ~ '^CL[0-9]{6,}$'),
  policy_id  text not null,
  claim_date date not null,
  amount     numeric not null check (amount >= 0 and amount < 'Infinity'),
  status     text not null check (status in ('paid', 'approved', 'pending', 'rejected')),
  load_id    uuid not null references app.loads (id),
  source_row int  not null,
  primary key (owner_id, claim_id),
  foreign key (owner_id, policy_id) references analytics.policies (owner_id, policy_id)
);
create index claims_policy on analytics.claims (owner_id, policy_id);

-- One row per loaded batch. The key makes a second load of the same batch impossible.
create table analytics.load_log (
  batch_id  uuid primary key references app.batches (id),
  owner_id  uuid not null,
  load_id   uuid not null unique references app.loads (id),
  snapshot  jsonb not null,  -- the approval's own snapshot
  counts    jsonb not null,
  loaded_at timestamptz not null default now()
);

-- ---------- Row-level security ----------
-- The owner of the batch being loaded. Loading can only touch rows of this one user, whatever the code above it does.
create function app.loading_owner() returns uuid
language sql stable set search_path = '' as
$$ select owner_id from app.batches where id = nullif(pg_catalog.current_setting('app.loading_batch', true), '')::uuid $$;

do $$
declare t text;
begin
  foreach t in array array['app.approvers', 'app.reviews', 'app.loads', 'app.staging',
                           'analytics.customers', 'analytics.policies', 'analytics.claims', 'analytics.load_log'] loop
    execute format('alter table %s enable row level security', t);
    execute format('alter table %s force row level security', t);
  end loop;
  foreach t in array array['customers', 'policies', 'claims', 'load_log'] loop
    execute format('create policy loading_owner_only on analytics.%I for all to verity_fn_owner
                    using (owner_id = (select app.loading_owner())) with check (owner_id = (select app.loading_owner()))', t);
    execute format('grant select, insert on analytics.%I to verity_fn_owner', t);  -- no update and no delete: loaded data is never overwritten
  end loop;
end $$;

create policy own_membership   on app.approvers for select to verity_api      using (user_id = (select app.current_user_id()));
create policy api_own_rows     on app.reviews   for select to verity_api      using (owner_id = (select app.current_user_id()));
create policy api_own_rows     on app.loads     for select to verity_api      using (owner_id = (select app.current_user_id()));
create policy worker_functions on app.approvers for select to verity_fn_owner using (true);
create policy worker_functions on app.reviews   for all    to verity_fn_owner using (true) with check (true);
create policy worker_functions on app.loads     for all    to verity_fn_owner using (true) with check (true);
create policy worker_functions on app.staging   for all    to verity_fn_owner using (true) with check (true);

-- The API reads. It writes only through the functions below.
grant select on app.approvers to verity_api;
grant select (id, owner_id, batch_id, revision, run_id, reviewer_id, decision, comment, decided_at) on app.reviews to verity_api;
grant select (id, owner_id, batch_id, review_id, status, attempt, counts, outcome_code, outcome_message, created_at, started_at, finished_at) on app.loads to verity_api;

grant select on app.approvers to verity_fn_owner;
grant select, insert on app.reviews to verity_fn_owner;
grant select, insert, update on app.loads to verity_fn_owner;
grant select, insert, delete on app.staging to verity_fn_owner;
grant update (status) on app.batches to verity_fn_owner;  -- to set 'loaded', which the API's own policy forbids

-- ---------- Triggers ----------
-- Loaded is final. The API already refuses to revise a loaded batch; this makes the database refuse too.
create function app.keep_loaded_batches() returns trigger
language plpgsql set search_path = '' as $$
begin
  raise exception 'batch % is loaded and can no longer change', old.id;
end $$;
create trigger batches_loaded_is_final before update of status, revision, expected_datasets, sealed_at on app.batches
  for each row when (old.status = 'loaded') execute function app.keep_loaded_batches();

create function app.wake_load_worker() returns trigger
language plpgsql set search_path = '' as $$
begin
  perform pg_catalog.pg_notify('verity_load', '');
  return null;
end $$;
create trigger loads_queued after insert on app.loads for each row execute function app.wake_load_worker();

-- ---------- Helpers (not callable by the API or the worker) ----------
create function app.review_snapshot(r app.runs) returns jsonb
language sql stable set search_path = '' as $$
  select jsonb_build_object('runId', r.id, 'revision', r.revision, 'planHash', r.plan_hash, 'artifacts', r.artifacts,
                            'datasets', r.report -> 'datasets', 'provenance', r.report -> 'provenance') $$;

-- Ends a load, or puts it back in the queue, and queues at most one email about the result.
create function app.close_load(p_load uuid, p_status text, p_code text, p_message text) returns void
language plpgsql set search_path = '' as $$
declare l app.loads;
begin
  update app.loads set status = p_status, outcome_code = p_code, outcome_message = p_message,
         claim_token = case when p_status = 'loaded' then claim_token end,  -- kept, so the same worker can ask again and hear "already loaded"
         lease_until = case when p_status = 'queued' then now() + make_interval(mins => (array[1, 5, 5])[attempt]) end,
         finished_at = case when p_status <> 'queued' then now() end
   where id = p_load returning * into l;
  delete from app.staging where load_id = p_load;

  if p_status in ('loaded', 'failed') then
    insert into app.email_outbox (owner_id, batch_id, event_type, dedupe_key, recipient, payload)
    select l.owner_id, l.batch_id, 'load_finished', 'load:' || l.id, o.recipient,
           jsonb_build_object('batchId', l.batch_id, 'status', p_status, 'message', p_message, 'counts', l.counts, 'finishedAt', l.finished_at)
      from app.email_outbox o where o.batch_id = l.batch_id and o.owner_id = l.owner_id
     order by o.created_at desc limit 1
    on conflict (dedupe_key) do nothing;
  end if;
end $$;

-- Locks the batch, then the load (always in that order), and says whether this worker may still write.
create function app.hold_load(p_load uuid, p_token uuid) returns text
language plpgsql set search_path = '' as $$
declare b app.batches; l app.loads; v app.reviews;
begin
  select x.* into b from app.batches x join app.loads y on y.batch_id = x.id where y.id = p_load for update of x;
  select x.* into l from app.loads x where x.id = p_load for update;
  if l.status is distinct from 'loading' or l.claim_token is distinct from p_token or p_token is null or l.lease_until <= now() then return 'lost_claim'; end if;
  select x.* into v from app.reviews x where x.id = l.review_id;
  if b.status <> 'ready_for_processing' or b.revision <> v.revision then
    perform app.close_load(p_load, 'superseded', 'batch_revised', 'The batch was revised after it was approved, so nothing was loaded.');
    return 'superseded';
  end if;
  update app.loads set lease_until = now() + interval '20 minutes' where id = p_load;
  return 'ok';
end $$;

-- Null = any batch. As with preparation, each step looks at the requested batch only.
create function app.claim_load(p_batch uuid)
returns table (load_id uuid, claim_token uuid, batch_id uuid, attempt int, files jsonb)
language plpgsql set search_path = '' as $$
#variable_conflict use_column
declare stale record; v_load uuid;
begin
  for stale in
    select l.id, b.status <> 'ready_for_processing' or b.revision <> v.revision as moved_on
      from app.loads l join app.batches b on b.id = l.batch_id join app.reviews v on v.id = l.review_id
     where (p_batch is null or b.id = p_batch)
       and l.status in ('queued', 'loading') and (l.status = 'queued' or l.lease_until <= now())
       and (b.status <> 'ready_for_processing' or b.revision <> v.revision or (l.attempt >= 3 and l.status = 'loading'))
     for update of b, l skip locked
  loop
    if stale.moved_on then
      perform app.close_load(stale.id, 'superseded', 'batch_revised', 'The batch was revised after it was approved, so nothing was loaded.');
    else
      perform app.close_load(stale.id, 'failed', 'worker_stopped', 'The loading worker stopped three times. Nothing was loaded.');
    end if;
  end loop;

  select l.id into v_load
    from app.batches b join app.loads l on l.batch_id = b.id join app.reviews v on v.id = l.review_id
   where (p_batch is null or b.id = p_batch)
     and l.status in ('queued', 'loading') and l.attempt < 3 and (l.lease_until is null or l.lease_until <= now())
     and b.status = 'ready_for_processing' and b.revision = v.revision and v.decision = 'approved'
   order by l.created_at limit 1 for update of b, l skip locked;
  if v_load is null then return; end if;

  delete from app.staging s where s.load_id = v_load;  -- left behind by a worker that stopped
  update app.loads l set status = 'loading', attempt = l.attempt + 1, claim_token = gen_random_uuid(), lease_until = now() + interval '20 minutes',
         started_at = coalesce(l.started_at, now()), outcome_code = null, outcome_message = null
   where l.id = v_load;
  return query
  select l.id, l.claim_token, l.batch_id, l.attempt, v.snapshot -> 'artifacts'
    from app.loads l join app.reviews v on v.id = l.review_id where l.id = v_load;
end $$;

revoke all on function app.loading_owner(), app.keep_loaded_batches(), app.wake_load_worker(), app.review_snapshot(app.runs),
  app.close_load(uuid, text, text, text), app.hold_load(uuid, uuid), app.claim_load(uuid) from public;
grant execute on function app.loading_owner(), app.review_snapshot(app.runs),
  app.close_load(uuid, text, text, text), app.hold_load(uuid, uuid), app.claim_load(uuid) to verity_fn_owner;

-- ---------- Functions others may call: owned by verity_fn_owner, which owns no tables and is subject to RLS ----------
grant create on schema app to verity_fn_owner;
grant usage, create on schema worker_api to verity_fn_owner;
set role verity_fn_owner;

-- Where the caller's own prepared files are, so the API can show rows from them. The API never sends the paths on.
create function app.review_files(p_run uuid) returns jsonb
language sql stable security definer set search_path = '' as $$
  select jsonb_build_object('outputs', r.artifacts, 'inputs', (
           select jsonb_agg(jsonb_build_object('dataset', u.dataset, 'path', u.object_path))
             from jsonb_array_elements(r.files) f join app.uploads u on u.id = (f ->> 'uploadId')::uuid and u.owner_id = r.owner_id and u.batch_id = r.batch_id))
    from app.runs r
   where r.id = p_run and r.owner_id = app.current_user_id() and r.status = 'ready_for_review' $$;

-- The only way to approve or reject. Who is asking comes from the API's verified token, never from an argument.
create function app.decide_review(p_batch uuid, p_revision int, p_run uuid, p_decision text, p_comment text) returns text
language plpgsql security definer set search_path = '' as $$
declare me uuid := app.current_user_id(); b app.batches; r app.runs; v app.reviews; v_review uuid;
begin
  select x.* into b from app.batches x where x.id = p_batch and x.owner_id = me for update;
  if b.id is null then return 'not_found'; end if;
  if not exists (select 1 from app.approvers a where a.user_id = me) then return 'not_approver'; end if;

  select x.* into v from app.reviews x where x.run_id = p_run and x.batch_id = p_batch;
  if v.id is not null then  -- pressing the same button twice is harmless; changing one's mind is not possible
    return case when v.decision = p_decision and v.reviewer_id = me then 'ok' else 'already_decided' end;
  end if;
  select x.* into r from app.runs x where x.id = p_run and x.batch_id = p_batch;
  if r.id is null or b.status <> 'ready_for_processing' or b.revision <> p_revision or r.revision <> b.revision then return 'stale'; end if;
  if r.status <> 'ready_for_review' then return 'not_ready'; end if;

  insert into app.reviews (owner_id, batch_id, revision, run_id, reviewer_id, decision, comment, snapshot)
  values (b.owner_id, b.id, b.revision, r.id, me, p_decision, nullif(btrim(p_comment), ''), app.review_snapshot(r)) returning id into v_review;
  if p_decision = 'approved' then
    -- A load of an earlier revision that no worker has picked up yet would block this one.
    perform app.close_load(x.id, 'superseded', 'batch_revised', 'The batch was revised after it was approved, so nothing was loaded.')
       from app.loads x where x.batch_id = b.id and x.status in ('queued', 'loading');
    insert into app.loads (owner_id, batch_id, review_id, requested_by) values (b.owner_id, b.id, v_review, me);
  end if;
  return 'ok';
end $$;

-- After a failed load: the approval still stands, so queue a new load. Nothing is prepared again.
create function app.retry_load(p_batch uuid, p_revision int) returns text
language plpgsql security definer set search_path = '' as $$
declare me uuid := app.current_user_id(); b app.batches; l app.loads; v app.reviews; r app.runs;
begin
  select x.* into b from app.batches x where x.id = p_batch and x.owner_id = me for update;
  if b.id is null then return 'not_found'; end if;
  if not exists (select 1 from app.approvers a where a.user_id = me) then return 'not_approver'; end if;
  select x.* into l from app.loads x where x.batch_id = p_batch order by x.created_at desc, x.id limit 1;
  select x.* into v from app.reviews x where x.id = l.review_id;
  select x.* into r from app.runs x where x.id = v.run_id;
  if l.id is not null and (b.status <> 'ready_for_processing' or b.revision <> p_revision or v.revision <> b.revision
     or v.decision <> 'approved' or r.status <> 'ready_for_review' or app.review_snapshot(r) is distinct from v.snapshot) then return 'stale'; end if;
  if l.status in ('queued', 'loading') then return 'ok'; end if;  -- already on its way
  if l.status is distinct from 'failed' then return 'not_failed'; end if;
  insert into app.loads (owner_id, batch_id, review_id, requested_by) values (b.owner_id, b.id, v.id, me);
  return 'ok';
end $$;

create function worker_api.claim_load()
returns table (load_id uuid, claim_token uuid, batch_id uuid, attempt int, files jsonb)
language sql security definer set search_path = '' as $$ select * from app.claim_load(null) $$;

-- Exactly this batch, or no row. STRICT: a null id returns no row, because null means "any" in the shared function.
create function worker_api.claim_batch_load(p_batch uuid)
returns table (load_id uuid, claim_token uuid, batch_id uuid, attempt int, files jsonb)
language sql strict security definer set search_path = '' as $$ select * from app.claim_load(p_batch) $$;

create function worker_api.stage_rows(p_load uuid, p_token uuid, p_dataset text, p_rows jsonb) returns text
language plpgsql security definer set search_path = '' as $$
declare held text;
begin
  held := app.hold_load(p_load, p_token);
  if held <> 'ok' then return held; end if;
  insert into app.staging (load_id, dataset, source_row, data)
  select p_load, p_dataset, (x ->> 'source_row')::int, x - 'source_row' from jsonb_array_elements(p_rows) x;
  return 'ok';
end $$;

-- Everything or nothing. Approved rows go in, the batch becomes "loaded" and the log row is written in one transaction.
create function worker_api.load_batch(p_load uuid, p_token uuid) returns text
language plpgsql security definer set search_path = '' as $$
declare
  b app.batches; l app.loads; v app.reviews; r app.runs; held text; d text;
  staged int; added int; differ int; early int; tally jsonb := '{}'; clashes text[] := '{}';
begin
  select x.* into b from app.batches x join app.loads y on y.batch_id = x.id where y.id = p_load for update of x;
  select x.* into l from app.loads x where x.id = p_load for update;
  select x.* into v from app.reviews x where x.id = l.review_id;
  perform set_config('app.loading_batch', b.id::text, true);

  -- Asked again after success: say so and write nothing. This comes first, because a loaded batch fails the check below.
  if b.status = 'loaded' then
    if l.status = 'loaded' and l.claim_token = p_token
       and exists (select 1 from analytics.load_log g where g.batch_id = b.id and g.load_id = l.id and g.snapshot = v.snapshot) then
      return 'already_loaded';
    end if;
    raise exception 'batch % was loaded by another load', b.id;
  end if;

  held := app.hold_load(p_load, p_token);
  if held <> 'ok' then return held; end if;
  select x.* into r from app.runs x where x.id = v.run_id;
  if v.decision <> 'approved' or r.status <> 'ready_for_review' or app.review_snapshot(r) is distinct from v.snapshot then
    perform app.close_load(p_load, 'failed', 'approval_mismatch', 'The prepared result is no longer the one that was approved. Nothing was loaded.');
    return 'failed';
  end if;
  foreach d in array b.expected_datasets loop
    select count(*) into staged from app.staging s where s.load_id = p_load and s.dataset = d;
    if staged is distinct from (v.snapshot #>> array['datasets', d, 'clean'])::int then
      perform app.close_load(p_load, 'failed', 'row_count_mismatch', format('The %s file doesn''t have the number of rows that was approved. Nothing was loaded.', d));
      return 'failed';
    end if;
  end loop;
  -- One load at a time per user, so another load can't add a conflicting row between the insert and the comparison.
  perform pg_advisory_xact_lock(hashtextextended('verity_load:' || b.owner_id, 0));

  begin  -- a savepoint: an error or a conflict below undoes every row of this block
    foreach d in array array['customers', 'policies', 'claims'] loop  -- parents first
      continue when d <> all (b.expected_datasets);
      if d = 'customers' then
        insert into analytics.customers (owner_id, customer_id, age, gender, region, join_date, load_id, source_row)
        select b.owner_id, data ->> 'customer_id', (data ->> 'age')::int, data ->> 'gender', data ->> 'region', (data ->> 'join_date')::date, p_load, source_row
          from app.staging where load_id = p_load and dataset = d on conflict (owner_id, customer_id) do nothing;
        get diagnostics added = row_count;
        select count(*) into differ from app.staging s join analytics.customers t on t.owner_id = b.owner_id and t.customer_id = s.data ->> 'customer_id'
         where s.load_id = p_load and s.dataset = d and (t.age, t.gender, t.region, t.join_date)
               is distinct from ((s.data ->> 'age')::int, s.data ->> 'gender', s.data ->> 'region', (s.data ->> 'join_date')::date);
      elsif d = 'policies' then
        insert into analytics.policies (owner_id, policy_id, customer_id, type, premium, start_date, end_date, load_id, source_row)
        select b.owner_id, data ->> 'policy_id', data ->> 'customer_id', data ->> 'type', (data ->> 'premium')::numeric, (data ->> 'start_date')::date, (data ->> 'end_date')::date, p_load, source_row
          from app.staging where load_id = p_load and dataset = d on conflict (owner_id, policy_id) do nothing;
        get diagnostics added = row_count;
        select count(*) into differ from app.staging s join analytics.policies t on t.owner_id = b.owner_id and t.policy_id = s.data ->> 'policy_id'
         where s.load_id = p_load and s.dataset = d and (t.customer_id, t.type, t.premium, t.start_date, t.end_date)
               is distinct from (s.data ->> 'customer_id', s.data ->> 'type', (s.data ->> 'premium')::numeric, (s.data ->> 'start_date')::date, (s.data ->> 'end_date')::date);
      else
        insert into analytics.claims (owner_id, claim_id, policy_id, claim_date, amount, status, load_id, source_row)
        select b.owner_id, data ->> 'claim_id', data ->> 'policy_id', (data ->> 'claim_date')::date, (data ->> 'amount')::numeric, data ->> 'status', p_load, source_row
          from app.staging where load_id = p_load and dataset = d on conflict (owner_id, claim_id) do nothing;
        get diagnostics added = row_count;
        select count(*) into differ from app.staging s join analytics.claims t on t.owner_id = b.owner_id and t.claim_id = s.data ->> 'claim_id'
         where s.load_id = p_load and s.dataset = d and (t.policy_id, t.claim_date, t.amount, t.status)
               is distinct from (s.data ->> 'policy_id', (s.data ->> 'claim_date')::date, (s.data ->> 'amount')::numeric, s.data ->> 'status');
        -- Preparation checks this too. The database doesn't rely on it.
        select count(*) into early from analytics.claims c join analytics.policies p on p.owner_id = c.owner_id and p.policy_id = c.policy_id
         where c.owner_id = b.owner_id and c.load_id = p_load and c.claim_date < p.start_date;
        if early > 0 then raise exception using errcode = 'VL002'; end if;
      end if;
      tally := tally || jsonb_build_object(d, jsonb_build_object('added', added, 'alreadyThere', (v.snapshot #>> array['datasets', d, 'clean'])::int - added));
      if differ > 0 then clashes := clashes || format('%s in %s', differ, d); end if;
    end loop;
    if cardinality(clashes) > 0 then raise exception using errcode = 'VL001'; end if;

    insert into analytics.load_log (batch_id, owner_id, load_id, snapshot, counts) values (b.id, b.owner_id, p_load, v.snapshot, tally);
    update app.batches set status = 'loaded', updated_at = now() where id = b.id;
    update app.loads set counts = tally where id = p_load;
  exception
    when sqlstate 'VL001' then
      perform app.close_load(p_load, 'failed', 'different_rows', format('Some rows have a reference that is already loaded with different details: %s. Nothing was loaded or overwritten.', array_to_string(clashes, ', ')));
      return 'failed';
    when sqlstate 'VL002' then
      perform app.close_load(p_load, 'failed', 'before_parent', format('Claims dated before their policy starts: %s. Nothing was loaded.', early));
      return 'failed';
    when foreign_key_violation then
      perform app.close_load(p_load, 'failed', 'missing_parent', format('The %s file refers to a record that isn''t loaded. Nothing was loaded.', d));
      return 'failed';
    when data_exception or integrity_constraint_violation then  -- the error text could quote a row, so only its code is kept
      perform app.close_load(p_load, 'failed', 'invalid_data', format('The %s file has a value that analytics doesn''t accept (%s). Nothing was loaded.', d, sqlstate));
      return 'failed';
  end;
  perform app.close_load(p_load, 'loaded', null, null);
  return 'loaded';
end $$;

-- The worker's own problems. 'queued' means "try again later" and turns into 'failed' after the third attempt.
create function worker_api.finish_load(p_load uuid, p_token uuid, p_status text, p_code text, p_message text) returns text
language plpgsql security definer set search_path = '' as $$
declare held text;
begin
  if p_status not in ('failed', 'queued') then raise exception 'only load_batch can end a load as %', p_status; end if;
  held := app.hold_load(p_load, p_token);
  if held <> 'ok' then return held; end if;
  if p_status = 'queued' and (select attempt from app.loads where id = p_load) >= 3 then p_status := 'failed'; end if;
  perform app.close_load(p_load, p_status, p_code, left(p_message, 500));
  return p_status;
end $$;

create function worker_api.next_load_at() returns timestamptz
language sql stable security definer set search_path = '' as
$$ select min(coalesce(lease_until, now())) from app.loads where status in ('queued', 'loading') $$;

revoke all on function app.review_files(uuid), app.decide_review(uuid, int, uuid, text, text), app.retry_load(uuid, int), worker_api.claim_load(), worker_api.claim_batch_load(uuid),
  worker_api.stage_rows(uuid, uuid, text, jsonb), worker_api.load_batch(uuid, uuid), worker_api.finish_load(uuid, uuid, text, text, text), worker_api.next_load_at() from public;
grant execute on function app.review_files(uuid), app.decide_review(uuid, int, uuid, text, text), app.retry_load(uuid, int) to verity_api;
grant execute on function worker_api.claim_load(), worker_api.claim_batch_load(uuid), worker_api.stage_rows(uuid, uuid, text, jsonb),
  worker_api.load_batch(uuid, uuid), worker_api.finish_load(uuid, uuid, text, text, text), worker_api.next_load_at() to verity_worker;

set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema app, worker_api from verity_fn_owner;
