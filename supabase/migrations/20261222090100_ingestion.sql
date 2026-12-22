-- Phase 3: upload batches, uploaded files, application events and the email outbox.
-- Additive only. Explained in docs/learn/phase-3.md.

-- ---------- Roles ----------
-- The login roles have no password here, so nobody can log in as them until
-- scripts/provision_db_roles.py sets one. None of them can bypass row-level security.
create role verity_fn_owner nologin noinherit nocreatedb nocreaterole;
create role verity_api      login   noinherit nocreatedb nocreaterole connection limit 15;
create role verity_worker   login   noinherit nocreatedb nocreaterole connection limit 5;

create schema app;
create schema worker_api;
revoke all on schema app, worker_api from public;
grant usage on schema app to verity_api, verity_fn_owner;
grant usage on schema worker_api to verity_worker;

-- ---------- Tables ----------
create table app.batches (
  id                uuid primary key,
  owner_id          uuid not null,
  -- 'loaded' is set by Phase 5; the API's policy below cannot write it.
  status            text not null default 'collecting' check (status in ('collecting', 'ready_for_processing', 'loaded')),
  revision          int  not null default 1 check (revision >= 1),
  expected_datasets text[] not null check (cardinality(expected_datasets) between 1 and 3
                                           and expected_datasets <@ array['customers', 'policies', 'claims']),
  sealed_at         timestamptz,
  created_at        timestamptz not null default now(),
  updated_at        timestamptz not null default now(),
  unique (owner_id, id),
  check ((status = 'collecting') = (sealed_at is null))
);
create index batches_owner_created on app.batches (owner_id, created_at desc);

create table app.uploads (
  id            uuid primary key,
  owner_id      uuid not null,
  batch_id      uuid not null,
  revision      int  not null,
  dataset       text not null check (dataset in ('customers', 'policies', 'claims')),
  file_name     text not null check (length(file_name) <= 255),
  object_path   text not null unique,
  sha256        text not null check (sha256 ~ '^[0-9a-f]{64}$'),
  size_bytes    bigint not null check (size_bytes between 1 and 52428800),
  status        text not null default 'receiving' check (status in ('receiving', 'valid', 'invalid', 'superseded')),
  header_valid  boolean,
  reject_code   text,
  reject_reason text,
  superseded_by uuid references app.uploads (id),
  created_at    timestamptz not null default now(),
  validated_at  timestamptz,
  foreign key (owner_id, batch_id) references app.batches (owner_id, id)
);
create index uploads_batch on app.uploads (owner_id, batch_id, created_at desc);
-- At most one current file, and one upload in flight, per dataset. The database guarantees it, not just the API.
create unique index uploads_one_current   on app.uploads (batch_id, dataset) where status = 'valid';
create unique index uploads_one_in_flight on app.uploads (batch_id, dataset) where status = 'receiving';

create table app.events (
  id         bigint generated always as identity primary key,
  owner_id   uuid not null,
  batch_id   uuid not null,
  upload_id  uuid references app.uploads (id),
  revision   int  not null,
  type       text not null check (type in ('upload_accepted', 'batch_ready', 'batch_revised', 'notification_requeued')),
  dedupe_key text not null unique,
  payload    jsonb not null default '{}',
  created_at timestamptz not null default now(),
  foreign key (owner_id, batch_id) references app.batches (owner_id, id)
);
create index events_batch on app.events (owner_id, batch_id, id);

create table app.email_outbox (
  id              uuid primary key default gen_random_uuid(),
  owner_id        uuid not null,
  batch_id        uuid not null,
  event_type      text not null,
  dedupe_key      text not null unique,
  recipient       text not null check (recipient like '%_@_%'),
  payload         jsonb not null,
  status          text not null default 'pending' check (status in ('pending', 'sending', 'sent', 'dead')),
  attempts        int  not null default 0 check (attempts between 0 and 5),
  next_attempt_at timestamptz not null default now(),
  claim_token     uuid,
  lock_until      timestamptz,
  last_error      text,
  created_at      timestamptz not null default now(),
  updated_at      timestamptz not null default now(),
  sent_at         timestamptz,
  dead_at         timestamptz,
  foreign key (owner_id, batch_id) references app.batches (owner_id, id)
);
create index email_outbox_open  on app.email_outbox (next_attempt_at) where status in ('pending', 'sending');
create index email_outbox_batch on app.email_outbox (owner_id, batch_id);

-- ---------- Triggers ----------
create function app.keep_revision_moving_forward() returns trigger
language plpgsql set search_path = '' as $$
begin
  if new.revision < old.revision then
    raise exception 'batch revision cannot go back from % to %', old.revision, new.revision;
  end if;
  return new;
end $$;
create trigger batches_revision before update on app.batches
  for each row execute function app.keep_revision_moving_forward();

-- Wakes the worker. NOTIFY is delivered only if the surrounding transaction commits, and it carries no
-- data: the outbox row is the durable record, so a missed wake-up delays an email but never loses it.
create function app.wake_email_worker() returns trigger
language plpgsql set search_path = '' as $$
begin
  perform pg_catalog.pg_notify('verity_outbox', '');
  return null;
end $$;
create trigger email_outbox_wake after insert or update of status on app.email_outbox
  for each row when (new.status = 'pending') execute function app.wake_email_worker();

