-- Phase 4: preparation runs and their audit trail.
-- Additive only: two new tables, five worker functions, one trigger, and read access for the function owner.
-- No existing table, column, row, constraint or policy is changed. Explained in docs/learn/phase-4.md.

-- ---------- Tables ----------
-- One run per sealed revision of a batch. The unique key is what makes a repeated event harmless.
create table app.runs (
  id              uuid primary key default gen_random_uuid(),
  owner_id        uuid not null,
  batch_id        uuid not null,
  revision        int  not null,
  status          text not null default 'queued' check (status in (
                    'queued', 'verifying_inputs', 'profiling', 'generating_rules', 'plan_frozen', 'executing',
                    'validating_outputs', 'repairing', 'storing',
                    'ready_for_review', 'failed', 'blocked', 'superseded')),
  attempt         int  not null default 0 check (attempt between 0 and 3),  -- claims so far; also the fence in storage paths
  claim_token     uuid,
  lease_until     timestamptz,  -- working: the claim ends then. queued: don't start before then.
  files           jsonb not null,  -- exactly what the batch_ready event listed
  plan            jsonb,
  plan_version    int check (plan_version between 1 and 3),  -- the first plan plus at most two repairs
  plan_hash       text check (plan_hash ~ '^[0-9a-f]{64}$'),
  outcome_code    text,
  outcome_message text,
  report          jsonb,
  artifacts       jsonb,  -- storage paths and fingerprints; the API can't read this column
  created_at      timestamptz not null default now(),
  started_at      timestamptz,
  finished_at     timestamptz,
  unique (batch_id, revision),
  unique (owner_id, id),
  foreign key (owner_id, batch_id) references app.batches (owner_id, id)
);
create index runs_open on app.runs (created_at) where finished_at is null;

-- What each stage did, in order. A row is opened when a stage starts and closed once, with its result.
create table app.run_steps (
  id          bigint generated always as identity primary key,
  owner_id    uuid not null,
  run_id      uuid not null,
  attempt     int  not null,
  status      text not null,
  detail      jsonb check (octet_length(detail::text) <= 500000),
  started_at  timestamptz not null default now(),
  finished_at timestamptz,
  foreign key (owner_id, run_id) references app.runs (owner_id, id)
);
create index run_steps_run on app.run_steps (run_id, id);

-- ---------- Wake-up call ----------
create function app.wake_prepare_worker() returns trigger
language plpgsql set search_path = '' as $$
begin
  perform pg_catalog.pg_notify('verity_prepare', '');
  return null;
end $$;
create trigger events_batch_ready after insert on app.events
  for each row when (new.type = 'batch_ready') execute function app.wake_prepare_worker();

-- ---------- Row-level security ----------
alter table app.runs      enable row level security;
alter table app.runs      force  row level security;
alter table app.run_steps enable row level security;
alter table app.run_steps force  row level security;

-- The API only reads, and only its user's rows.
create policy api_own_rows on app.runs      for select to verity_api using (owner_id = (select app.current_user_id()));
create policy api_own_rows on app.run_steps for select to verity_api using (owner_id = (select app.current_user_id()));
grant select (id, owner_id, batch_id, revision, status, attempt, plan_version, plan_hash, outcome_code, outcome_message,
              report, created_at, started_at, finished_at) on app.runs to verity_api;
grant select on app.run_steps to verity_api;

create policy worker_functions on app.runs      for all    to verity_fn_owner using (true) with check (true);
create policy worker_functions on app.run_steps for all    to verity_fn_owner using (true) with check (true);
create policy worker_functions on app.uploads   for select to verity_fn_owner using (true);
create policy worker_functions on app.events    for select to verity_fn_owner using (true);
create policy worker_functions on app.batches   for select to verity_fn_owner using (true);
-- Locking a row (FOR UPDATE) needs an update right on some column. The functions never write to batches.
create policy worker_lock on app.batches for update to verity_fn_owner using (true) with check (true);
grant select, insert, update on app.runs, app.run_steps to verity_fn_owner;
grant select on app.uploads, app.events, app.batches to verity_fn_owner;
grant update (updated_at) on app.batches to verity_fn_owner;
grant insert on app.email_outbox to verity_fn_owner;

