-- Lets the worker ask for one batch by id, and makes the database keep it to that batch.
-- Nothing stored changes: this moves the claim logic into one shared function and adds a second way to call it.

-- The logic of claim_run() from the Phase 4 migration, with one condition added to each of its three steps
-- (queue, tidy up, claim). Null = any batch. Not callable by the worker.
create function app.claim_run(p_batch uuid)
returns table (run_id uuid, claim_token uuid, owner_id uuid, batch_id uuid, revision int, attempt int, sealed_on date,
               expected_datasets text[], files jsonb, plan jsonb, plan_version int, plan_hash text)
language plpgsql set search_path = '' as $$
#variable_conflict use_column
declare stale record; v_batch uuid; v_run uuid;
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
    select r.id, r.attempt, b.status <> 'ready_for_processing' or b.revision <> r.revision as moved_on
      from app.runs r join app.batches b on b.id = r.batch_id
     where (p_batch is null or b.id = p_batch)
       and r.finished_at is null and (r.status = 'queued' or r.lease_until <= now())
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
   where (p_batch is null or b.id = p_batch)
     and r.finished_at is null and r.attempt < 3 and b.status = 'ready_for_processing' and b.revision = r.revision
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
revoke all on function app.claim_run(uuid) from public;
grant execute on function app.claim_run(uuid) to verity_fn_owner;

-- claim_run() belongs to verity_fn_owner, whose rights postgres may take on but doesn't inherit, so replace it as that role.
grant usage, create on schema worker_api to verity_fn_owner;
set role verity_fn_owner;

-- Same name, result, owner and permissions as before: listening and --once keep working unchanged.
create or replace function worker_api.claim_run()
returns table (run_id uuid, claim_token uuid, owner_id uuid, batch_id uuid, revision int, attempt int, sealed_on date,
               expected_datasets text[], files jsonb, plan jsonb, plan_version int, plan_hash text)
language sql security definer set search_path = '' as $$ select * from app.claim_run(null) $$;

-- Exactly this batch, or no row. STRICT: a null id returns no row instead of reaching the shared function, where null means any.
create function worker_api.claim_batch_run(p_batch uuid)
returns table (run_id uuid, claim_token uuid, owner_id uuid, batch_id uuid, revision int, attempt int, sealed_on date,
               expected_datasets text[], files jsonb, plan jsonb, plan_version int, plan_hash text)
language sql strict security definer set search_path = '' as $$ select * from app.claim_run(p_batch) $$;

revoke all on function worker_api.claim_batch_run(uuid) from public;
grant execute on function worker_api.claim_batch_run(uuid) to verity_worker;

set role postgres;  -- not "reset role": the Supabase CLI may have logged in as another role
revoke create on schema worker_api from verity_fn_owner;
