#!/bin/bash
# Installed on the server as /usr/local/bin/glyphledger-deploy. The GitHub Actions key in authorized_keys may run
# only this script (command="...",restrict), with the commit to deploy as the SSH command.
# Standard input: the S3 access key and secret key, one per line. Both empty: storage settings stay as they are.
# GitHub shows this output publicly, so details go to the log on the server.
set -euo pipefail

app="${APP_DIR:-/opt/glyphledger}"
log="${DEPLOY_LOG:-/var/log/glyphledger-deploy.log}"
backups="${BACKUP_DIR:-/var/backups/glyphledger}"
umask 077

fail() { echo "Deploy failed: $1" >&2; exit 1; }

commit="${SSH_ORIGINAL_COMMAND:-}"
[[ "$commit" =~ ^[0-9a-f]{40}$ ]] || fail "expected a full commit id."

IFS= read -r access || true
IFS= read -r secret || true
access="${access//[[:space:]]/}"
secret="${secret//[[:space:]]/}"

cd "$app"
exec 9> .git/deploy.lock
flock -w 900 9 || fail "another deploy is still running."
{ echo; echo "=== $(date -Is) $commit"; } >> "$log"

setting() { sed -n "s/^$1=//p" .env | tail -1; }

if [[ -n "$access$secret" ]]; then
  key_format='^[A-Za-z0-9/+=_-]+$'
  [[ "$access" =~ $key_format && "$secret" =~ $key_format ]] || fail "an S3 key is missing or has unexpected characters."
  status=$(printf 'user = "%s:%s"\n' "$access" "$secret" | curl -sS -K - -o /dev/null -w '%{http_code}' --max-time 20 \
    --aws-sigv4 "aws:amz:$(setting S3_REGION):s3" \
    -H "x-amz-content-sha256: $(printf '' | sha256sum | cut -d' ' -f1)" \
    "$(setting S3_ENDPOINT)/$(setting S3_BUCKET)?list-type=2" 2>> "$log") || true
  [[ "$status" == 200 ]] || fail "the bucket did not accept the S3 keys (answer $status)."
fi

git fetch -q origin master >> "$log" 2>&1 || fail "could not fetch the code."
git merge-base --is-ancestor "$commit" origin/master 2>> "$log" || fail "the commit is not on master."
git merge -q --ff-only "$commit" >> "$log" 2>&1 || fail "the server's copy of the code has other changes."

# The running version is not touched until the new images are built.
echo "Building $(git rev-parse --short HEAD)"
docker compose build >> "$log" 2>&1 || fail "the build failed; the previous version is still running."

if [[ -n "$access" ]]; then
  if [[ "$(setting STORAGE_PROVIDER)" != S3 ]]; then
    # The first start with S3 moves the files off the disk, so keep a copy of everything.
    backup="$backups/before-s3-$(date +%Y%m%d-%H%M%S)"
    mkdir -p "$backup"
    docker compose exec -T postgres sh -c 'pg_dump --clean --if-exists -U "$POSTGRES_USER" "$POSTGRES_DB"' \
      > "$backup/db.sql" 2>> "$log" < /dev/null || fail "the database backup failed; the previous version is still running."
    docker compose exec -T core-api tar -C /app -czf - storage \
      > "$backup/storage.tgz" 2>> "$log" < /dev/null || fail "the file backup failed; the previous version is still running."
    echo "Backed up before moving the files to the bucket"
  fi
  { grep -vE '^(# )?(STORAGE_PROVIDER|S3_ACCESS_KEY|S3_SECRET_KEY)=' .env
    printf 'STORAGE_PROVIDER=S3\nS3_ACCESS_KEY=%s\nS3_SECRET_KEY=%s\n' "$access" "$secret"; } > .env.new
  mv .env.new .env
fi

docker compose up -d --wait --wait-timeout 300 >> "$log" 2>&1 || fail "the new version did not start; see $log on the server."
# Only this project's replaced images; other applications share the server.
docker image prune -f --filter label=com.docker.compose.project=glyphledger >> "$log" 2>&1 || true
echo "Deployed $(git rev-parse --short HEAD), files in: $(setting STORAGE_PROVIDER | grep . || echo Local)"
