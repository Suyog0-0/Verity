-- Unfamiliar files: how a file is laid out, which of its columns is which, and how its numbers and ids are written.
-- Additive for stored data: two new columns, both empty on existing rows, and one index in place of a constraint. No row is changed or
-- deleted. Needs 20261226090000. Update the API and the preparation worker with it: a worker from before it can't read such a file, and
-- stops the run instead. Explained in docs/learn/phase-4-columns.md.

-- ---------- Tables ----------
-- How the API read the file when it was checked. Empty for a CSV with exactly the columns Verity uses, which is every older upload.
alter table app.uploads add column layout jsonb check (jsonb_typeof(layout) = 'object' and octet_length(layout::text) <= 2000);
grant update (layout) on app.uploads to verity_api;

-- A question that no longer applies, because an answer about the file or its columns changed. Neither it nor its answers are deleted.
alter table app.questions add column retired_at timestamptz;
alter table app.questions drop constraint questions_run_id_key_key;
create unique index questions_one_open on app.questions (run_id, key) where retired_at is null;
grant update (retired_at) on app.questions to verity_fn_owner;

-- ---------- Helpers (not callable by the API or the worker) ----------
-- First how the file is laid out, then its columns, then its values: each round follows from the answers before it.
create function app.question_round(body jsonb) returns int
language sql immutable set search_path = '' as $$ select case body ->> 'subject' when 'format' then 1 when 'column' then 2 else 3 end $$;

-- As before, and for a single choice: the answer is one the question offers.
create or replace function app.valid_answer(q jsonb, a jsonb) returns boolean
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
    when q ->> 'subject' in ('format', 'column', 'number', 'id') then
      a - 'choice' = '{}' and jsonb_typeof(a -> 'choice') = 'string' and exists (select 1 from jsonb_array_elements(q -> 'choices') c where c -> 'value' = a -> 'choice')
    else false end, false) $$;

create or replace function app.unanswered(p_run uuid) returns boolean
language sql stable set search_path = '' as $$
  select exists (select 1 from app.questions q where q.run_id = p_run and q.required and q.retired_at is null
                                                 and not exists (select 1 from app.answers a where a.question_id = q.id)) $$;

-- What was measured, unless an answer about the file or its columns came later: then it has to be measured again.
create function app.profile_of(p_run uuid) returns jsonb
language sql stable set search_path = '' as $$
  select s.detail from app.run_steps s
   where s.run_id = p_run and s.status = 'profiling' and s.detail ? 'datasets'
     and not exists (select 1 from app.answers a join app.questions q on q.id = a.question_id
                      where q.run_id = p_run and app.question_round(q.body) < 3 and a.answered_at >= s.started_at)
   order by s.id desc limit 1 $$;

-- As before, with each file's layout, the questions that still apply, and a profile only while it is up to date.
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
                       when app.profile_of(r.id) is not null then 'generating_rules'
                       else 'verifying_inputs' end,
         lease_until = now() + interval '20 minutes', started_at = coalesce(r.started_at, now()), outcome_code = null, outcome_message = null
   where r.id = v_run;
  insert into app.run_steps (owner_id, run_id, attempt, status) select r.owner_id, r.id, r.attempt, r.status from app.runs r where r.id = v_run;

  return query
  select r.id, r.claim_token, r.owner_id, r.batch_id, r.revision, r.attempt, (b.sealed_at at time zone 'utc')::date, b.expected_datasets,
         -- Matched on the batch as well as the id, so an event can't point at another batch's file.
         (select jsonb_agg(jsonb_build_object('dataset', f ->> 'dataset', 'uploadId', f ->> 'uploadId', 'sha256', f ->> 'sha256',
                   'accepted', coalesce(u.status = 'valid' and u.dataset = f ->> 'dataset' and u.sha256 = f ->> 'sha256', false),
                   'path', u.object_path, 'sizeBytes', u.size_bytes, 'layout', u.layout))
            from jsonb_array_elements(r.files) f
            left join app.uploads u on u.id = (f ->> 'uploadId')::uuid and u.batch_id = r.batch_id and u.owner_id = r.owner_id),
         r.plan, r.plan_version, r.plan_hash,
         app.profile_of(r.id),
         (select jsonb_agg(jsonb_build_object('key', q.key, 'required', q.required, 'body', q.body,
                   'decision', (select a.decision from app.answers a where a.question_id = q.id order by a.version desc limit 1)) order by q.position)
            from app.questions q where q.run_id = r.id and q.retired_at is null),
         (select jsonb_build_object('id', a.id, 'planVersion', a.plan_version, 'planHash', a.plan_hash, 'inputs', a.inputs, 'output',
                   (select jsonb_build_object('id', v.id, 'hash', o.hash, 'manifest', o.manifest, 'artifacts', o.artifacts)
                      from app.approvals v join app.outputs o on o.run_id = v.run_id and o.hash = v.output_hash where v.id = app.output_approval(r)))
            from app.approvals a where a.id = app.plan_approval(r))
    from app.runs r join app.batches b on b.id = r.batch_id where r.id = v_run;
