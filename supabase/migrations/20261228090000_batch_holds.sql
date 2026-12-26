-- A hold keeps an open batch from being finished, and so from being prepared or loaded, until an administrator removes it.
-- Workers only ever take batches that are 'ready_for_processing', so "held means open" is the whole rule. It binds every role.
alter table app.batches
  add column held_at     timestamptz,
  add column held_reason text check (btrim(held_reason) <> '' and length(held_reason) <= 500),
  add constraint batches_held_with_reason check ((held_at is null) = (held_reason is null)),
  add constraint batches_held_stays_open  check (held_at is null or status = 'collecting');

alter table app.events drop constraint events_type_check,
  add constraint events_type_check check (type in ('upload_accepted', 'batch_ready', 'batch_revised', 'notification_requeued', 'batch_held', 'batch_released'));

-- While held, nothing about the batch changes: not its files, its revision or the reason it is held.
create function app.keep_held_batch() returns trigger
language plpgsql set search_path = '' as $$
begin
  if new.held_at is not null then
    raise exception 'batch % is on hold', old.id using errcode = 'check_violation';
  end if;
  return new;
end $$;
create trigger batches_held before update on app.batches
  for each row when (old.held_at is not null and new is distinct from old) execute function app.keep_held_batch();

create function app.keep_held_uploads() returns trigger
language plpgsql set search_path = '' as $$
declare v_held timestamptz;
begin
  -- The lock makes an upload and a hold wait for each other, whoever comes first.
  select b.held_at into v_held from app.batches b where b.id = new.batch_id for share;
  if v_held is not null then
    raise exception 'batch % is on hold', new.batch_id using errcode = 'check_violation';
  end if;
  return new;
end $$;
create trigger uploads_held before insert or update on app.uploads
  for each row execute function app.keep_held_uploads();

-- The API may insert batches and events, but it can neither create a hold nor write a hold's history.
create policy api_no_holds on app.batches as restrictive for insert to verity_api with check (held_at is null);
create policy api_no_hold_events on app.events as restrictive for insert to verity_api with check (type not in ('batch_held', 'batch_released'));

-- Setup only, like app.approvers: run by "postgres" through scripts/hold_batch.py. One batch at a time, always with a reason.
create function app.hold_batch(p_batch uuid, p_reason text) returns void
language plpgsql set search_path = '' as $$
declare b app.batches;
begin
  select x.* into b from app.batches x where x.id = p_batch for update;
  if b.id is null then raise exception 'there is no batch %', p_batch; end if;
  if b.held_at is not null then raise exception 'batch % is already on hold', p_batch; end if;
  if b.status <> 'collecting' then raise exception 'batch % is finished: only an open batch can be held', p_batch; end if;
  if btrim(coalesce(p_reason, '')) = '' then raise exception 'a reason is required'; end if;
  update app.batches set held_at = now(), held_reason = btrim(p_reason), updated_at = now() where id = b.id;
  insert into app.events (owner_id, batch_id, revision, type, dedupe_key, payload)
    values (b.owner_id, b.id, b.revision, 'batch_held', 'batch_held:' || gen_random_uuid(), jsonb_build_object('reason', btrim(p_reason), 'by', session_user));
end $$;

create function app.release_batch(p_batch uuid, p_reason text) returns void
language plpgsql set search_path = '' as $$
declare b app.batches;
begin
  select x.* into b from app.batches x where x.id = p_batch for update;
  if b.id is null then raise exception 'there is no batch %', p_batch; end if;
  if b.held_at is null then raise exception 'batch % is not on hold', p_batch; end if;
  if btrim(coalesce(p_reason, '')) = '' then raise exception 'a reason is required'; end if;
  update app.batches set held_at = null, held_reason = null, updated_at = now() where id = b.id;
  insert into app.events (owner_id, batch_id, revision, type, dedupe_key, payload)
    values (b.owner_id, b.id, b.revision, 'batch_released', 'batch_released:' || gen_random_uuid(),
            jsonb_build_object('reason', btrim(p_reason), 'by', session_user, 'heldReason', b.held_reason));
end $$;

revoke all on function app.hold_batch(uuid, text), app.release_batch(uuid, text), app.keep_held_batch(), app.keep_held_uploads() from public;
