#!/usr/bin/env bash
# Scan everything Git would commit (tracked + untracked, minus .gitignore'd files) for secrets.
# Run before every commit/push:  scripts/secret_scan.sh
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GITLEAKS_IMAGE="zricethezav/gitleaks:v8.30.1"
STAGE="$(mktemp -d)"
LIST="$(mktemp)"
trap 'rm -rf "$STAGE" "$LIST"' EXIT

cd "$ROOT"
# A tracked file deleted on disk has no content left to scan, so it's skipped (and counted).
# Works with macOS openrsync and GNU rsync: no --ignore-missing-args needed.
missing=0
while IFS= read -r -d '' f; do
  if [ -e "$f" ] || [ -L "$f" ]; then printf '%s\0' "$f" >> "$LIST"; else missing=$((missing + 1)); fi
done < <(git ls-files --cached --others --exclude-standard -z)
rsync -a --from0 --files-from="$LIST" ./ "$STAGE/"
expected="$(tr -cd '\0' < "$LIST" | wc -c | tr -d ' ')"
copied="$(find "$STAGE" \( -type f -o -type l \) | wc -l | tr -d ' ')"
if [ "$expected" != "$copied" ]; then
  echo "FAIL: $expected files to scan but $copied copied"; exit 1
fi
echo "files that would be committed: $copied (skipped $missing deleted on disk)"

echo "== gitleaks"
docker run --rm --network none -v "$STAGE:/scan:ro" "$GITLEAKS_IMAGE" dir /scan --no-banner --redact

echo "== .env is ignored"
git check-ignore -q .env && echo "ok: .env is git-ignored"

echo "== .env.example holds placeholders only"
if grep -E '^(DATABASE_URL|VERITY_API_DB|VERITY_WORKER_DB|VERITY_READER_DB|SUPABASE_S3_ACCESS_KEY_ID|SUPABASE_S3_SECRET_ACCESS_KEY|GEMINI_API_KEY|SMTP_APP_PASSWORD|VERITY_DATA_SEED)=' .env.example \
   | grep -vE '=(your-|replace-with-|postgresql://postgres\.[a-z]+:YOUR-DB-PASSWORD@)' ; then
  echo "FAIL: a secret-looking value is in .env.example"; exit 1
fi
echo "ok: placeholders only"

echo "== built frontend contains no server secrets"
if [ -d frontend/dist ] && grep -rEl 'postgresql://|sb_secret_|SMTP_APP_PASSWORD|SUPABASE_S3_|VERITY_(API|WORKER|READER)_DB|AI_[A-Z]+_ENABLED|AI_(CLOUDFLARE|GROQ)_|api\.cloudflare\.com|Verity-Cloudflare-Pilot|api\.groq\.com|Verity-Groq-Pilot|gsk_[0-9A-Za-z]{20,}|AIza[0-9A-Za-z_-]{20,}' frontend/dist; then
  echo "FAIL: secret-looking string in frontend/dist"; exit 1
fi
echo "ok: frontend/dist clean"
