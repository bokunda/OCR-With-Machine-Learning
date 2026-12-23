#!/bin/bash
# Installed on the server as /usr/local/bin/glyphledger-backup and run daily by cron (docs/DEPLOYMENT.md, "Daily backup").
# Copies the database, the trained models and the files in the S3 bucket to another machine over SFTP:
#   daily/<time>/    database and models, kept for 30 days
#   files/           the bucket as it is now
#   deleted/<time>/  files that left the bucket since the previous run, kept for 30 days
set -Eeuo pipefail

app="${APP_DIR:-/opt/glyphledger}"
local_dir="${BACKUP_DIR:-/var/backups/glyphledger/daily}"
key="${BACKUP_SSH_KEY:-/root/.ssh/glyphledger-backup}"
known_hosts="${BACKUP_KNOWN_HOSTS:-/root/.ssh/glyphledger-backup-known-hosts}"
local_days=7
remote_days=30
umask 077

log() { echo "$(date -Is) $*"; }
trap 'log "BACKUP FAILED at line $LINENO"' ERR

cd "$app"
exec 9> .git/deploy.lock
flock -w 1800 9 # not during a deployment

setting() { sed -n "s/^$1=//p" .env | tail -1; }
bucket=$(setting S3_BUCKET)
export RCLONE_CONFIG_BUCKET_TYPE=s3 RCLONE_CONFIG_BUCKET_PROVIDER=Other
export RCLONE_CONFIG_BUCKET_ENDPOINT="$(setting S3_ENDPOINT)" RCLONE_CONFIG_BUCKET_REGION="$(setting S3_REGION)"
export RCLONE_CONFIG_BUCKET_ACCESS_KEY_ID="$(setting S3_ACCESS_KEY)" RCLONE_CONFIG_BUCKET_SECRET_ACCESS_KEY="$(setting S3_SECRET_KEY)"
export RCLONE_CONFIG_OFFSITE_TYPE=sftp RCLONE_CONFIG_OFFSITE_SHELL_TYPE=none
export RCLONE_CONFIG_OFFSITE_HOST="$(setting BACKUP_SFTP_HOST)" RCLONE_CONFIG_OFFSITE_USER="$(setting BACKUP_SFTP_USER)"
export RCLONE_CONFIG_OFFSITE_PORT="$(setting BACKUP_SFTP_PORT | grep . || echo 23)"
export RCLONE_CONFIG_OFFSITE_KEY_FILE=/key RCLONE_CONFIG_OFFSITE_KNOWN_HOSTS_FILE=/known_hosts
[[ "$(setting STORAGE_PROVIDER)" == S3 && -n "$bucket" && -n "$RCLONE_CONFIG_OFFSITE_HOST" && -n "$RCLONE_CONFIG_OFFSITE_USER" ]] ||
  { log "BACKUP FAILED: the S3 or BACKUP_SFTP settings are missing in .env"; exit 1; }

rclone() {
  local names
  names=$(compgen -e RCLONE_CONFIG_ | sed 's/^/--env=/')
  # Names only: the values do not appear in the process list.
  docker run --rm $names -v "$key:/key:ro" -v "$known_hosts:/known_hosts:ro" -v "$local_dir:/local:ro" \
    rclone/rclone:1.71 --config "" --log-level NOTICE "$@"
}

mkdir -p "$local_dir"
stamp=$(date -u +%Y%m%d-%H%M%S)
work="$local_dir/$stamp"
mkdir "$work"

# The database comes first: a file that is newer than the database does no harm, a missing one does.
docker compose exec -T postgres sh -c 'pg_dump -Fc -U "$POSTGRES_USER" "$POSTGRES_DB"' > "$work/db.dump" < /dev/null
docker compose exec -T postgres pg_restore --list < "$work/db.dump" > /dev/null
docker compose exec -T ai-engine tar -C /app/data -czf - models > "$work/models.tgz" < /dev/null
tar -tzf "$work/models.tgz" > /dev/null

rclone copy "/local/$stamp" "offsite:daily/$stamp"
rclone check --download "/local/$stamp" "offsite:daily/$stamp" 2> /dev/null
rclone sync --use-server-modtime "bucket:$bucket" offsite:files --backup-dir "offsite:deleted/$stamp"

# Old copies go only after the new one is complete. Folder names are times, so they sort by age.
cutoff=$(date -u -d "$remote_days days ago" +%Y%m%d-%H%M%S)
for kind in daily deleted; do
  names=$(rclone lsf --dirs-only "offsite:$kind" 2> /dev/null || true)
  for name in $names; do
    name=${name%/}
    if [[ "$name" =~ ^[0-9]{8}-[0-9]{6}$ && "$name" < "$cutoff" ]]; then rclone purge "offsite:$kind/$name"; fi
  done
done
find "$local_dir" -mindepth 1 -maxdepth 1 -type d -mtime "+$local_days" -exec rm -rf {} +

log "Backup ok: $stamp, database $(stat -c %s "$work/db.dump") bytes, $(rclone lsf -R --files-only offsite:files | wc -l) files"