-- ---------- Helpers (not callable by the worker) ----------
-- Closes a run for good, or puts it back in the queue, and queues at most one email about the result.
create function app.close_run(p_run uuid, p_status text, p_code text, p_message text) returns void
language plpgsql set search_path = '' as $$
declare r app.runs;
begin
  update app.run_steps set finished_at = now(), detail = coalesce(detail, jsonb_build_object('stopped', p_code))
   where run_id = p_run and finished_at is null;
  update app.runs set status = p_status, claim_token = null, outcome_code = p_code, outcome_message = p_message,
         lease_until = case when p_status = 'queued' then now() + make_interval(mins => (array[1, 5, 5])[attempt]) end,
         finished_at = case when p_status <> 'queued' then now() end
   where id = p_run returning * into r;

  if p_status in ('ready_for_review', 'failed', 'blocked') then
    insert into app.email_outbox (owner_id, batch_id, event_type, dedupe_key, recipient, payload)
    select r.owner_id, r.batch_id, 'preparation_finished', 'prepared:' || r.id, o.recipient,
           jsonb_build_object('batchId', r.batch_id, 'revision', r.revision, 'status', p_status, 'message', p_message,
                              'finishedAt', r.finished_at, 'totals', r.report -> 'totals')
      from app.email_outbox o where o.batch_id = r.batch_id and o.owner_id = r.owner_id
     order by o.created_at desc limit 1
    on conflict (dedupe_key) do nothing;
  end if;
end $$;

-- Locks the batch, then the run (always in that order), and says whether this worker may still write.
create function app.hold_run(p_run uuid, p_token uuid) returns text
language plpgsql set search_path = '' as $$
declare b app.batches; r app.runs;
begin
  select x.* into b from app.batches x join app.runs y on y.batch_id = x.id where y.id = p_run for update of x;
  select x.* into r from app.runs x where x.id = p_run for update;
  if r.claim_token is distinct from p_token or p_token is null or r.lease_until <= now() then return 'lost_claim'; end if;
  if b.status <> 'ready_for_processing' or b.revision <> r.revision then
    perform app.close_run(p_run, 'superseded', 'batch_revised', 'The batch was revised while this run was working, so the run stopped.');
    return 'superseded';
  end if;
  update app.runs set lease_until = now() + interval '20 minutes' where id = p_run;
  return 'ok';
end $$;

-- ---------- Worker functions ----------
-- Queue a run for every newly sealed batch, tidy up abandoned ones, then claim the oldest that is due.
create function worker_api.claim_run()
returns table (run_id uuid, claim_token uuid, owner_id uuid, batch_id uuid, revision int, attempt int, sealed_on date,
               expected_datasets text[], files jsonb, plan jsonb, plan_version int, plan_hash text)
