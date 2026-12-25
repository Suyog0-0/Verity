-- Phase 3: a run stops to ask a person what it can't know, and no cleaning code runs before a person approved the exact plan.
-- Additive for stored data: four new tables and one new column. No row is changed or deleted, and every status and value that was
-- allowed before still is. The worker's functions are replaced, so a worker from before this migration can read files and measure
-- them, but can no longer clean anything. Explained in docs/learn/phase-3-approvals.md.

-- ---------- Runs ----------
alter table app.runs
  add column tries_from int not null default 0,  -- the attempt at which a person last handed the run back: only later ones count as tries
  drop constraint runs_status_check,
  drop constraint runs_attempt_check,
  drop constraint runs_plan_version_check,
  add constraint runs_status_check check (status in (
    'queued', 'verifying_inputs', 'profiling', 'generating_rules', 'plan_frozen', 'executing',  -- plan_frozen: only in runs from before this migration
    'validating_outputs', 'repairing', 'storing', 'ready_for_review', 'failed', 'blocked', 'superseded',
    'awaiting_answers', 'awaiting_approval', 'checking_approval', 'plan_rejected')),
  add constraint runs_attempt_check check (attempt >= 0 and attempt - tries_from between 0 and 3),
  add constraint runs_plan_version_check check (plan_version >= 1);
grant select (tries_from) on app.runs to verity_api;

-- ---------- Tables ----------
-- What the worker couldn't decide. Never changed once asked. The body holds the counts, the choices and why it matters.
create table app.questions (
  id         uuid primary key default gen_random_uuid(),
  owner_id   uuid not null,
  run_id     uuid not null,
  key        text not null,
  position   int  not null,
  required   boolean not null,
  body       jsonb not null check (octet_length(body::text) <= 20000),
  created_at timestamptz not null default now(),
  unique (run_id, key),
  unique (owner_id, id),
  foreign key (owner_id, run_id) references app.runs (owner_id, id)
);

-- Every answer ever given. The highest version is the one that counts, and nobody can update or delete a row.
create table app.answers (
  id          bigint generated always as identity primary key,
  owner_id    uuid not null,
  question_id uuid not null,
  version     int  not null check (version >= 1),
  decision    jsonb not null,  -- checked by app.valid_answer: the only part that has any effect
  typed       text check (length(typed) between 1 and 500),  -- the person's own words, kept for the record only
  answered_by uuid not null,
  answered_at timestamptz not null default now(),
  unique (question_id, version),
  foreign key (owner_id, question_id) references app.questions (owner_id, id)
);

-- Every version of a run's plan, exactly as its fingerprint was taken. Nobody can update or delete a row.
create table app.plans (
  id         uuid primary key default gen_random_uuid(),
  owner_id   uuid not null,
  run_id     uuid not null,
  version    int  not null check (version >= 1),
  origin     text not null check (origin in ('first', 'answers', 'repair')),
  plan       jsonb not null,
  hash       text not null check (hash ~ '^[0-9a-f]{64}$'),
  facts      jsonb not null,  -- row counts and warnings to show beside the plan
  created_at timestamptz not null default now(),
  unique (run_id, version),
  foreign key (owner_id, run_id) references app.runs (owner_id, id)
);

