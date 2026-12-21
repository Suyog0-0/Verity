#!/usr/bin/env bash
# Scan everything Git would commit (tracked + untracked, minus .gitignore'd files) for secrets.
# Run before every commit/push:  scripts/secret_scan.sh
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GITLEAKS_IMAGE="zricethezav/gitleaks:v8.30.1"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

cd "$ROOT"
git ls-files --cached --others --exclude-standard -z | rsync -a --from0 --files-from=- ./ "$STAGE/"
echo "files that would be committed: $(find "$STAGE" -type f | wc -l | tr -d ' ')"

echo "== gitleaks"
docker run --rm --network none -v "$STAGE:/scan:ro" "$GITLEAKS_IMAGE" dir /scan --no-banner --redact

echo "== .env is ignored"
git check-ignore -q .env && echo "ok: .env is git-ignored"

echo "== .env.example holds placeholders only"
if grep -E '^(DATABASE_URL|SUPABASE_S3_ACCESS_KEY_ID|SUPABASE_S3_SECRET_ACCESS_KEY|GEMINI_API_KEY|SMTP_APP_PASSWORD)=' .env.example \
   | grep -vE '=(your-|postgresql://postgres\.[a-z]+:YOUR-DB-PASSWORD@)' ; then
  echo "FAIL: a secret-looking value is in .env.example"; exit 1
fi
echo "ok: placeholders only"

echo "== built frontend contains no server secrets"
if [ -d frontend/dist ] && grep -rEl 'postgresql://|sb_secret_|SMTP_APP_PASSWORD|AIza[0-9A-Za-z_-]{20,}' frontend/dist; then
  echo "FAIL: secret-looking string in frontend/dist"; exit 1
fi
echo "ok: frontend/dist clean"
