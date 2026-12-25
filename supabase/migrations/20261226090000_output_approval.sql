-- Phase 4: the second approval. After the cleaning, a run stops until a person approved the exact cleaned files, and only those
-- files are then checked by Great Expectations.
-- Additive for stored data: one new table, new statuses. No row is changed or deleted, and every status and value that was allowed
-- before still is. Needs 20261225200000. The worker's functions are replaced, so a worker from before this migration can still ask
-- and propose, but can no longer check or finish anything: update the worker with it. Explained in docs/learn/phase-4-output-approval.md.

-- ---------- Runs and approvals ----------
alter table app.runs
  drop constraint runs_status_check,
  add constraint runs_status_check check (status in (
    'queued', 'verifying_inputs', 'profiling', 'generating_rules', 'plan_frozen', 'executing',  -- plan_frozen: only in old runs
    'validating_outputs', 'repairing', 'storing', 'ready_for_review', 'failed', 'blocked', 'superseded',
    'awaiting_answers', 'awaiting_approval', 'checking_approval', 'plan_rejected',
    'awaiting_output_review', 'checking_output', 'output_rejected'));

-- Every cleaned result a person was asked about: what it holds, and the fingerprint of that. Nobody can update or delete a row.
create table app.outputs (
  id           uuid primary key default gen_random_uuid(),
  owner_id     uuid not null,
  run_id       uuid not null,
  plan_version int  not null,
  hash         text not null check (hash ~ '^[0-9a-f]{64}$'),  -- of the manifest, which holds the fingerprint of every file
  manifest     jsonb not null check (octet_length(manifest::text) <= 500000),
  artifacts    jsonb not null,  -- the same files with their storage paths; the API can't read this column
  created_at   timestamptz not null default now(),
  unique (run_id, plan_version),
  unique (run_id, hash),
  foreign key (owner_id, run_id) references app.runs (owner_id, id),
  foreign key (run_id, plan_version) references app.plans (run_id, version)
);
alter table app.outputs enable row level security;
alter table app.outputs force row level security;
create policy api_own_rows on app.outputs for select to verity_api using (owner_id = (select app.current_user_id()));
create policy worker_functions on app.outputs for all to verity_fn_owner using (true) with check (true);
grant select (id, owner_id, run_id, plan_version, hash, manifest, created_at) on app.outputs to verity_api;
grant select, insert on app.outputs to verity_fn_owner;

alter table app.approvals
  drop constraint approvals_invalidated_by_check,
  add constraint approvals_invalidated_by_check check (invalidated_by in ('answer_changed', 'new_plan', 'output_returned')),
  add foreign key (run_id, output_hash) references app.outputs (run_id, hash);

-- ---------- Helpers (not callable by the API or the worker) ----------
-- The one definition of "approved output": the newest plan's own result, still under a valid first approval, not withdrawn since.
create function app.output_approval(r app.runs) returns uuid
language sql stable set search_path = '' as $$
  select a.id from app.approvals a join app.outputs o on o.run_id = a.run_id and o.plan_version = a.plan_version and o.hash = a.output_hash
   where a.run_id = r.id and a.owner_id = r.owner_id and a.batch_id = r.batch_id and a.revision = r.revision
     and a.stage = 'output' and a.decision = 'approved' and a.invalidated_at is null and a.approver_id = r.owner_id
     and a.plan_version = r.plan_version and a.plan_hash = r.plan_hash and a.inputs = r.files
     and a.transformation_version = o.manifest ->> 'transformationVersion'
     and app.plan_approval(r) is not null $$;

-- As before. A run whose output was approved goes on with that output: it is never cleaned again.
create or replace function app.claim_run(p_batch uuid)
returns table (run_id uuid, claim_token uuid, owner_id uuid, batch_id uuid, revision int, attempt int, sealed_on date,
               expected_datasets text[], files jsonb, plan jsonb, plan_version int, plan_hash text,
               profile jsonb, questions jsonb, approval jsonb)