-- What a person decided about one exact plan (stage 'plan', enforced below) or about one exact output before it is checked (stage
-- 'output': the place for it is ready, but no function writes it and nothing waits for it until phase 4).
create table app.approvals (
  id                     uuid primary key default gen_random_uuid(),
  owner_id               uuid not null,
  batch_id               uuid not null,
  revision               int  not null,
  run_id                 uuid not null,
  stage                  text not null check (stage in ('plan', 'output')),
  plan_version           int  not null,
  plan_hash              text not null,
  inputs                 jsonb not null,  -- the uploads and their fingerprints
  transformation_version text,
  output_hash            text,
  approver_id            uuid not null,
  decision               text not null check (decision in ('approved', 'rejected', 'revision_requested')),
  comment                text check (length(comment) between 1 and 1000),
  decided_at             timestamptz not null default now(),
  invalidated_at         timestamptz,
  invalidated_by         text check (invalidated_by in ('answer_changed', 'new_plan')),
  check (decision = 'approved' or comment is not null),
  check ((invalidated_at is null) = (invalidated_by is null)),
  check (case stage when 'output' then output_hash is not null and transformation_version is not null else output_hash is null and transformation_version is null end),
  foreign key (owner_id, batch_id) references app.batches (owner_id, id),
  foreign key (owner_id, run_id) references app.runs (owner_id, id),
  foreign key (run_id, plan_version) references app.plans (run_id, version)
);
create unique index approvals_one_decision on app.approvals (run_id, stage, plan_version, coalesce(output_hash, ''));
create index approvals_batch on app.approvals (owner_id, batch_id);

do $$
declare t text;
begin
  foreach t in array array['questions', 'answers', 'plans', 'approvals'] loop
    execute format('alter table app.%I enable row level security', t);
    execute format('alter table app.%I force row level security', t);
    execute format('create policy api_own_rows on app.%I for select to verity_api using (owner_id = (select app.current_user_id()))', t);
    execute format('create policy worker_functions on app.%I for all to verity_fn_owner using (true) with check (true)', t);
    execute format('grant select on app.%I to verity_api', t);
    execute format('grant select, insert on app.%I to verity_fn_owner', t);
  end loop;
end $$;
grant update (invalidated_at, invalidated_by) on app.approvals to verity_fn_owner;

-- ---------- Helpers (not callable by the API or the worker) ----------
-- Does the answer choose only from what the question offered? Then it can't hold anything else, such as SQL or code.
create function app.valid_answer(q jsonb, a jsonb) returns boolean
language sql immutable set search_path = '' as $$
  select coalesce(case
    when jsonb_typeof(a) <> 'object' then false
    when q ->> 'subject' = 'spelling' then
      a - 'map' = '{}' and jsonb_typeof(a -> 'map') = 'object'
      and (select array_agg(k order by k) from jsonb_object_keys(case when jsonb_typeof(a -> 'map') = 'object' then a -> 'map' else '{}' end) k)
        = (select array_agg(f ->> 'value' order by f ->> 'value') from jsonb_array_elements(q -> 'found') f)
      and not exists (select 1 from jsonb_each(case when jsonb_typeof(a -> 'map') = 'object' then a -> 'map' else '{}' end) e
                       where e.value <> 'null' and not (q -> 'allowed') @> jsonb_build_array(e.value))
    when q ->> 'subject' = 'date' then
      a - 'formats' = '{}' and jsonb_typeof(a -> 'formats') = 'array' and (q -> 'allowed') @> (a -> 'formats')
      and (q ->> 'kind' = 'multiple' or jsonb_array_length(a -> 'formats') <= 1)
    else false end, false) $$;

create function app.unanswered(p_run uuid) returns boolean
language sql stable set search_path = '' as $$
  select exists (select 1 from app.questions q where q.run_id = p_run and q.required and not exists (select 1 from app.answers a where a.question_id = q.id)) $$;

-- The one definition of "approved": this run's newest plan, these exact files, not withdrawn by a later change.
create function app.plan_approval(r app.runs) returns uuid
language sql stable set search_path = '' as $$
  select a.id from app.approvals a join app.plans p on p.run_id = a.run_id and p.version = a.plan_version and p.hash = a.plan_hash
   where a.run_id = r.id and a.owner_id = r.owner_id and a.batch_id = r.batch_id and a.revision = r.revision
     and a.stage = 'plan' and a.decision = 'approved' and a.invalidated_at is null
     and a.plan_version = r.plan_version and a.plan_hash = r.plan_hash and a.inputs = r.files and p.plan = r.plan
     and not app.unanswered(r.id) $$;

create function app.withdraw_approval(p_run uuid, p_why text) returns void
language sql set search_path = '' as $$
  update app.approvals set invalidated_at = now(), invalidated_by = p_why
   where run_id = p_run and decision = 'approved' and invalidated_at is null $$;

