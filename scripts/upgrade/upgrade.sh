#!/usr/bin/env bash
# Installs SnapFix, or upgrades it to the version in this folder (README "Upgrades", ADR 0017). Linux; upgrade.ps1 does the
# same on Windows.
#
#   scripts/upgrade/upgrade.sh
#
# Uses .env.production in the repository's root, or SNAPFIX_ENV_FILE. While SnapFix keeps running, it builds this version
# under a tag of its own (pinned until the end), reads the database's version, and refuses a database from a newer SnapFix or
# one it does not recognise. It checks the stored profiles and the backup destination. Then it stops the API, keeps the app's
# database role out, takes a verified backup, migrates, and starts this version. No customer data can change between the
# backup and the migration. A new installation (an empty database) is installed without a backup.
#
# From a release that kept photos in Azurite (before ADR 0022), it upgrades only an installation without photos, and refuses
# any other before stopping anything. It takes the backup with the previous release's own tool, so that the backup stays
# restorable by that release; it removes the old Azurite container only once this version runs, and keeps its volume.
#
# Exit codes:
#   0  installed or upgraded (also when the database was at this version already): SnapFix runs this version
#   1  refused or failed, and nothing in the database changed: the version that ran before runs again
#   2  not configured
#   4  stopped for attention: SnapFix is NOT running. The printed instructions say what to do (README "Upgrades").
set -uo pipefail
cd "$(dirname "$0")/../.." || exit 2
# shellcheck source=../lib/operation-lock.sh
source scripts/lib/operation-lock.sh

env_file="${SNAPFIX_ENV_FILE:-.env.production}"
[[ -f "$env_file" ]] || { echo "ERROR: $env_file not found." >&2; exit 2; }
export COMPOSE_FILE="${COMPOSE_FILE:-docker-compose.prod.yml}"
log() { printf '[%s] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; }

stamp=$(date -u +%Y%m%dT%H%M%SZ)
pin="upgrade-$stamp"           # this version's images, for the whole run
before="before-upgrade-$stamp" # the images that ran before, kept for a rollback
images=(api migrator backup)
migrate_container="snapfix-upgrade-$stamp-$$"
readonly MIGRATIONS=/usr/local/share/snapfix/migrations.txt

# Every Compose call names its images' tag: never whatever SNAPFIX_IMAGE_TAG happens to say.
# Test only (scripts/upgrade-test.mjs): with SNAPFIX_TEST_COMPOSE_WAIT=skip, `up` returns as soon as its containers start, as
# `up --wait` of Compose before 5.6 can when its wait times out: success, without a healthy service.
at() {
  local tag=$1 args=() arg skip=""
  shift
  if [[ "${SNAPFIX_TEST_COMPOSE_WAIT:-}" == skip && "${1:-}" == up ]]; then
    for arg in "$@"; do
      if [[ -n "$skip" ]]; then skip=""; continue; fi
      case "$arg" in --wait) ;; --wait-timeout) skip=yes ;; *) args+=("$arg") ;; esac
    done
    set -- "${args[@]}"
  fi
  SNAPFIX_IMAGE_TAG="$tag" docker compose --env-file "$env_file" "$@"
}
# Whether the service runs and Docker's health check calls it healthy (for the API: GET /health/ready), within the given
# seconds. The script checks this itself before it says anything runs: `up --wait` can exit 0 without a healthy service.
healthy() {
  local service=$1 deadline=$((SECONDS + $2)) id
  while :; do
    id=$(at local ps -q "$service" 2>/dev/null | head -n1)
    [[ -n "$id" && "$(docker inspect -f '{{.State.Status}}/{{if .State.Health}}{{.State.Health.Status}}{{end}}' "$id" 2>/dev/null)" == running/healthy ]] &&
      return 0
    ((SECONDS < deadline)) || return 1
    sleep 3
  done
}
tool() { at "$pin" run --rm -T --no-deps backup "$@"; }
# The previous release's Compose model, when it kept photos in Azurite (docker-compose.legacy-azurite.yml, ADR 0022).
legacy_at() { COMPOSE_FILE="$COMPOSE_FILE:docker-compose.legacy-azurite.yml" at "$@"; }
image_id() { docker image inspect -f '{{.Id}}' "$1" 2>/dev/null; }
api_image() { local id; id=$(at local ps -aq api); [[ -n "$id" ]] && docker inspect -f '{{.Image}}' "$id"; }
retag() { local from=$1 image; for image in "${images[@]}"; do docker tag "$(from_ref "$from" "$image")" "snapfix/$image:local"; done; }
from_ref() { if [[ "$1" == pinned ]]; then printf '%s' "${pinned[$2]}"; else printf 'snapfix/%s:%s' "$2" "$1"; fi; }

