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
./scripts/setup_test_db.sh "$NAME"

VERITY_TEST_DB="127.0.0.1:$(docker port "$NAME" 5432/tcp | head -1 | cut -d: -f2)"
export VERITY_TEST_DB
export TESTINGPLATFORM_TELEMETRY_OPTOUT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 # or Microsoft's test runner sends usage statistics
if [ $# -gt 0 ]; then "$@"; exit; fi
(cd backend && dotnet test)
(cd worker && uv run pytest -q)