-- The worker lets go of the run. Nobody can claim it until a person has done their part.
create function app.wait_for_person(p_run uuid, p_status text, p_detail jsonb) returns void
language plpgsql set search_path = '' as $$
begin
  update app.run_steps set detail = p_detail, finished_at = now() where run_id = p_run and finished_at is null;
  update app.runs set status = p_status, claim_token = null, lease_until = null, tries_from = attempt where id = p_run;
end $$;

-- As before, with tries counted from when a person last handed the run back.
create or replace function app.close_run(p_run uuid, p_status text, p_code text, p_message text) returns void
language plpgsql set search_path = '' as $$
declare r app.runs;
begin
  update app.run_steps set finished_at = now(), detail = coalesce(detail, jsonb_build_object('stopped', p_code))
   where run_id = p_run and finished_at is null;
  update app.runs set status = p_status, claim_token = null, outcome_code = p_code, outcome_message = p_message,
         lease_until = case when p_status = 'queued' then now() + make_interval(mins => (array[1, 5, 5])[attempt - tries_from]) end,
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

-- ---------- Claiming ----------
grant usage, create on schema worker_api to verity_fn_owner;
set role verity_fn_owner;
drop function worker_api.claim_run();
drop function worker_api.claim_batch_run(uuid);
set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
drop function app.claim_run(uuid);

-- As before, but a run that waits for a person is never handed out, and each claim starts at the stage the run is really at.
create function app.claim_run(p_batch uuid)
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
       and r.finished_at is null and (r.status in ('queued', 'awaiting_answers', 'awaiting_approval') or r.lease_until <= now())
       and (b.status <> 'ready_for_processing' or b.revision <> r.revision
            or (r.attempt - r.tries_from >= 3 and r.status not in ('queued', 'awaiting_answers', 'awaiting_approval')))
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
     and r.status not in ('awaiting_answers', 'awaiting_approval')
     and (r.lease_until is null or r.lease_until <= now())
   order by r.created_at limit 1 for update of b, r skip locked;
  if v_run is null then return; end if;

  update app.run_steps s set finished_at = now(), detail = '{"stopped": "worker_stopped"}' where s.run_id = v_run and s.finished_at is null;
  update app.runs r set attempt = r.attempt + 1, claim_token = gen_random_uuid(),
         status = case when app.plan_approval(r) is not null then 'checking_approval'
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
         (select jsonb_build_object('id', a.id, 'planVersion', a.plan_version, 'planHash', a.plan_hash, 'inputs', a.inputs)
            from app.approvals a where a.id = app.plan_approval(r))
    from app.runs r join app.batches b on b.id = r.batch_id where r.id = v_run;
end $$;

revoke all on function app.valid_answer(jsonb, jsonb), app.unanswered(uuid), app.plan_approval(app.runs), app.withdraw_approval(uuid, text),
  app.wait_for_person(uuid, text, jsonb), app.claim_run(uuid) from public;
grant execute on function app.valid_answer(jsonb, jsonb), app.unanswered(uuid), app.plan_approval(app.runs), app.withdraw_approval(uuid, text),
  app.wait_for_person(uuid, text, jsonb), app.claim_run(uuid) to verity_fn_owner;

-- ---------- Functions others may call: owned by verity_fn_owner, which owns no tables and is subject to RLS ----------
grant create on schema app to verity_fn_owner;
set role verity_fn_owner;

create function worker_api.claim_run()
returns table (run_id uuid, claim_token uuid, owner_id uuid, batch_id uuid, revision int, attempt int, sealed_on date,
               expected_datasets text[], files jsonb, plan jsonb, plan_version int, plan_hash text, profile jsonb, questions jsonb, approval jsonb)
language sql security definer set search_path = '' as $$ select * from app.claim_run(null) $$;