take_operation_lock || exit 1
work=$(mktemp -d) || exit 1
trap 'rm -rf "$work"' EXIT

log "Building this version (SnapFix keeps running)"
at "$pin" --profile tools build || { log "Upgrade not started: the build failed. SnapFix was not stopped."; exit 1; }
declare -A pinned=()
for image in "${images[@]}"; do pinned[$image]=$(image_id "snapfix/$image:$pin"); done
# Started as it is, never recreated: an upgrade that is refused must not restart the database. This version's definition of
# the database is applied once the API has stopped.
{ at local up -d --wait --no-recreate postgres && healthy postgres 60; } ||
  { log "Upgrade not started: the database did not start."; exit 1; }

# The version that runs now, under a tag of its own, for a rollback. Its migrations decide, at the end of a failed upgrade,
# whether it may run again: only on a database at exactly its own version. Only when snapfix/*:local is that version: after
# an upgrade that stopped, local is already the new version while the API's container still holds the old one.
running=$(api_image)
previous=""
if [[ -n "$running" && "$(image_id snapfix/api:local)" == "$running" && -n "$(image_id snapfix/backup:local)" &&
  -n "$(image_id snapfix/migrator:local)" ]]; then
  docker tag "$running" "snapfix/api:$before"
  docker tag snapfix/migrator:local "snapfix/migrator:$before"
  docker tag snapfix/backup:local "snapfix/backup:$before"
  docker run --rm --entrypoint cat "snapfix/backup:$before" "$MIGRATIONS" >"$work/previous-migrations.txt" && previous=yes
fi
previous_status() {
  [[ -n "$previous" ]] || { echo none; return; }
  at "$pin" run --rm -T --no-deps -v "$work/previous-migrations.txt:$MIGRATIONS:ro" backup version-status
}

version=$(tool version-status) || { log "Upgrade not started: the database's version could not be read."; exit 1; }
log "Database: $version"
case "$version" in
  fresh)
    log "Making or checking the sign-in key certificate"
    at "$pin" run --rm -T cert signin-key || { log "Installation not started: the sign-in key certificate (README \"Sign-in keys\")."; exit 1; }
    log "A new installation: creating the database's tables"
    at "$pin" run --rm -T migrate || { log "Installation FAILED (README \"Upgrades\")."; exit 1; }
    retag pinned
    { at local up -d --wait --wait-timeout 300 && healthy api 60; } ||
      { log "Installation FAILED: SnapFix did not start (README \"Upgrades\")."; exit 1; }
    log "Installed. Create the shop and its owner next (README \"Production on the shop's computer\")."
    exit 0
    ;;
  # At this version already, the same procedure runs: a backup, a migration with nothing to do, and this build started. Two
  # builds of one source need not give the same image ID, so the script does not guess that nothing changed.
  current\ * | behind\ *) ;;
  newer\ *)
    log "REFUSED: the database was upgraded by a newer SnapFix (${version#newer }). This version must never run against it; nothing was changed. Use that newer version, or restore the backup taken before it (README \"Upgrades\")."
    exit 1
    ;;
  *)
    log "REFUSED: the database's version is not one this SnapFix knows (${version}). Nothing was changed (README \"Upgrades\")."
    exit 1
    ;;
esac

# This run's backup and image tags are a way back to the previous version only if the database is at exactly that version's
# own now. After an earlier upgrade stopped part-way through its migration, or after it, they are not: the backup would hold a
# partly or fully upgraded database. Then the first stopped upgrade's names are the way back.
rollback_here=""
[[ "$(previous_status)" == current\ * ]] && rollback_here=yes

