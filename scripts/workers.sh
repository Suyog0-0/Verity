#!/usr/bin/env bash
# Runs the three background workers on this computer, with a test database, test storage and a mailbox that sends nothing.
# They stay off until you start them, and they can't reach production: see "Run the workers on your computer" in docs/development.md.
#
#   ./scripts/workers.sh start   [prepare|load|email]    start all three, or only the ones you name
#   ./scripts/workers.sh status                          what is running, waiting, being worked on and going wrong
#   ./scripts/workers.sh logs    [prepare|load|email]    follow the logs (Ctrl+C stops following, not the workers)
#   ./scripts/workers.sh restart [prepare|load|email]
#   ./scripts/workers.sh stop    [prepare|load|email]    without a name: stop everything; the test data is kept
#   ./scripts/workers.sh try                             send one made-up batch through all three and check the result
#   ./scripts/workers.sh api                             run the API on port 5080 against the same test data (Ctrl+C stops it)
#   ./scripts/workers.sh reset                           stop everything and delete the test data
set -euo pipefail
cd "$(dirname "$0")/.."
DB=verity-local-db
PROJECT=verity-local

# Fixed values, set here so that nothing from .env, worker/.env or this terminal can point a worker anywhere else.
export VERITY_WORKER_DB="postgresql://verity_worker:test-only@$DB:5432/postgres" WORKER_ALLOW_HOSTED="" VERITY_ALLOW_HOSTED="" WORKER_PING_URL=""
export SUPABASE_S3_ENDPOINT=http://verity-local-stand-ins:9000 SUPABASE_S3_REGION=local SUPABASE_S3_ACCESS_KEY_ID=local SUPABASE_S3_SECRET_ACCESS_KEY=local
export SMTP_HOST=verity-local-stand-ins SMTP_PORT=2525 SMTP_USER=verity@example.com SMTP_APP_PASSWORD=local
export GEMINI_API_KEY="" MODEL_CHAIN=""  # preparation uses no AI, so nothing from this terminal is passed on
export DOCKER_GID=0 WORK_DIR="/var/lib/docker/volumes/${PROJECT}_work/_data"  # inside Docker Desktop's own Linux
export COMPOSE_PROFILES=prepare,load,email

usage() { sed -n '5,12s/^# *//p' "$0"; exit "${1:-0}"; }
dc() { docker compose --progress quiet --env-file /dev/null -p "$PROJECT" -f worker/compose.yaml -f worker/compose.local.yaml "$@"; }
sql() { dc exec -T -e PGPASSWORD=test-only "$DB" psql -h 127.0.0.1 -U supabase_admin -d postgres -v ON_ERROR_STOP=1 -qAt -F '  ' -c "$1"; }
db_running() { [ -n "$(dc ps -q --status running "$DB")" ]; }

command=${1:-help}; [ $# -eq 0 ] || shift
for name in "$@"; do case $name in prepare|load|email) ;; *) echo "There is no worker called \"$name\"." >&2; usage 1 >&2;; esac; done
case $command in help|-h|--help) usage;; esac
docker info >/dev/null 2>&1 || { echo "Docker isn't running. Open Docker Desktop, wait until it is ready and try again." >&2; exit 1; }