-- Exactly this batch, or no row. STRICT: a null id returns no row instead of reaching the shared function, where null means any.
create function worker_api.claim_batch_run(p_batch uuid)
returns table (run_id uuid, claim_token uuid, owner_id uuid, batch_id uuid, revision int, attempt int, sealed_on date,
               expected_datasets text[], files jsonb, plan jsonb, plan_version int, plan_hash text, profile jsonb, questions jsonb, approval jsonb)
language sql strict security definer set search_path = '' as $$ select * from app.claim_run(p_batch) $$;

-- Close the current stage with its result and open the next one. Only the listed moves exist, and the one that starts the cleaning
-- code asks for the approval again: whatever a worker believes, this is where an unapproved plan stops.
create or replace function worker_api.advance_run(p_run uuid, p_token uuid, p_result jsonb, p_next text) returns text
language plpgsql security definer set search_path = '' as $$
declare held text; r app.runs;
begin
  held := app.hold_run(p_run, p_token);
  if held <> 'ok' then return held; end if;
  select x.* into r from app.runs x where x.id = p_run;

  if (r.status, p_next) not in (
    ('verifying_inputs', 'profiling'), ('profiling', 'generating_rules'),
    ('checking_approval', 'executing'), ('executing', 'validating_outputs'),
    ('validating_outputs', 'repairing'), ('validating_outputs', 'storing')) then
    raise exception 'a run cannot go from % to %', r.status, p_next;
  end if;
  if p_next = 'executing' and (app.plan_approval(r) is null or (p_result ->> 'planSha256') is distinct from r.plan_hash) then
    raise exception 'this plan has no valid approval';
  elsif p_next = 'storing' and (p_result ->> 'passed') is distinct from 'true' then
    raise exception 'only a validated result can be stored';
  end if;

  update app.run_steps set detail = p_result, finished_at = now() where run_id = p_run and finished_at is null;
  insert into app.run_steps (owner_id, run_id, attempt, status) values (r.owner_id, p_run, r.attempt, p_next);
  update app.runs set status = p_next where id = p_run;
  return 'ok';
end $$;

-- The worker's questions, once per run. The run then waits for a person.
create function worker_api.ask_questions(p_run uuid, p_token uuid, p_questions jsonb) returns text
language plpgsql security definer set search_path = '' as $$
declare held text; r app.runs;
begin
  held := app.hold_run(p_run, p_token);
  if held <> 'ok' then return held; end if;
  select x.* into r from app.runs x where x.id = p_run;
  if r.status <> 'generating_rules' or jsonb_array_length(p_questions) not between 1 and 40 then
    raise exception 'questions can only be asked while the rules are being worked out, at most 40 of them';
  end if;
  insert into app.questions (owner_id, run_id, key, position, required, body)
  select r.owner_id, r.id, q ->> 'key', n, (q ->> 'required')::boolean, q -> 'body' from jsonb_array_elements(p_questions) with ordinality x (q, n);
  perform app.wait_for_person(p_run, 'awaiting_answers', jsonb_build_object('questions', jsonb_array_length(p_questions)));
  return 'ok';
end $$;

-- A new version of the plan. It says itself which files it is for, and it always waits for its own approval.
create function worker_api.propose_plan(p_run uuid, p_token uuid, p_result jsonb, p_facts jsonb) returns text
language plpgsql security definer set search_path = '' as $$
declare held text; r app.runs; p jsonb := p_result -> 'plan';
begin
  held := app.hold_run(p_run, p_token);
  if held <> 'ok' then return held; end if;
  select x.* into r from app.runs x where x.id = p_run;
  if r.status not in ('generating_rules', 'repairing') then raise exception 'a run cannot propose a plan while it is %', r.status; end if;
  if (p ->> 'version')::int is distinct from coalesce(r.plan_version, 0) + 1 then raise exception 'a new plan needs the next version number'; end if;
  if p ->> 'batch' is distinct from r.batch_id::text or (p ->> 'revision')::int is distinct from r.revision or p -> 'inputs' is distinct from r.files then
    raise exception 'the plan is not for this batch and these files';
  end if;
  if app.unanswered(p_run) then raise exception 'a required question has no answer'; end if;

  insert into app.plans (owner_id, run_id, version, origin, plan, hash, facts)
  values (r.owner_id, r.id, (p ->> 'version')::int,
          case when r.status = 'repairing' then 'repair' when exists (select 1 from app.questions q where q.run_id = r.id) then 'answers' else 'first' end,
          p, p_result ->> 'hash', p_facts);
  update app.runs set plan = p, plan_version = (p ->> 'version')::int, plan_hash = p_result ->> 'hash' where id = p_run;
  perform app.withdraw_approval(p_run, 'new_plan');
  perform app.wait_for_person(p_run, 'awaiting_approval', p_result);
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
  if p_status = 'queued' and r.attempt - r.tries_from >= 3 then p_status := 'failed'; end if;

  update app.run_steps set detail = p_result where run_id = p_run and finished_at is null;
  update app.runs set report = coalesce(p_report, report), artifacts = coalesce(p_artifacts, artifacts) where id = p_run;
  perform app.close_run(p_run, p_status, p_code, left(p_message, 500));
  return p_status;
