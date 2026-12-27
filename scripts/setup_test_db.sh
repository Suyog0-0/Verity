#!/usr/bin/env bash
# Turns an empty Postgres container into a test database with every migration applied. Used by test_db.sh and workers.sh.
# It only ever talks to the named local container.
set -euo pipefail
cd "$(dirname "$0")/.."
NAME=$1
psql_as() { docker exec -i -e PGPASSWORD=test-only "$NAME" psql -h 127.0.0.1 -U "$1" -d postgres -v ON_ERROR_STOP=1 -q; }

for _ in $(seq 60); do  # TCP answers only after the image's own setup has finished
  if echo 'select 1' | psql_as postgres >/dev/null 2>&1; then ready=1; break; fi
  sleep 1
done
[ "${ready:-}" ] || { echo "test database did not start" >&2; docker logs --tail 20 "$NAME" >&2; exit 1; }

# The Storage service normally creates this table; a stand-in is enough to test our migration.
psql_as supabase_admin <<'SQL'
create schema if not exists storage;
create table if not exists storage.buckets (id text primary key, name text, public boolean default false);
alter table storage.buckets add column if not exists public boolean default false;
alter table storage.buckets add column if not exists file_size_limit bigint;
alter table storage.buckets add column if not exists allowed_mime_types text[];
grant usage on schema storage to postgres;
grant all on storage.buckets to postgres;
SQL
# Like the Supabase CLI on the hosted project: a login without rights of its own, which then becomes "postgres".
echo "create role cli_login_postgres login noinherit password 'test-only'; grant postgres to cli_login_postgres with inherit false, set true;" | psql_as supabase_admin
# The migrations of V3 refuse every database without this mark. Never set it on the hosted project.
echo "alter database postgres set verity.disposable = 'yes';" | psql_as supabase_admin
for f in supabase/migrations/*.sql; do { echo "set session role postgres;"; cat "$f"; } | psql_as cli_login_postgres; done
echo "alter role verity_api password 'test-only'; alter role verity_worker password 'test-only'; alter role verity_reader password 'test-only';" | psql_as postgres