# An installation from before ADR 0022 still has its Azurite container. Its photos cannot move to this version's store:
# refuse while any exist, before anything stops.
project=$(at local config 2>/dev/null | sed -n 's/^name: //p' | head -n1)
[[ -n "$project" ]] || { log "Upgrade not started: the Compose project could not be read. SnapFix was not stopped."; exit 1; }
legacy_store=$(docker ps -aq --filter "label=com.docker.compose.project=$project" --filter label=com.docker.compose.service=azurite)
legacy=""
if [[ -n "$legacy_store" ]]; then
  legacy=yes
  photos=$(tool photo-count) || { log "Upgrade not started: the photos could not be counted. SnapFix was not stopped."; exit 1; }
  if [[ "$photos" != 0 ]]; then
    log "REFUSED: this installation keeps $photos photos in the older Azurite photo store, which this version cannot read. Nothing was changed, and SnapFix was not stopped (README \"Upgrades\", \"Photos before files\")."
    exit 1
  fi
  log "Photos move from Azurite to files: this installation has none. Its Azurite volume is kept for a rollback."
fi
# The previous release takes the backup when it is the way back: then that release can restore it.
old_tool=""
[[ -n "$legacy" && -n "$rollback_here" ]] && old_tool=yes

status=1 stage=preparation backup_name=""
instructions() {
  local name=${backup_name:-"the newest backup taken before $stamp"}
  log "To finish the upgrade: fix the cause shown above, then run this script again. It takes a new backup first."
  if [[ -n "$legacy" ]]; then
    log "The previous version kept photos in Azurite: go back to its files FIRST (git checkout <previous tag>), then follow"
    log "  README \"Rolling back\" with that version's scripts. Its Azurite volume (${project}_blobdata) was kept."
  fi
  if [[ -z "$rollback_here" ]]; then
    log "To go back to the previous version instead: this run started on a database that an earlier upgrade had already changed,"
    log "  so this run's backup is NOT a way back. Use the images (before-upgrade-<time>) and the backup that the FIRST upgrade"
    log "  that stopped printed, as README \"Upgrades\", \"Rolling back\" describes."
    return
  fi
  log "To go back to the previous version instead (README \"Upgrades\", \"Rolling back\"): leave this installation stopped,"
  log "  run: for i in api migrator backup; do docker tag snapfix/\$i:$before snapfix/\$i:local; done"
  log "  then restore $name into a NEW project with scripts/backup/restore.sh, and set SNAPFIX_PROJECT to it in $env_file."
}
recover() {
  trap - EXIT
  trap '' INT TERM # recovery finishes, even after a second Ctrl+C
  if ((status == 0)); then rm -rf "$work"; exit 0; fi
  docker rm -f "$migrate_container" >/dev/null 2>&1
  tool end-migrations >/dev/null
  local now old
  now=$(tool version-status) || now=unknown
  old=$(previous_status) || old=unknown
  log "Database now: $now"
  if [[ "$old" == current\ * ]]; then
    # The database is at exactly the previous version's own: it may run again, as it was.
    retag "$before"
    local started=""
    if [[ -n "$legacy" ]]; then
      tool unblock-app && legacy_at local up -d --wait --wait-timeout 300 azurite &&
        legacy_at local up -d --wait --wait-timeout 300 --no-deps --force-recreate api && healthy api 60 && started=yes
    else
      tool unblock-app && at local up -d --wait --wait-timeout 300 --no-deps --force-recreate api && healthy api 60 &&
        started=yes
    fi
    if [[ -n "$started" ]]; then
      log "Upgrade FAILED at '$stage'. The database is as it was, and the previous version runs again."
      rm -rf "$work"
      exit 1
    fi
    log "ATTENTION: the upgrade failed at '$stage' and the previous version did not start again. The database is as it was."
    if [[ -n "$legacy" ]]; then
      log "Run this script again, or start the previous version: docker compose -f docker-compose.prod.yml -f docker-compose.legacy-azurite.yml --env-file $env_file up -d --wait"
    else
      log "Run this script again, or start the previous version: docker compose --env-file $env_file up -d --wait"
    fi
    rm -rf "$work"
    exit 4
  elif [[ "$now" == current\ * ]]; then
    # Upgraded: the previous version must never run against this database again.
    retag pinned
    at local stop api
    tool unblock-app
    log "ATTENTION: the database was upgraded, but the upgrade stopped at '$stage' before this version was running. SnapFix is NOT running."
  else
    # Part of the migration was applied, or the state is unknown: nothing may use the database until someone decides.
    at local stop api
    tool block-app
    log "ATTENTION: the upgrade stopped at '$stage', part-way through the database's upgrade ($now). SnapFix is NOT running, and the database is closed to it."
  fi
  instructions
  rm -rf "$work"
  exit 4
}
trap recover EXIT
trap 'exit' INT TERM