end $$;

-- Null = nothing is open that a worker could do, so sleep until the next wake-up.
create or replace function worker_api.next_run_at() returns timestamptz
language sql stable security definer set search_path = '' as
$$ select min(coalesce(lease_until, now())) from app.runs where finished_at is null and status not in ('awaiting_answers', 'awaiting_approval') $$;

-- As before, but a run that waits for a person is nobody's work: it is neither waiting for a worker nor worked on.
create or replace function worker_api.overview()
returns table (worker text, host text, started_at timestamptz, seen_at timestamptz, waiting int, retrying int, oldest_waiting timestamptz,
               working int, failed int, done int, last_done timestamptz)
language sql stable security definer set search_path = '' as $$
  with jobs (worker, state, attempts, since, ended) as (
    select 'prepare', case when r.status in ('failed', 'blocked') then 'failed' when r.status = 'ready_for_review' then 'done' when r.finished_at is not null then 'dropped'
                           when r.status in ('awaiting_answers', 'awaiting_approval') then 'person'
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

-- ---------- What a person may do. Who is asking comes from the API's verified token, never from an argument. ----------
-- All three lock the batch, then the run, as the worker's functions do. So a change and a worker that is starting can't overlap:
-- whichever comes first wins, and the other one is refused.

-- An answer may change until a worker starts on the plan. A change withdraws the approval, and the run waits for answers again.
create function app.answer_question(p_batch uuid, p_question uuid, p_decision jsonb, p_typed text) returns text
language plpgsql security definer set search_path = '' as $$
declare me uuid := app.current_user_id(); b app.batches; r app.runs; q app.questions; last app.answers;
begin
  select x.* into b from app.batches x where x.id = p_batch and x.owner_id = me for update;
  select x.* into q from app.questions x where x.id = p_question and x.owner_id = me;
  select x.* into r from app.runs x where x.id = q.run_id and x.batch_id = b.id for update;
  if r.id is null then return 'not_found'; end if;
  if b.status <> 'ready_for_processing' or b.revision <> r.revision then return 'stale'; end if;
  if r.status not in ('awaiting_answers', 'awaiting_approval', 'queued') then return 'too_late'; end if;
  if not app.valid_answer(q.body, p_decision) then return 'invalid_answer'; end if;

  select x.* into last from app.answers x where x.question_id = q.id order by x.version desc limit 1;
  if last.decision = p_decision then return 'ok'; end if;  -- sent twice, or nothing really changed
  insert into app.answers (owner_id, question_id, version, decision, typed, answered_by)
  values (me, q.id, coalesce(last.version, 0) + 1, p_decision, nullif(btrim(p_typed), ''), me);
  perform app.withdraw_approval(r.id, 'answer_changed');
  update app.runs set status = 'awaiting_answers', lease_until = null, tries_from = attempt, outcome_code = null, outcome_message = null where id = r.id;
  return 'ok';
end $$;

create function app.submit_answers(p_batch uuid, p_run uuid) returns text
language plpgsql security definer set search_path = '' as $$
declare me uuid := app.current_user_id(); b app.batches; r app.runs;
begin
  select x.* into b from app.batches x where x.id = p_batch and x.owner_id = me for update;
  select x.* into r from app.runs x where x.id = p_run and x.batch_id = b.id for update;
  if r.id is null then return 'not_found'; end if;
  if b.status <> 'ready_for_processing' or b.revision <> r.revision then return 'stale'; end if;
  if r.status = 'queued' then return 'ok'; end if;  -- sent twice
  if r.status <> 'awaiting_answers' then return 'too_late'; end if;
  if app.unanswered(r.id) then return 'unanswered'; end if;
  update app.runs set status = 'queued' where id = r.id;
  perform pg_catalog.pg_notify('verity_prepare', '');
  return 'ok';
end $$;

-- The caller names the version and the fingerprint they were shown, so nobody can approve a plan they haven't seen.
create function app.decide_plan(p_batch uuid, p_run uuid, p_version int, p_hash text, p_decision text, p_comment text) returns text
language plpgsql security definer set search_path = '' as $$
declare me uuid := app.current_user_id(); b app.batches; r app.runs; v app.approvals;
begin
  select x.* into b from app.batches x where x.id = p_batch and x.owner_id = me for update;
  select x.* into r from app.runs x where x.id = p_run and x.batch_id = b.id for update;
  if r.id is null then return 'not_found'; end if;
  if not exists (select 1 from app.approvers a where a.user_id = me) then return 'not_approver'; end if;
  if b.status <> 'ready_for_processing' or b.revision <> r.revision or r.plan_version is distinct from p_version or r.plan_hash is distinct from p_hash then
    return 'stale';
  end if;
  select x.* into v from app.approvals x where x.run_id = r.id and x.stage = 'plan' and x.plan_version = p_version;
  if v.id is not null then return case when v.decision = p_decision and v.approver_id = me and v.invalidated_at is null then 'ok' else 'already_decided' end; end if;
  if r.status <> 'awaiting_approval' then return 'not_ready'; end if;
  if app.unanswered(r.id) then return 'unanswered'; end if;
  if p_decision = 'revision_requested' and not exists (select 1 from app.questions q where q.run_id = r.id) then return 'nothing_to_change'; end if;

  insert into app.approvals (owner_id, batch_id, revision, run_id, stage, plan_version, plan_hash, inputs, approver_id, decision, comment)
  values (r.owner_id, r.batch_id, r.revision, r.id, 'plan', r.plan_version, r.plan_hash, r.files, me, p_decision, nullif(btrim(p_comment), ''));
  if p_decision = 'approved' then
    update app.runs set status = 'queued' where id = r.id;
    perform pg_catalog.pg_notify('verity_prepare', '');
  elsif p_decision = 'rejected' then
    perform app.close_run(r.id, 'plan_rejected', 'plan_rejected', 'You rejected the plan, so nothing was cleaned.');
  else
    update app.runs set status = 'awaiting_answers' where id = r.id;
  end if;
  return 'ok';
end $$;

revoke all on function worker_api.claim_run(), worker_api.claim_batch_run(uuid), worker_api.ask_questions(uuid, uuid, jsonb), worker_api.propose_plan(uuid, uuid, jsonb, jsonb),
  app.answer_question(uuid, uuid, jsonb, text), app.submit_answers(uuid, uuid), app.decide_plan(uuid, uuid, int, text, text, text) from public;
grant execute on function worker_api.claim_run(), worker_api.claim_batch_run(uuid), worker_api.ask_questions(uuid, uuid, jsonb), worker_api.propose_plan(uuid, uuid, jsonb, jsonb) to verity_worker;
grant execute on function app.answer_question(uuid, uuid, jsonb, text), app.submit_answers(uuid, uuid), app.decide_plan(uuid, uuid, int, text, text, text) to verity_api;

set role postgres;
revoke create on schema worker_api from verity_fn_owner;
revoke create on schema app from verity_fn_owner;