language plpgsql security definer set search_path = '' as $$
#variable_conflict use_column
declare stale record; v_batch uuid; v_run uuid;
begin
  insert into app.runs (owner_id, batch_id, revision, files)
  select b.owner_id, b.id, b.revision, e.payload -> 'files'
    from app.batches b
    join app.events e on e.owner_id = b.owner_id and e.batch_id = b.id and e.revision = b.revision and e.type = 'batch_ready'
   where b.status = 'ready_for_processing' and b.sealed_at is not null
     and b.id <> '7e57e3a1-0000-4000-8000-000000000003'  -- the owner's retained Phase 3 test batch is never prepared
     and not exists (select 1 from app.runs r where r.batch_id = b.id and r.revision = b.revision)
  on conflict do nothing;

  for stale in
    select r.id, r.attempt, b.status <> 'ready_for_processing' or b.revision <> r.revision as moved_on
      from app.runs r join app.batches b on b.id = r.batch_id
     where r.finished_at is null and (r.status = 'queued' or r.lease_until <= now())
       and (b.status <> 'ready_for_processing' or b.revision <> r.revision or (r.attempt >= 3 and r.status <> 'queued'))
     for update of b, r skip locked
  loop
    if stale.moved_on then
      perform app.close_run(stale.id, 'superseded', 'batch_revised', 'The batch was revised before this run finished.');
    else
      perform app.close_run(stale.id, 'failed', 'worker_stopped', 'The preparation worker stopped three times during this run.');
    end if;
  end loop;

  select b.id, r.id into v_batch, v_run
    from app.batches b join app.runs r on r.batch_id = b.id
   where r.finished_at is null and r.attempt < 3 and b.status = 'ready_for_processing' and b.revision = r.revision
     and (r.lease_until is null or r.lease_until <= now())
   order by r.created_at limit 1 for update of b, r skip locked;
  if v_run is null then return; end if;

  update app.run_steps s set finished_at = now(), detail = '{"stopped": "worker_stopped"}' where s.run_id = v_run and s.finished_at is null;
  update app.runs r set status = 'verifying_inputs', attempt = r.attempt + 1, claim_token = gen_random_uuid(),
         lease_until = now() + interval '20 minutes', started_at = coalesce(r.started_at, now()), outcome_code = null, outcome_message = null
   where r.id = v_run;
  insert into app.run_steps (owner_id, run_id, attempt, status) select r.owner_id, r.id, r.attempt, r.status from app.runs r where r.id = v_run;

  return query
  select r.id, r.claim_token, r.owner_id, r.batch_id, r.revision, r.attempt, (b.sealed_at at time zone 'utc')::date, b.expected_datasets,
         -- Matched on the batch as well as the id, so an event can't point at another batch's file.
         (select jsonb_agg(jsonb_build_object('dataset', f ->> 'dataset', 'uploadId', f ->> 'uploadId', 'sha256', f ->> 'sha256',
                   'accepted', coalesce(u.status = 'valid' and u.dataset = f ->> 'dataset' and u.sha256 = f ->> 'sha256', false),
                   'path', u.object_path, 'sizeBytes', u.size_bytes))
            from jsonb_array_elements(r.files) f
            left join app.uploads u on u.id = (f ->> 'uploadId')::uuid and u.batch_id = r.batch_id and u.owner_id = r.owner_id),
         r.plan, r.plan_version, r.plan_hash
    from app.runs r join app.batches b on b.id = r.batch_id where r.id = v_run;
end $$;

create function worker_api.heartbeat_run(p_run uuid, p_token uuid) returns text
language sql security definer set search_path = '' as $$ select app.hold_run(p_run, p_token) $$;

-- Close the current stage with its result and open the next one. Only the listed moves exist.
create function worker_api.advance_run(p_run uuid, p_token uuid, p_result jsonb, p_next text) returns text
language plpgsql security definer set search_path = '' as $$
declare held text; r app.runs;
begin
  held := app.hold_run(p_run, p_token);
  if held <> 'ok' then return held; end if;
  select x.* into r from app.runs x where x.id = p_run;

  if (r.status, p_next) not in (
    ('verifying_inputs', 'profiling'), ('profiling', 'generating_rules'), ('generating_rules', 'plan_frozen'),
    ('profiling', 'plan_frozen'),  -- a later attempt keeps the plan that was already frozen
    ('plan_frozen', 'executing'), ('executing', 'validating_outputs'),
    ('validating_outputs', 'repairing'), ('repairing', 'plan_frozen'), ('validating_outputs', 'storing')) then
    raise exception 'a run cannot go from % to %', r.status, p_next;
  end if;

  if p_next = 'plan_frozen' and r.status = 'profiling' and r.plan is null then
    raise exception 'there is no frozen plan to reuse';
  elsif p_next = 'plan_frozen' and r.status <> 'profiling' then
    if (p_result ->> 'version')::int is distinct from coalesce(r.plan_version, 0) + 1 or p_result -> 'plan' is null then
      raise exception 'a new plan needs the next version number';
    end if;
    update app.runs set plan = p_result -> 'plan', plan_version = (p_result ->> 'version')::int, plan_hash = p_result ->> 'hash' where id = p_run;
  elsif p_next = 'storing' and (p_result ->> 'passed') is distinct from 'true' then
    raise exception 'only a validated result can be stored';
  end if;

  update app.run_steps set detail = p_result, finished_at = now() where run_id = p_run and finished_at is null;
  insert into app.run_steps (owner_id, run_id, attempt, status) values (r.owner_id, p_run, r.attempt, p_next);
  update app.runs set status = p_next where id = p_run;
  return 'ok';
