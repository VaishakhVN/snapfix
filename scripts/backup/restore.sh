#!/usr/bin/env bash
# Restores an encrypted backup into a NEW Compose project (README "Backups", ADR 0015). Linux and macOS; restore.ps1 does the
# same on Windows.
#
#   scripts/backup/restore.sh --backup FILE --identity FILE --project NAME [--http-port PORT] [--https-port PORT]
#
# The whole backup is decrypted and checked before anything is created. The project must not exist: a restore never writes
# into an existing installation, so a failed restore cannot damage one. If the restore fails or is interrupted, the new project
# is removed again. Uses .env.production in the repository's root, or SNAPFIX_ENV_FILE. Exit codes: 0 restored, 1 refused or
# failed (nothing is left behind), 2 usage.
set -uo pipefail
cd "$(dirname "$0")/../.." || exit 2

log() { printf '[%s] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; }
usage() { echo "Usage: $0 --backup FILE --identity FILE --project NAME [--http-port PORT] [--https-port PORT]" >&2; exit 2; }

backup="" identity="" project="" port="" https_port=""
while (($#)); do
  case "$1" in
    --backup) backup=${2:-}; shift 2 || usage ;;
    --identity) identity=${2:-}; shift 2 || usage ;;
    --project) project=${2:-}; shift 2 || usage ;;
    --http-port) port=${2:-}; shift 2 || usage ;;
    --https-port) https_port=${2:-}; shift 2 || usage ;;
    *) usage ;;
  esac
done
[[ -f "$backup" && -f "$identity" && -n "$project" ]] || usage
[[ "$project" =~ ^[a-z0-9][a-z0-9_-]*$ ]] || { log "ERROR: a project name has lower-case letters, digits, - and _ only."; exit 2; }
case "$project" in
  snapfix | snapfix-demo | snapfix-e2e) log "ERROR: $project is a development project."; exit 2 ;;
esac
[[ -z "$port" || "$port" =~ ^[0-9]+$ ]] || usage
[[ -n "$port" ]] && export SNAPFIX_HTTP_PORT="$port"
# While the old installation still runs, the restored one needs ports of its own.
[[ -z "$https_port" || "$https_port" =~ ^[0-9]+$ ]] || usage
[[ -n "$https_port" ]] && export SNAPFIX_HTTPS_PORT="$https_port"

env_file="${SNAPFIX_ENV_FILE:-.env.production}"
[[ -f "$env_file" ]] || { log "ERROR: $env_file not found."; exit 2; }
export COMPOSE_FILE="${COMPOSE_FILE:-docker-compose.prod.yml}"
compose() { docker compose --env-file "$env_file" -p "$project" "$@"; }
# shellcheck source=../lib/operation-lock.sh
source scripts/lib/operation-lock.sh
take_operation_lock "$env_file" || { log "Restore not started. Nothing was created."; exit 1; }
absolute() { (cd "$(dirname "$1")" && printf '%s/%s' "$(pwd)" "$(basename "$1")"); }
mounts=(-v "$(absolute "$backup"):/restore/backup.age:ro" -v "$(absolute "$identity"):/restore/identity:ro")

existing=$(docker volume ls -q --filter "label=com.docker.compose.project=$project";
  docker ps -aq --filter "label=com.docker.compose.project=$project")
if [[ -n "$existing" ]]; then
  log "ERROR: project $project exists already. A restore never writes into an existing installation: choose a new name."
  exit 1
fi

log "Checking the whole backup (nothing is created yet)"
if ! result=$(compose run --rm -T --no-deps "${mounts[@]}" restore-check verify); then
  compose down --remove-orphans >/dev/null 2>&1
  log "Restore refused. Nothing was created."
  exit 1
fi
sha=$(printf '%s\n' "$result" | sed -n 's/^sha256=\([0-9a-f]\{64\}\)$/\1/p')
[[ -n "$sha" ]] || { compose down --remove-orphans >/dev/null 2>&1; log "ERROR: the check gave no result."; exit 1; }

# The daemon's own clock, so that it compares with its volumes' creation times.
started=$(docker system info --format '{{.SystemTime}}' | cut -c1-19)
status=1
cleanup() {
  trap - EXIT INT TERM
  if ((status != 0)); then
    # Belt and braces: never remove a volume older than this restore, whatever the check above concluded.
    local volume older=""
    for volume in $(docker volume ls -q --filter "label=com.docker.compose.project=$project"); do
      [[ "$(docker volume inspect -f '{{.CreatedAt}}' "$volume" | cut -c1-19)" < "$started" ]] && older+=" $volume"
    done
    if [[ -n "$older" ]]; then
      log "Restore FAILED. Volumes older than this restore were found ($older ); nothing was removed. Check $project by hand."
    else
      log "Restore FAILED. Removing the new project $project, which held nothing else"
      compose --profile tools down -v --remove-orphans >/dev/null 2>&1
    fi
  fi
  exit "$status"
}
# From here on, the project and its volumes are this restore's own: they did not exist before it.
trap cleanup EXIT
trap 'exit' INT TERM

log "Starting a fresh database for $project"
compose up -d --wait postgres || exit
log "Restoring the photos and the database"
compose run --rm -T "${mounts[@]}" -e SNAPFIX_EXPECTED_SHA256="$sha" restore apply || exit
# A backup from an earlier version is brought up to this one: the API starts only on a database at its own version (ADR 0017).
log "Bringing the database up to this version"
compose run --rm -T migrate || exit
log "Starting $project"
compose up -d --wait || exit
status=0
log "Restored into $project. To use it, set SNAPFIX_PROJECT=$project in $env_file, stop the old installation, and start this one (README \"Backups\"). Everyone signs in again."
