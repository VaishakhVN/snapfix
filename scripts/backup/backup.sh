#!/usr/bin/env bash
# Takes one encrypted backup of the SnapFix installation (README "Backups", ADR 0015). Linux and macOS; backup.ps1 does the
# same on Windows.
#
#   scripts/backup/backup.sh            (from cron or a systemd timer; see README)
#
# Uses .env.production in the repository's root, or SNAPFIX_ENV_FILE. The API and the photo store stop for the backup, so
# that nothing changes while it is taken, and they always start again, whatever happened. Exit codes: 0 done, 1 the backup
# failed (earlier backups are untouched), 2 not configured, 3 SnapFix did not come back up (act now).
set -uo pipefail
cd "$(dirname "$0")/../.." || exit 2

env_file="${SNAPFIX_ENV_FILE:-.env.production}"
[[ -f "$env_file" ]] || { echo "ERROR: $env_file not found." >&2; exit 2; }
export COMPOSE_FILE="${COMPOSE_FILE:-docker-compose.prod.yml}"
compose() { docker compose --env-file "$env_file" "$@"; }
# shellcheck source=../lib/operation-lock.sh
source scripts/lib/operation-lock.sh
log() { printf '[%s] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; }

take_operation_lock "$env_file" || { log "Backup not started. SnapFix was not stopped."; exit 1; }

log "Checking the destination, the key and the free space (nothing is stopped yet)"
if ! compose run --rm -T backup check; then
  log "Backup not started. SnapFix was not stopped."
  exit 1
fi

status=1
recover() {
  trap - EXIT INT TERM
  local up=0
  log "Starting the photo store"
  compose up -d --wait azurite || up=1
  log "Reopening the database"
  compose run --rm -T backup unlock || up=1
  log "Starting the API"
  compose up -d --wait api || up=1
  if ((up != 0)); then
    log "ERROR: SnapFix did not come back up. Run: docker compose -f docker-compose.prod.yml --env-file $env_file run --rm backup unlock, then up -d --wait"
    exit 3
  fi
  if ((status == 0)); then log "Backup complete. SnapFix is running."; else log "Backup FAILED. Earlier backups are untouched. SnapFix is running."; fi
  exit "$status"
}
trap recover EXIT
trap 'exit' INT TERM

log "Stopping the API and the photo store"
if compose stop api azurite; then
  log "Taking the backup"
  compose run --rm -T backup create && status=0
fi