# Left by an interrupted upgrade: then nothing could use the app's role. The API stays stopped while it is let in again.
if [[ "$(tool app-status)" != open ]]; then
  log "An earlier upgrade did not finish: keeping the API stopped"
  at local stop api || exit
  tool unblock-app || exit
fi
log "Checking the stored shop profiles against this version (nothing is stopped yet)"
at "$pin" run --rm -T --no-deps api preflight || { log "Fix the profiles above first."; exit; }
log "Checking the backup destination, the key and the free space"
if [[ -n "$old_tool" ]]; then
  legacy_at "$before" run --rm -T --no-deps backup check || { log "Backups must work first."; exit; }
else
  at "$pin" run --rm -T --no-deps backup check || { log "Backups must work first."; exit; }
fi

# Made if there is none, or checked against its password (ADR 0023). This version encrypts its sign-in keys with it and,
# at its first start, removes any key that is not: everyone signs in again once after the upgrade from an earlier version.
log "Making or checking the sign-in key certificate"
at "$pin" run --rm -T cert signin-key || { log "The sign-in key certificate must work first (README \"Sign-in keys\")."; exit; }

stage=backup
if [[ -n "$legacy" ]]; then
  log "Stopping the API and the old photo store"
  legacy_at local stop api azurite || exit
else
  log "Stopping the API"
  at local stop api || exit
fi
# Now that nothing uses it: Compose recreates the database only if this version defines it differently.
log "Applying this version's definition of the database"
{ at local up -d --wait --wait-timeout 120 --no-deps postgres && healthy postgres 60; } || exit
host_fault before-backup || exit
log "Closing the database to the app"
tool block-app || exit
log "Taking the backup"
if [[ -n "$old_tool" ]]; then
  backup_name=$(legacy_at "$before" run --rm -T backup create | tail -n 1) || exit
else
  backup_name=$(at "$pin" run --rm -T backup create | tail -n 1) || exit
fi
[[ "$backup_name" =~ ^snapfix-[0-9]{8}T[0-9]{6}Z\.age$ ]] || exit
log "Backup taken and read back: $backup_name"
host_fault after-backup || exit

stage=migration
[[ "$(image_id "snapfix/migrator:$pin")" == "${pinned[migrator]}" ]] || { log "ERROR: the pinned migrator changed."; exit; }
log "Upgrading the database"
at "$pin" run --rm -T --name "$migrate_container" migrate || exit
host_fault after-migration || exit
[[ "$(tool version-status)" == current\ * ]] || { log "ERROR: the database is not at this version after the migration."; exit; }

stage=start
retag pinned
tool unblock-app || exit
log "Starting this version"
{ at local up -d --wait --wait-timeout 300 --no-deps --force-recreate api && healthy api 60; } ||
  { log "ERROR: this version did not become healthy."; exit 1; }
[[ "$(api_image)" == "${pinned[api]}" ]] || { log "ERROR: the API runs another image than the one built for this upgrade."; exit; }
status=0
if [[ -n "$legacy" ]]; then
  # Its volume stays: the previous version's way back (README "Rolling back").
  docker rm -f $legacy_store >/dev/null 2>&1 || log "The old Azurite container could not be removed; remove it by hand."
  log "The old Azurite container was removed. Its volume ${project}_blobdata is kept for a rollback."
fi
for image in "${images[@]}"; do docker rmi "snapfix/$image:$pin" >/dev/null 2>&1; done
log "Upgraded. The backup from before the upgrade is $backup_name; the previous version's images are tagged $before."