language plpgsql set search_path = '' as $$
#variable_conflict use_column
declare stale record; v_run uuid;
begin
  insert into app.runs (owner_id, batch_id, revision, files)
  select b.owner_id, b.id, b.revision, e.payload -> 'files'
    from app.batches b
    join app.events e on e.owner_id = b.owner_id and e.batch_id = b.id and e.revision = b.revision and e.type = 'batch_ready'
   where b.status = 'ready_for_processing' and b.sealed_at is not null
     and b.id <> '7e57e3a1-0000-4000-8000-000000000003'  -- the owner's retained Phase 3 test batch is never prepared
     and (p_batch is null or b.id = p_batch)
     and not exists (select 1 from app.runs r where r.batch_id = b.id and r.revision = b.revision)
  on conflict do nothing;

  for stale in
    select r.id, b.status <> 'ready_for_processing' or b.revision <> r.revision as moved_on
      from app.runs r join app.batches b on b.id = r.batch_id
     where (p_batch is null or b.id = p_batch)
       and r.finished_at is null and (r.status = 'queued' or r.status like 'awaiting%' or r.lease_until <= now())
       and (b.status <> 'ready_for_processing' or b.revision <> r.revision
            or (r.attempt - r.tries_from >= 3 and r.status <> 'queued' and r.status not like 'awaiting%'))
     for update of b, r skip locked
  loop
    if stale.moved_on then
      perform app.close_run(stale.id, 'superseded', 'batch_revised', 'The batch was revised before this run finished.');
    else
      perform app.close_run(stale.id, 'failed', 'worker_stopped', 'The preparation worker stopped three times during this run.');
    end if;
  end loop;

  select r.id into v_run
    from app.batches b join app.runs r on r.batch_id = b.id
   where (p_batch is null or b.id = p_batch)
     and r.finished_at is null and r.attempt - r.tries_from < 3 and b.status = 'ready_for_processing' and b.revision = r.revision
     and r.status not like 'awaiting%'
     and (r.lease_until is null or r.lease_until <= now())
   order by r.created_at limit 1 for update of b, r skip locked;
  if v_run is null then return; end if;

  update app.run_steps s set finished_at = now(), detail = '{"stopped": "worker_stopped"}' where s.run_id = v_run and s.finished_at is null;
  update app.runs r set attempt = r.attempt + 1, claim_token = gen_random_uuid(),
         status = case when app.output_approval(r) is not null then 'checking_output'
                       when app.plan_approval(r) is not null then 'checking_approval'
                       when exists (select 1 from app.run_steps s where s.run_id = r.id and s.status = 'profiling' and s.detail ? 'datasets') then 'generating_rules'
                       else 'verifying_inputs' end,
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
         r.plan, r.plan_version, r.plan_hash,
         (select s.detail from app.run_steps s where s.run_id = r.id and s.status = 'profiling' and s.detail ? 'datasets' order by s.id desc limit 1),
         (select jsonb_agg(jsonb_build_object('key', q.key, 'required', q.required, 'body', q.body,
                   'decision', (select a.decision from app.answers a where a.question_id = q.id order by a.version desc limit 1)) order by q.position)
            from app.questions q where q.run_id = r.id),
         (select jsonb_build_object('id', a.id, 'planVersion', a.plan_version, 'planHash', a.plan_hash, 'inputs', a.inputs, 'output',
                   (select jsonb_build_object('id', v.id, 'hash', o.hash, 'manifest', o.manifest, 'artifacts', o.artifacts)
                      from app.approvals v join app.outputs o on o.run_id = v.run_id and o.hash = v.output_hash where v.id = app.output_approval(r)))
            from app.approvals a where a.id = app.plan_approval(r))
    from app.runs r join app.batches b on b.id = r.batch_id where r.id = v_run;
end $$;

revoke all on function app.output_approval(app.runs) from public;
grant execute on function app.output_approval(app.runs) to verity_fn_owner;

-- ---------- Functions others may call: owned by verity_fn_owner, which owns no tables and is subject to RLS ----------
grant usage, create on schema worker_api to verity_fn_owner;
grant create on schema app to verity_fn_owner;
set role verity_fn_owner;

