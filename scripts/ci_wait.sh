#!/usr/bin/env bash
# Waits for the tests on GitHub of exactly this commit, and prints the result. Run it in the background and go on working.
#   scripts/ci_wait.sh <full commit SHA> <branch>
# One waiter per run: a second one stops at once. The first failed job ends the wait and shows why it failed.
# Exit code: 0 passed, 1 failed, 2 no result (cancelled, not found, or longer than 90 minutes), 3 someone already waits.
set -uo pipefail
SHA=${1:?full commit SHA} BRANCH=${2:?branch} REPO=Suyog0-0/Verity
[[ $SHA =~ ^[0-9a-f]{40}$ ]] || { echo "Give the full commit SHA, 40 characters"; exit 2; }
ask() { perl -e 'alarm 30; exec @ARGV' gh "$@" 2>/dev/null; } # a lost connection must not hang the wait

for _ in {1..12}; do
  RUN=$(ask run list --repo "$REPO" --workflow Tests --commit "$SHA" --branch "$BRANCH" --limit 1 --json databaseId --jq '.[0].databaseId // empty') && [ -n "$RUN" ] && break
  sleep "${CI_WAIT_SECONDS:-10}"
done
[ -n "${RUN:-}" ] || { echo "No run found for $SHA on $BRANCH. A branch is only tested once it has a pull request"; exit 2; }

LOCK="${TMPDIR:-/tmp}/verity-ci-$RUN"
if ! mkdir "$LOCK" 2>/dev/null; then
  kill -0 "$(cat "$LOCK/pid" 2>/dev/null)" 2>/dev/null && { echo "Process $(cat "$LOCK/pid") already waits for run $RUN"; exit 3; }
fi
echo $$ > "$LOCK/pid"
trap 'rm -rf "$LOCK"' EXIT
echo "run $RUN, https://github.com/$REPO/actions/runs/$RUN"

for _ in {1..90}; do
  NOW=$(ask run view "$RUN" --repo "$REPO" --json status,conclusion,jobs --jq '"\(.status) \(.conclusion)", (.jobs[] | "\(.databaseId) \(.conclusion) \(.name)")')
  FAILED=$(sed 1d <<< "$NOW" | awk '$2 == "failure" || $2 == "timed_out" {print $1}')
  if [ -n "$FAILED" ] || [[ $NOW == completed* ]]; then
    sed '1!s/^[0-9]* */  /' <<< "$NOW"
    for job in $FAILED; do
      ask api --allow-escape-sequences "repos/$REPO/actions/jobs/$job/logs" |
        perl -ne 's/^\S+ //; s/\e\[[0-9;]*m//g; print substr($_, 0, 300) if /^(E  |FAILED|ERROR|____* |failed |  (Expected|Actual|Assert)|.*(##\[error\]|AssertionError| FAIL )|=* ?\d+ failed)/' | tail -40
    done
    [ -n "$FAILED" ] && exit 1
    [[ $NOW == "completed success"* ]] && exit 0
    exit 2
  fi
  sleep 60
done
echo "Still no result after 90 minutes"
exit 2