end $$;

revoke all on function app.question_round(jsonb), app.profile_of(uuid) from public;
grant execute on function app.question_round(jsonb), app.profile_of(uuid) to verity_fn_owner;

-- ---------- Functions others may call: owned by verity_fn_owner, which owns no tables and is subject to RLS ----------
grant create on schema worker_api, app to verity_fn_owner;
set role verity_fn_owner;

-- The worker's questions. There can be three rounds, and the run waits for a person after each.
create or replace function worker_api.ask_questions(p_run uuid, p_token uuid, p_questions jsonb) returns text
language plpgsql security definer set search_path = '' as $$
declare held text; r app.runs;
begin
  held := app.hold_run(p_run, p_token);
  if held <> 'ok' then return held; end if;
  select x.* into r from app.runs x where x.id = p_run;
  if r.status not in ('profiling', 'generating_rules') or jsonb_array_length(p_questions) not between 1 and 40
     or exists (select 1 from jsonb_array_elements(p_questions) q where (app.question_round(q -> 'body') < 3) <> (r.status = 'profiling')) then
    raise exception 'at most 40 questions at once: about the file while it is measured, about its values while the rules are worked out';
  end if;
  -- The same question as before an answer about the columns changed: it comes back with the answer it already had.
  update app.questions o set retired_at = null
    from jsonb_array_elements(p_questions) q
   where o.id = (select x.id from app.questions x where x.run_id = r.id and x.key = q ->> 'key' and x.body = q -> 'body' and x.retired_at is not null order by x.created_at desc limit 1);
  insert into app.questions (owner_id, run_id, key, position, required, body)
  select r.owner_id, r.id, q ->> 'key', n, (q ->> 'required')::boolean, q -> 'body' from jsonb_array_elements(p_questions) with ordinality x (q, n)
   where not exists (select 1 from app.questions o where o.run_id = r.id and o.key = q ->> 'key' and o.retired_at is null);
  perform app.wait_for_person(p_run, 'awaiting_answers', jsonb_build_object('questions', jsonb_array_length(p_questions)));
  return 'ok';
end $$;

-- As before. A new answer about the file or its columns also retires the questions that followed from the old one.
create or replace function app.answer_question(p_batch uuid, p_question uuid, p_decision jsonb, p_typed text) returns text
language plpgsql security definer set search_path = '' as $$
declare me uuid := app.current_user_id(); b app.batches; r app.runs; q app.questions; last app.answers;
begin
  select x.* into b from app.batches x where x.id = p_batch and x.owner_id = me for update;
  select x.* into q from app.questions x where x.id = p_question and x.owner_id = me;
  select x.* into r from app.runs x where x.id = q.run_id and x.batch_id = b.id for update;
  if r.id is null then return 'not_found'; end if;
  if b.status <> 'ready_for_processing' or b.revision <> r.revision or q.retired_at is not null then return 'stale'; end if;
  if r.status not in ('awaiting_answers', 'awaiting_approval', 'queued') then return 'too_late'; end if;
  if not app.valid_answer(q.body, p_decision) then return 'invalid_answer'; end if;

  select x.* into last from app.answers x where x.question_id = q.id order by x.version desc limit 1;
  if last.decision = p_decision then return 'ok'; end if;  -- sent twice, or nothing really changed
  insert into app.answers (owner_id, question_id, version, decision, typed, answered_by)
  values (me, q.id, coalesce(last.version, 0) + 1, p_decision, nullif(btrim(p_typed), ''), me);
  -- What was asked afterwards followed from the old answer. Those questions leave the page, and their answers stay on record.
  update app.questions x set retired_at = now()
   where x.run_id = r.id and x.retired_at is null and app.question_round(q.body) < 3 and app.question_round(x.body) > app.question_round(q.body);
  perform app.withdraw_approval(r.id, 'answer_changed');
  update app.runs set status = 'awaiting_answers', lease_until = null, tries_from = attempt, outcome_code = null, outcome_message = null where id = r.id;
  return 'ok';
end $$;

set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema worker_api, app from verity_fn_owner;