-- As before, and the checks can only begin on an approved output: whatever a worker believes, this is where an unapproved one stops.
create or replace function worker_api.advance_run(p_run uuid, p_token uuid, p_result jsonb, p_next text) returns text
language plpgsql security definer set search_path = '' as $$
declare held text; r app.runs;
begin
  held := app.hold_run(p_run, p_token);
  if held <> 'ok' then return held; end if;
  select x.* into r from app.runs x where x.id = p_run;

  if (r.status, p_next) not in (
    ('verifying_inputs', 'profiling'), ('profiling', 'generating_rules'),
    ('checking_approval', 'executing'), ('checking_output', 'validating_outputs'),  -- from 'executing' only submit_output leads on
    ('validating_outputs', 'repairing'), ('validating_outputs', 'storing')) then
    raise exception 'a run cannot go from % to %', r.status, p_next;
  end if;
  if p_next = 'executing' and (app.plan_approval(r) is null or (p_result ->> 'planSha256') is distinct from r.plan_hash) then
    raise exception 'this plan has no valid approval';
  elsif p_next in ('validating_outputs', 'storing') and app.output_approval(r) is null
     or p_next = 'validating_outputs' and not exists (select 1 from app.approvals a where a.id = app.output_approval(r) and a.output_hash = p_result ->> 'outputSha256') then
    raise exception 'this output has no valid approval';
  elsif p_next = 'storing' and (p_result ->> 'passed') is distinct from 'true' then
    raise exception 'only a validated result can be stored';
  end if;

  update app.run_steps set detail = p_result, finished_at = now() where run_id = p_run and finished_at is null;
  insert into app.run_steps (owner_id, run_id, attempt, status) values (r.owner_id, p_run, r.attempt, p_next);
  update app.runs set status = p_next where id = p_run;
  return 'ok';
end $$;

-- The cleaned files are stored: record exactly what they are, and wait for a person. The only way on from cleaning.
create function worker_api.submit_output(p_run uuid, p_token uuid, p_manifest jsonb, p_hash text, p_artifacts jsonb) returns text
language plpgsql security definer set search_path = '' as $$
declare held text; r app.runs;
begin
  held := app.hold_run(p_run, p_token);
  if held <> 'ok' then return held; end if;
  select x.* into r from app.runs x where x.id = p_run;
  if r.status <> 'executing' or app.plan_approval(r) is null then raise exception 'only the result of an approved plan can be handed over'; end if;
  if (p_manifest ->> 'run', p_manifest ->> 'batch', p_manifest ->> 'revision', p_manifest ->> 'planVersion', p_manifest ->> 'planSha256')
       is distinct from (r.id::text, r.batch_id::text, r.revision::text, r.plan_version::text, r.plan_hash)
     or p_manifest -> 'inputs' is distinct from r.files or p_manifest ->> 'transformationVersion' is null then
    raise exception 'the output is not for this run and its approved plan';
  end if;
  if coalesce(jsonb_array_length(p_manifest -> 'files'), 0) = 0
     or p_manifest -> 'files' is distinct from (select jsonb_agg(f - 'path' order by n) from jsonb_array_elements(p_artifacts) with ordinality x (f, n))
     or exists (select 1 from jsonb_array_elements(p_artifacts) f where f ->> 'path' like '%..%' or not coalesce(
          starts_with(f ->> 'path', format('preparation/%s/%s/r%s/%s/', r.owner_id, r.batch_id, r.revision, r.id)), false)) then
    raise exception 'the stored files are not this run''s own';
  end if;

  insert into app.outputs (owner_id, run_id, plan_version, hash, manifest, artifacts)
  values (r.owner_id, r.id, r.plan_version, p_hash, p_manifest, p_artifacts);
  perform app.wait_for_person(p_run, 'awaiting_output_review', jsonb_build_object('planVersion', r.plan_version, 'outputSha256', p_hash));
  return 'ok';
end $$;

