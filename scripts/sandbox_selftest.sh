#!/usr/bin/env bash
# Phase 0 sandbox self-test. Runs "untrusted" code with the full isolation flags,
# then a separate trusted GX validation. Usage: scripts/sandbox_selftest.sh [image]
set -euo pipefail

IMAGE="${1:-verity-sandbox:phase0}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SELFTEST="$ROOT/worker/sandbox/selftest"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
mkdir -p "$WORK/in" "$WORK/out" "$WORK/code" "$WORK/rules"
cp "$SELFTEST/customers.csv" "$WORK/in/"
cp "$SELFTEST/untrusted_job.py" "$WORK/code/"
cp "$SELFTEST/rules.json" "$WORK/rules/"
chmod 777 "$WORK/out"  # the sandbox user (uid 10001) must be able to write here

TIME_LIMIT=300
# Every flag here is part of the security boundary; see docs/learn/phase-0.md.
ISOLATION=(
  --rm --network none --read-only --hostname localhost
  --tmpfs /tmp:rw,noexec,nosuid,size=512m
  --cap-drop ALL --security-opt no-new-privileges
  --pids-limit 512 --memory 2g --memory-swap 2g --cpus 2
  --user 10001:10001
)

run_limited() {  # run docker with a hard wall-clock limit
  local name="$1"; shift
  docker run --name "$name" "$@" &
  local pid=$!
  ( sleep "$TIME_LIMIT"; docker kill "$name" && echo "TIMEOUT: $name killed" >&2 ) >/dev/null 2>&1 &
  local watchdog=$!
  local rc=0
  wait "$pid" || rc=$?
  pkill -P "$watchdog" 2>/dev/null || true
  kill "$watchdog" 2>/dev/null || true
  return $rc
}

echo "== untrusted job (no network, no secrets, read-only input, no rules)"
run_limited verity-untrusted-$$ "${ISOLATION[@]}" \
  -v "$WORK/in:/in:ro" -v "$WORK/code:/code:ro" -v "$WORK/out:/out:rw" \
  "$IMAGE" python /code/untrusted_job.py

echo "== trusted GX validation (output read-only, frozen rules read-only)"
run_limited verity-trusted-$$ "${ISOLATION[@]}" \
  -v "$WORK/out:/out:ro" -v "$WORK/rules:/rules:ro" -v "$SELFTEST/trusted_validate.py:/code/trusted_validate.py:ro" \
  "$IMAGE" python /code/trusted_validate.py

echo "== image versions"
docker run --rm --network none "$IMAGE" sh -c 'python --version; java -version 2>&1 | head -1; uname -m'