-- ---------- Row-level security ----------
-- The API sets app.user_id (from the verified JWT) for one transaction. Unset means no rows at all.
create function app.current_user_id() returns uuid
language sql stable set search_path = '' as
$$ select nullif(pg_catalog.current_setting('app.user_id', true), '')::uuid $$;

alter table app.batches      enable row level security;
alter table app.batches      force  row level security;
alter table app.uploads      enable row level security;
alter table app.uploads      force  row level security;
alter table app.events       enable row level security;
alter table app.events       force  row level security;
alter table app.email_outbox enable row level security;
alter table app.email_outbox force  row level security;

create policy api_own_rows on app.batches for all to verity_api
  using (owner_id = (select app.current_user_id()))
  with check (owner_id = (select app.current_user_id()) and status <> 'loaded');
create policy api_own_rows on app.uploads for all to verity_api
  using (owner_id = (select app.current_user_id())) with check (owner_id = (select app.current_user_id()));
create policy api_own_rows on app.events for all to verity_api
  using (owner_id = (select app.current_user_id())) with check (owner_id = (select app.current_user_id()));
create policy api_own_rows on app.email_outbox for all to verity_api
  using (owner_id = (select app.current_user_id())) with check (owner_id = (select app.current_user_id()));
create policy worker_functions on app.email_outbox for all to verity_fn_owner using (true) with check (true);

-- No DELETE for anyone, and events are append-only.
grant select, insert on app.batches, app.uploads, app.events, app.email_outbox to verity_api;
grant update (status, revision, expected_datasets, sealed_at, updated_at) on app.batches to verity_api;
grant update (status, header_valid, reject_code, reject_reason, superseded_by, validated_at) on app.uploads to verity_api;
grant update (status, attempts, next_attempt_at, updated_at) on app.email_outbox to verity_api;
grant select, update on app.email_outbox to verity_fn_owner;

-- ---------- Worker functions: the only things verity_worker can do ----------
-- Claim up to 5 emails for 10 minutes. First recovers rows whose worker died while sending.
create function worker_api.claim_outbox()
returns table (id uuid, claim_token uuid, event_type text, recipient text, payload jsonb, attempts int)
language plpgsql security definer set search_path = '' as $$
#variable_conflict use_column
begin
  update app.email_outbox set status = 'dead', dead_at = now(), updated_at = now(), claim_token = null, lock_until = null,
         last_error = concat_ws(' | ', last_error, 'lock expired after final attempt')
   where status = 'sending' and lock_until < now() and attempts >= 5;
  update app.email_outbox set status = 'pending', next_attempt_at = now(), updated_at = now(), claim_token = null, lock_until = null,
         last_error = concat_ws(' | ', last_error, 'lock expired, worker stopped')
   where status = 'sending' and lock_until < now();

  return query
  update app.email_outbox o set status = 'sending', claim_token = gen_random_uuid(),
         lock_until = now() + interval '10 minutes', attempts = o.attempts + 1, updated_at = now()
   where o.id in (select p.id from app.email_outbox p
                   where p.status = 'pending' and p.next_attempt_at <= now() and p.attempts < 5
                   order by p.created_at limit 5 for update skip locked)
  returning o.id, o.claim_token, o.event_type, o.recipient, o.payload, o.attempts;
end $$;

-- Record a result, but only for the worker that still holds the claim. p_error null = sent.
create function worker_api.finish_outbox(p_id uuid, p_token uuid, p_error text)
returns text
language plpgsql security definer set search_path = '' as $$
declare result text;
begin
  update app.email_outbox o
     set status = case when p_error is null then 'sent' when o.attempts >= 5 then 'dead' else 'pending' end,
         sent_at = case when p_error is null then now() end,
         dead_at = case when p_error is not null and o.attempts >= 5 then now() end,
         -- wait 1, 5, 30, then 120 minutes
         next_attempt_at = case when p_error is null then o.next_attempt_at
                                else now() + make_interval(mins => (array[1, 5, 30, 120, 120])[o.attempts]) end,
         last_error = coalesce(left(p_error, 300), o.last_error),
         claim_token = null, lock_until = null, updated_at = now()
   where o.id = p_id and o.claim_token = p_token and o.status = 'sending'
  returning o.status into result;
  return coalesce(result, 'lost_claim');
end $$;

-- When should the worker look again? Lets it sleep exactly that long instead of polling. Null = nothing open.
create function worker_api.next_outbox_at() returns timestamptz
language sql stable security definer set search_path = '' as
$$ select min(case when status = 'pending' then next_attempt_at else lock_until end)
     from app.email_outbox where status in ('pending', 'sending') $$;

revoke all on all functions in schema app, worker_api from public;
grant execute on function app.current_user_id() to verity_api, verity_fn_owner;
grant execute on all functions in schema worker_api to verity_worker;

-- Hand the SECURITY DEFINER functions to a role that owns no tables and is subject to RLS.
grant verity_fn_owner to postgres with set true, inherit false;
grant usage, create on schema worker_api to verity_fn_owner;
alter function worker_api.claim_outbox()                     owner to verity_fn_owner;
alter function worker_api.finish_outbox(uuid, uuid, text)    owner to verity_fn_owner;
alter function worker_api.next_outbox_at()                   owner to verity_fn_owner;
revoke create on schema worker_api from verity_fn_owner;