-- End the run. 'queued' means "try again later" and turns into 'failed' after the third try.
create or replace function worker_api.finish_run(p_run uuid, p_token uuid, p_status text, p_code text, p_message text,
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
  if p_status = 'ready_for_review' and not exists (  -- what is kept is what was approved, down to the stored files
       select 1 from app.approvals a join app.outputs o on o.run_id = a.run_id and o.hash = a.output_hash
        where a.id = app.output_approval(r) and o.artifacts = p_artifacts) then
    raise exception 'only the approved output can be kept';
  end if;
  if p_status = 'queued' and r.attempt - r.tries_from >= 3 then p_status := 'failed'; end if;

  update app.run_steps set detail = p_result where run_id = p_run and finished_at is null;
  update app.runs set report = coalesce(p_report, report), artifacts = coalesce(p_artifacts, artifacts) where id = p_run;
  perform app.close_run(p_run, p_status, p_code, left(p_message, 500));
  return p_status;
end $$;

create or replace function worker_api.next_run_at() returns timestamptz
language sql stable security definer set search_path = '' as
$$ select min(coalesce(lease_until, now())) from app.runs where finished_at is null and status not like 'awaiting%' $$;

-- As before, with every status that waits for a person.
create or replace function worker_api.overview()
returns table (worker text, host text, started_at timestamptz, seen_at timestamptz, waiting int, retrying int, oldest_waiting timestamptz,
               working int, failed int, done int, last_done timestamptz)
language sql stable security definer set search_path = '' as $$
  with jobs (worker, state, attempts, since, ended) as (
    select 'prepare', case when r.status in ('failed', 'blocked') then 'failed' when r.status = 'ready_for_review' then 'done' when r.finished_at is not null then 'dropped'
                           when r.status like 'awaiting%' then 'person'
                           when r.status = 'queued' or r.lease_until <= now() then 'waiting' else 'working' end, r.attempt - r.tries_from, r.created_at, r.finished_at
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

-- As before, and also for the files of an output that waits for its decision.
create or replace function app.review_files(p_run uuid) returns jsonb
language sql stable security definer set search_path = '' as $$
  select jsonb_build_object('outputs', case r.status when 'ready_for_review' then r.artifacts else
           (select o.artifacts from app.outputs o where o.run_id = r.id and o.plan_version = r.plan_version) end, 'inputs', (
           select jsonb_agg(jsonb_build_object('dataset', u.dataset, 'path', u.object_path))
             from jsonb_array_elements(r.files) f join app.uploads u on u.id = (f ->> 'uploadId')::uuid and u.owner_id = r.owner_id and u.batch_id = r.batch_id))
    from app.runs r
   where r.id = p_run and r.owner_id = app.current_user_id() and r.status in ('ready_for_review', 'awaiting_output_review') $$;

-- The second decision. The caller names the fingerprint they were shown, so nobody can approve a result they haven't seen. It locks
-- the batch, then the run, as the worker's functions do. "Ask for changes" also withdraws the plan's approval: the answers can
-- change, and what follows is a new plan, a new result and two new approvals.
create function app.decide_output(p_batch uuid, p_run uuid, p_hash text, p_decision text, p_comment text) returns text
language plpgsql security definer set search_path = '' as $$
declare me uuid := app.current_user_id(); b app.batches; r app.runs; o app.outputs; v app.approvals;
begin
  select x.* into b from app.batches x where x.id = p_batch and x.owner_id = me for update;
  select x.* into r from app.runs x where x.id = p_run and x.batch_id = b.id for update;
  if r.id is null then return 'not_found'; end if;
  if not exists (select 1 from app.approvers a where a.user_id = me) then return 'not_approver'; end if;
  select x.* into o from app.outputs x where x.run_id = r.id and x.hash = p_hash;
  if o.id is null or b.status <> 'ready_for_processing' or b.revision <> r.revision or o.plan_version <> r.plan_version then return 'stale'; end if;
  select x.* into v from app.approvals x where x.run_id = r.id and x.stage = 'output' and x.output_hash = o.hash;
  if v.id is not null then return case when v.decision = p_decision and v.approver_id = me and v.invalidated_at is null then 'ok' else 'already_decided' end; end if;
  if r.status <> 'awaiting_output_review' or app.plan_approval(r) is null then return 'not_ready'; end if;
  if p_decision = 'revision_requested' and not exists (select 1 from app.questions q where q.run_id = r.id) then return 'nothing_to_change'; end if;

  insert into app.approvals (owner_id, batch_id, revision, run_id, stage, plan_version, plan_hash, inputs, transformation_version, output_hash, approver_id, decision, comment)
  values (r.owner_id, r.batch_id, r.revision, r.id, 'output', r.plan_version, r.plan_hash, r.files, o.manifest ->> 'transformationVersion', o.hash, me, p_decision, nullif(btrim(p_comment), ''));
  if p_decision = 'approved' then
    update app.runs set status = 'queued' where id = r.id;
    perform pg_catalog.pg_notify('verity_prepare', '');
  elsif p_decision = 'rejected' then
    perform app.close_run(r.id, 'output_rejected', 'output_rejected', 'You rejected the cleaned result, so it was never checked or loaded.');
  else
    perform app.withdraw_approval(r.id, 'output_returned');
    update app.runs set status = 'awaiting_answers' where id = r.id;
  end if;
  return 'ok';
end $$;

revoke all on function worker_api.submit_output(uuid, uuid, jsonb, text, jsonb), app.decide_output(uuid, uuid, text, text, text) from public;
grant execute on function worker_api.submit_output(uuid, uuid, jsonb, text, jsonb) to verity_worker;
grant execute on function app.decide_output(uuid, uuid, text, text, text) to verity_api;

set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema worker_api from verity_fn_owner;
revoke create on schema app from verity_fn_owner;