case $command in
  start)
    free=$(df -m . | awk 'NR==2 {print $4}')
    have_sandbox=yes need=2048
    docker image inspect verity-sandbox:phase0 >/dev/null 2>&1 || have_sandbox="" need=6144
    [ "$free" -ge $need ] || { echo "Only $free MB of disk space is free. Starting the workers needs at least $need MB." >&2; exit 1; }
    [ "$have_sandbox" ] || dc --profile image-only build sandbox
    dc build -q load  # one image for all three, so they always run the current code
    dc up -d --wait "$DB" verity-local-stand-ins
    if [ "$(sql "select to_regproc('app.start_suggestion') is not null" 2>/dev/null)" != t ]; then
      echo "Setting up the test database..."
      ./scripts/setup_test_db.sh "$(dc ps -q "$DB")" || { echo "The test database couldn't be set up. Run ./scripts/workers.sh reset, then start again." >&2; exit 1; }
    fi
    [ $# -gt 0 ] || set -- prepare load email
    dc up -d --no-deps --no-build "$@"
    echo "Started: $*. Check them with ./scripts/workers.sh status";;
  stop)
    # A worker gets up to 3 minutes to finish an email or put its job back in the queue.
    if [ $# -gt 0 ]; then dc stop "$@"; else dc stop prepare load email; dc down; echo "Stopped. The test data is kept for next time."; fi;;
  restart)
    db_running || { echo "Nothing is running. Use ./scripts/workers.sh start" >&2; exit 1; }
    [ $# -gt 0 ] || set -- prepare load email
    dc stop "$@"; "$0" start "$@";;
  logs) dc logs --tail 100 -f "${@:-prepare}" $([ $# -gt 0 ] || echo load email);;
  status)
    db_running || { echo "The workers are stopped."; exit 1; }
    dc ps -a --format 'table {{.Service}}\t{{.Status}}' prepare load email "$DB" verity-local-stand-ins
    echo; echo "Last sign of life and queue"
    healthy=0; report=$(dc run --rm --no-deps -T load python -m verity_worker.status) || healthy=1
    for name in prepare load email; do  # a worker that has just stopped still has a fresh sign of life
      [ -n "$(dc ps -q --status running "$name")" ] || { healthy=1; report=$(sed -E "s/^($name +)(NOT RUNNING|running),/\1STOPPED,/" <<<"$report"); }
    done
    echo "$report"
    echo; echo "Working on now"
    sql "select 'prepare', batch_id, status, 'try ' || attempt - tries_from from app.runs where lease_until > now() and status <> 'queued' and finished_at is null
         union all select 'load', batch_id, status, 'try ' || attempt from app.loads where lease_until > now() and status <> 'queued' and finished_at is null
         union all select 'email', id, event_type, 'try ' || attempts from app.email_outbox where lock_until > now() and status = 'sending'"
    echo; echo "Recent problems"
    sql "select * from (select finished_at::timestamp(0) as at, 'prepare', batch_id, outcome_code from app.runs where status in ('failed', 'blocked')
         union all select finished_at::timestamp(0), 'load', batch_id, outcome_code from app.loads where status = 'failed'
         union all select created_at::timestamp(0), 'email', id, last_error from app.email_outbox where last_error is not null and status <> 'sent') p order by at desc limit 5"
    dc logs --no-color --since 24h prepare load email 2>/dev/null | grep -E "Error|lost|couldn't|doesn't point" | tail -5 || true
    exit $healthy;;
  api)
    # Only sign-in still comes from .env. The API itself refuses any other address for its data (Settings.RefuseHosted).
    db_running || { echo "Start the workers first: ./scripts/workers.sh start" >&2; exit 1; }
    address() { dc port "$1" "$2"; }
    login() { echo "Host=127.0.0.1;Port=$(address "$DB" 5432 | cut -d: -f2);Database=postgres;Username=$1;Password=test-only"; }
    VERITY_API_DB=$(login verity_api) VERITY_READER_DB=$(login verity_reader)
    SUPABASE_S3_ENDPOINT="http://$(address verity-local-stand-ins 9000)"
    export VERITY_API_DB VERITY_READER_DB
    exec dotnet run --project backend/Verity.Api;;
  try)
    db_running || { echo "Start the workers first: ./scripts/workers.sh start" >&2; exit 1; }
    port() { dc port "$1" "$2" | cut -d: -f2; }
    VERITY_TEST_DB="127.0.0.1:$(port "$DB" 5432)" STAND_INS="http://127.0.0.1:$(port verity-local-stand-ins 9000)" PYTHONPATH=worker uv run -q --project worker python worker/tests/try_workers.py;;
  reset) dc stop prepare load email; dc down -v; echo "Stopped, and the test data is deleted.";;
  *) usage 1 >&2;;
esac