end $$;

-- End the run. 'queued' means "try again later" and turns into 'failed' after the third attempt.
create function worker_api.finish_run(p_run uuid, p_token uuid, p_status text, p_code text, p_message text,
                                      p_result jsonb, p_report jsonb, p_artifacts jsonb) returns text
language plpgsql security definer set search_path = '' as $$
declare held text; r app.runs;
begin
  held := app.hold_run(p_run, p_token);
  if held <> 'ok' then return held; end if;
  select x.* into r from app.runs x where x.id = p_run;

  if p_status not in ('ready_for_review', 'failed', 'blocked', 'queued') then raise exception 'unknown result %', p_status; end if;
  if p_status = 'ready_for_review' and (r.status <> 'storing' or p_report is null or p_artifacts is null) then
    raise exception 'a run is ready for review only after its validated files are stored';
  end if;
  if p_status = 'queued' and r.attempt >= 3 then p_status := 'failed'; end if;

  update app.run_steps set detail = p_result where run_id = p_run and finished_at is null;
  update app.runs set report = coalesce(p_report, report), artifacts = coalesce(p_artifacts, artifacts) where id = p_run;
  perform app.close_run(p_run, p_status, p_code, left(p_message, 500));
  return p_status;
end $$;

-- When should the worker look again? Null = nothing is open, so sleep until the next wake-up.
create function worker_api.next_run_at() returns timestamptz
language sql stable security definer set search_path = '' as
$$ select min(coalesce(lease_until, now())) from app.runs where finished_at is null $$;

revoke all on function app.wake_prepare_worker(), app.close_run(uuid, text, text, text), app.hold_run(uuid, uuid),
  worker_api.claim_run(), worker_api.heartbeat_run(uuid, uuid), worker_api.advance_run(uuid, uuid, jsonb, text),
  worker_api.finish_run(uuid, uuid, text, text, text, jsonb, jsonb, jsonb), worker_api.next_run_at() from public;
grant execute on function app.close_run(uuid, text, text, text), app.hold_run(uuid, uuid) to verity_fn_owner;
grant execute on function worker_api.claim_run(), worker_api.heartbeat_run(uuid, uuid), worker_api.advance_run(uuid, uuid, jsonb, text),
  worker_api.finish_run(uuid, uuid, text, text, text, jsonb, jsonb, jsonb), worker_api.next_run_at() to verity_worker;

-- Same pattern as Phase 3: the functions belong to a role that owns no tables and is subject to RLS.
grant usage, create on schema worker_api to verity_fn_owner;
alter function worker_api.claim_run()                                                          owner to verity_fn_owner;
alter function worker_api.heartbeat_run(uuid, uuid)                                            owner to verity_fn_owner;
alter function worker_api.advance_run(uuid, uuid, jsonb, text)                                 owner to verity_fn_owner;
alter function worker_api.finish_run(uuid, uuid, text, text, text, jsonb, jsonb, jsonb)        owner to verity_fn_owner;
alter function worker_api.next_run_at()                                                        owner to verity_fn_owner;
revoke create on schema worker_api from verity_fn_owner;
