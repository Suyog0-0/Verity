#!/usr/bin/env bash
# Runs the API and worker tests (or the command you give it) against a throwaway Postgres, the same
# version as hosted, with every migration applied.
# Nothing here touches the hosted project. Tests read VERITY_TEST_DB ("host:port").
set -euo pipefail
cd "$(dirname "$0")/.."
IMAGE=supabase/postgres:17.12.0.006
NAME="verity-test-db-$$"
trap 'docker rm -f "$NAME" >/dev/null 2>&1 || true' EXIT
docker run -d --rm --name "$NAME" -e POSTGRES_PASSWORD=test-only -p 127.0.0.1::5432 "$IMAGE" >/dev/null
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
for f in supabase/migrations/*.sql; do { echo "set session role postgres;"; cat "$f"; } | psql_as cli_login_postgres; done
echo "alter role verity_api password 'test-only'; alter role verity_worker password 'test-only'; alter role verity_reader password 'test-only';" | psql_as postgres

VERITY_TEST_DB="127.0.0.1:$(docker port "$NAME" 5432/tcp | head -1 | cut -d: -f2)"
export VERITY_TEST_DB
if [ $# -gt 0 ]; then "$@"; exit; fi
(cd backend && dotnet test)
(cd worker && uv run pytest -q)
