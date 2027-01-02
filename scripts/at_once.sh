#!/usr/bin/env bash
# Runs every argument as a command of its own, all at the same time. Shows their output one after the other at the end, and
# fails if one of them failed. On GitHub the failed tests are also listed on the page of the run.
#   scripts/at_once.sh "sleep 1; echo a" "echo b"
set -uo pipefail
LOGS=$(mktemp -d) PIDS=() BAD=0
finish() {
  for log in "$LOGS"/*; do cat "$log"; done
  ((BAD)) && grep -hE '^(FAILED|ERROR|failed )' "$LOGS"/* | cut -c1-300 | head -50 | sed 's/^/    /' >> "${GITHUB_STEP_SUMMARY:-/dev/null}"
  rm -rf "$LOGS"
}
trap finish EXIT
trap 'BAD=1; exit 130' INT TERM # when GitHub stops a job that hangs, its output still shows where
for command in "$@"; do
  (echo "===== $command" | cut -c1-200; SECONDS=0; bash -c "$command"; code=$?; echo "===== ended with $code after $SECONDS seconds"; exit $code) > "$LOGS/${#PIDS[@]}" 2>&1 &
  PIDS+=($!)
done
for pid in "${PIDS[@]}"; do wait "$pid" || BAD=1; done
exit $BAD
