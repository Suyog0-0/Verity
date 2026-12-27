-- V3, milestone M3: the worker can read what was suggested, and writes it into the plan beside what the person answered. It still makes no rule from it.
-- NOT for the live database before V3 is released: docs/v3/roadmap.md. No table, function or policy of V2 is changed.
-- Only a database that calls itself disposable takes this (scripts/setup_test_db.sh). The live one doesn't, so a mistaken "supabase db push" stops here and changes nothing.
do $$ begin
  if coalesce(current_setting('verity.disposable', true), '') <> 'yes' then raise exception 'V3 migrations are only for disposable databases: docs/v3/architecture.md'; end if;
end $$;

-- The checked reply again, with its numbers for questions and facts replaced by the real question and by what Verity measured. Written once, together with the reply.
alter table app.suggestions add column proposal jsonb
  check (jsonb_typeof(proposal) = 'object' and proposal ?& array['questions', 'answers', 'notes'] and octet_length(proposal::text) <= 400000);
alter table app.suggestions add check (proposal is null or status = 'ready');

grant create on schema app, worker_api to verity_fn_owner;
set role verity_fn_owner;
drop function app.finish_suggestion(uuid, text, jsonb);

-- Ends the caller's own, once: with a reply, or with the reason there is none. If the run has moved on meanwhile, the reply isn't kept.
create function app.finish_suggestion(p_id uuid, p_failure text, p_body jsonb, p_proposal jsonb) returns boolean
language plpgsql security definer set search_path = '' as $$
declare s app.suggestions; waits boolean;
begin
  select x.* into s from app.suggestions x where x.id = p_id and x.owner_id = app.current_user_id();
  select r.status = 'awaiting_answers' and b.status = 'ready_for_processing' and b.revision = r.revision into waits
    from app.runs r join app.batches b on b.id = r.batch_id where r.id = s.run_id for update of r;
  update app.suggestions x set finished_at = now(), failure = p_failure, body = case when waits then p_body end, proposal = case when waits then p_proposal end,
         status = case when p_failure is not null then 'failed' when waits then 'ready' else 'outdated' end
   where x.id = s.id and x.status = 'working';
  return found;
end $$;

-- What was suggested for the questions of the caller's run, newest first, each with the number of the answer that counts now. A suggestion is left out as a
-- whole if one of its questions no longer applies, or if the values were measured again after it was made: then its evidence is about something else.
create function worker_api.run_suggestions(p_run uuid, p_token uuid) returns jsonb
language plpgsql security definer set search_path = '' as $$
declare held text;
begin
  held := app.hold_run(p_run, p_token);
  if held <> 'ok' then return to_jsonb(held); end if;
  return coalesce((
    select jsonb_agg(jsonb_build_object('id', s.id, 'provider', c.provider, 'model', c.model, 'promptVersion', s.prompt_version, 'schemaVersion', s.schema_version, 'notes', s.proposal -> 'notes',
             'answers', (select coalesce(jsonb_agg((e - 'question') || jsonb_build_object('key', q.key, 'answer', (select max(a.version) from app.answers a where a.question_id = q.id)) order by n), '[]')
                           from jsonb_array_elements(s.proposal -> 'answers') with ordinality x (e, n) join app.questions q on q.id = (e ->> 'question')::uuid and q.run_id = s.run_id)) order by s.created_at desc)
      from app.suggestions s
      left join lateral (select l.provider, l.model from app.ai_calls l where l.correlation_id = s.id order by l.created_at desc limit 1) c on true
     where s.run_id = p_run and s.status = 'ready' and s.proposal is not null
       and not exists (select 1 from app.questions q where q.run_id = s.run_id and s.proposal -> 'questions' ? q.id::text
                          and (q.retired_at is not null or app.question_round(q.body) = 3
                               and exists (select 1 from app.run_steps t where t.run_id = s.run_id and t.status = 'profiling' and t.detail ? 'datasets' and t.finished_at > s.created_at)))), '[]');
end $$;

revoke all on function app.finish_suggestion(uuid, text, jsonb, jsonb), worker_api.run_suggestions(uuid, uuid) from public;
grant execute on function app.finish_suggestion(uuid, text, jsonb, jsonb) to verity_api;
grant execute on function worker_api.run_suggestions(uuid, uuid) to verity_worker;
set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema app, worker_api from verity_fn_owner;
