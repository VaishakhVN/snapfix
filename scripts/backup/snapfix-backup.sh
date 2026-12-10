#!/usr/bin/env bash
# SnapFix backup tool. It runs inside the backup image (Dockerfile target "backup"), started by the host scripts
# scripts/backup/backup.{sh,ps1} and scripts/backup/restore.{sh,ps1}. Design: docs/adr/0015-backup-and-restore.md.
#
#   init-destination          mark the mounted destination (/backups) as SnapFix's, once
#   keygen DIR                make an age identity (private key) in DIR, never overwriting one; print only its public key
#   check                     before any downtime: recipients, destination, free space
#   photo-count               print how many photos the database records (message_photos rows)
#   create                    close the database to everyone else, dump it, add the photo store, encrypt, check what was
#                             written, publish it, then apply retention
#   unlock                    reopen the database to the app (safe to repeat)
#   verify                    decrypt /restore/backup.age with /restore/identity and check all of it; changes nothing
#   apply                     restore into this project, which must be fresh: photos into /photos, the database into postgres
#   plan-retention NAME...    print the names that retention would delete
#
# For the upgrade scripts (scripts/upgrade, ADR 0017):
#   version-status            print the database's version against this version's migrations: "fresh", or "current",
#                             "behind", "newer" or "mismatch" followed by the database's latest migration
#   block-app                 keep the app's role out (CONNECTION LIMIT 0) and end its sessions; the migrator still connects
#   unblock-app               let the app's role in again (safe to repeat)
#   app-status                print "blocked" or "open"
#   end-migrations            end every session of the migrator's role, so that an interrupted migration rolls back
#
# Progress goes to standard error. Standard output carries results only. Nothing printed holds a key, a password or a
# customer's data.
set -Eeuo pipefail
umask 077
# Ctrl+C or a stop ends the tool through its EXIT traps (tini passes the signal on, ADR 0015).
trap 'exit 130' INT TERM

readonly FORMAT=1
readonly DB=snapfix
readonly WORK=/work
readonly DEST=/backups
readonly PHOTOS=/photos
readonly MARKER=.snapfix-backup-destination
readonly MIGRATIONS=/usr/local/share/snapfix/migrations.txt
# AppDbContext renames EF Core's history table (MigrationsHistoryTable).
readonly HISTORY=__ef_migrations_history
readonly ENTRY=/usr/local/lib/snapfix/entry.sh
readonly NAME_RE='^snapfix-[0-9]{8}T[0-9]{6}Z\.age$'
# Written by the API in its photo folder (PhotoStore.MarkerName). A backup's photo section is specific to the photo store's
# format, SNAPFIX_PHOTO_STORE (ADR 0015, ADR 0022).
readonly PHOTO_STORE_PROBE=.snapfix-photo-store
readonly PHOTO_STORE_MARK='snapfix-photos 1'
# Backups made before ADR 0022 kept photos in Azurite and recorded its image here.
readonly LEGACY_STORE_RE='^mcr\.microsoft\.com/azure-storage/azurite:'

say() { printf '%s\n' "$*" >&2; }
fail() { say "ERROR: $*"; exit 1; }

# Test hook, for scripts/backup-restore-test.mjs only: SNAPFIX_TEST_FAULT=STAGE:fail|hang. A shop never sets it.
fault() {
  local want="${SNAPFIX_TEST_FAULT:-}"
  [[ -n "$want" && "${want%%:*}" == "$1" ]] || return 0
  case "${want#*:}" in
    fail) fail "test fault at $1" ;;
    hang) say "test fault: waiting at $1"; while :; do sleep 1; done ;;
    *) fail "unknown test fault" ;;
  esac
}

sql() { psql -X -q -v ON_ERROR_STOP=1 -At -d "${2:-$DB}" -c "$1"; }

recipients() {
  local r
  RECIPIENTS=()
  for r in ${SNAPFIX_BACKUP_RECIPIENTS:-}; do
    [[ "$r" =~ ^age1[02-9ac-hj-np-z]{58}$ ]] ||
      fail "SNAPFIX_BACKUP_RECIPIENTS must hold age public keys (age1...) only. Never put a private key there."
    RECIPIENTS+=(-r "$r")
  done
  ((${#RECIPIENTS[@]})) || fail "SNAPFIX_BACKUP_RECIPIENTS is empty: set the public key of the backup key (age1...)."
  printf 'probe' | age "${RECIPIENTS[@]}" >/dev/null || fail "age refused the recipients."
}

require_destination() {
  [[ -f "$DEST/$MARKER" ]] ||
    fail "The backup destination is not set up, or not connected. Set SNAPFIX_BACKUP_DIR, connect the disk, and run init-destination once."
  local probe="$DEST/.snapfix-write-test"
  { : >"$probe"; } 2>/dev/null || fail "The backup destination is not writable."
  rm -f "$probe"
}

require_photo_store() {
  if [[ -f "$PHOTOS/$PHOTO_STORE_PROBE" ]]; then
    [[ "$(head -n1 "$PHOTOS/$PHOTO_STORE_PROBE")" == "$PHOTO_STORE_MARK" ]] || fail "The photo folder is not SnapFix's."
    return
  fi
  # Not prepared yet (the API prepares it when it starts): only an empty folder of a database without photos, as when an
  # installation from before ADR 0022 is upgraded. Anything else is the wrong folder, or a missing one.
  [[ -z "$(ls -A "$PHOTOS")" && "$(photo_count)" == 0 ]] ||
    fail "The photo folder was not found: start SnapFix once so that it prepares the folder, then back up again."
}

# The photo files a backup holds: never a partial file that the API left when it was stopped mid-write.
photo_files() { (cd / && find photos -type f ! -name '.*.partial' -print0 | sort -z); }

photo_count() { sql "SELECT count(*) FROM message_photos"; }

# Rows of message_photos in the backup's database dump.
dump_photo_rows() {
  pg_restore --data-only --table=message_photos -f - "$WORK/database.dump" |
    awk '/^COPY /{c=1; next} /^\\.$/{c=0} c{n++} END{print n+0}'
}

init_destination() {
  [[ -d "$DEST" ]] || fail "No destination is mounted."
  : >"$DEST/$MARKER" || fail "The destination is not writable."
  say "The destination is ready for SnapFix backups."
}

keygen() {
  local dir="${1:-}" file
  [[ -n "$dir" && -d "$dir" ]] || fail "keygen needs a mounted directory."
  file="$dir/snapfix-backup-identity.txt"
  [[ ! -e "$file" ]] || fail "$(basename "$file") exists already: an identity is never overwritten."
  age-keygen -o "$file" 2>/dev/null
  chmod 0600 "$file"
  age-keygen -y "$file"
}

check() {
  recipients
  require_destination
  require_photo_store
  local need have
  need=$((($(sql "SELECT pg_database_size('$DB')") + $(du -sb "$PHOTOS" | cut -f1)) * 2))
  have=$(($(df -Pk "$DEST" | awk 'NR == 2 { print $4 }') * 1024))
  ((have >= need)) || fail "Not enough free space at the destination: about $((need / 1048576)) MiB needed, $((have / 1048576)) MiB free."
  say "Ready: the destination is writable with $((have / 1048576)) MiB free, and the recipients are valid."
}

# Every other session is refused and ended. The app and migrator roles are not superusers, so CONNECTION LIMIT 0 keeps them
# out; any other superuser session fails the backup rather than being ended. The limit outlives a crash, which is why the host
# scripts always run unlock before starting the API again.
lock() {
  sql "ALTER DATABASE $DB CONNECTION LIMIT 0" postgres
  local others
  for _ in $(seq 1 20); do
    sql "SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity
         WHERE datname = '$DB' AND backend_type = 'client backend' AND NOT usesysid IN (SELECT oid FROM pg_roles WHERE rolsuper)" \
      postgres >/dev/null
    others=$(sql "SELECT count(*) FROM pg_stat_activity WHERE datname = '$DB' AND backend_type = 'client backend'" postgres)
    [[ "$others" == 0 ]] && return 0
    sleep 0.5
  done
  fail "Other sessions are still connected to the database. Nothing was backed up."
}

unlock() {
  sql "ALTER DATABASE $DB CONNECTION LIMIT -1" postgres
}

# Ends every session of ROLE and waits until none is left; fails if some remain.
end_sessions() {
  local role=$1 left
  for _ in $(seq 1 20); do
    sql "SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE usename = '$role'" postgres >/dev/null
    left=$(sql "SELECT count(*) FROM pg_stat_activity WHERE usename = '$role'" postgres)
    [[ "$left" == 0 ]] && return 0
    sleep 0.5
  done
  fail "Sessions of $role are still open."
}

# The app's role, not the database: the migrator must still connect while nothing else may write (ADR 0017). Like the
# connection limit, this outlives a crash: running the upgrade again lifts it.
block_app() {
  sql "ALTER ROLE snapfix_app CONNECTION LIMIT 0" postgres
  end_sessions snapfix_app
}

unblock_app() {
  sql "ALTER ROLE snapfix_app CONNECTION LIMIT -1" postgres
}

app_status() {
  if [[ "$(sql "SELECT rolconnlimit FROM pg_roles WHERE rolname = 'snapfix_app'" postgres)" == 0 ]]; then echo blocked; else echo open; fi
}

# The database's migrations against this version's (the same comparison as the API's DatabaseVersionGate). "fresh" only when
# the public schema has no table at all.
version_status() {
  local -a applied known
  if [[ "$(sql "SELECT to_regclass('public.$HISTORY') IS NOT NULL")" != t ]]; then
    [[ "$(sql "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'")" == 0 ]] && { echo fresh; return 0; }
    echo "mismatch none"
    return 0
  fi
  mapfile -t applied < <(sql "SELECT migration_id FROM $HISTORY ORDER BY migration_id COLLATE \"C\"")
  mapfile -t known <"$MIGRATIONS"
  ((${#applied[@]})) || { echo "mismatch none"; return 0; }
  local latest=${applied[-1]} id i
  for id in "${applied[@]}"; do
    grep -qxF -- "$id" "$MIGRATIONS" || { echo "newer $latest"; return 0; }
  done
  for i in "${!applied[@]}"; do
    [[ "${applied[$i]}" == "${known[$i]:-}" ]] || { echo "mismatch $latest"; return 0; }
  done
  if ((${#applied[@]} == ${#known[@]})); then echo "current $latest"; else echo "behind $latest"; fi
}

latest_migration() {
  sql "SELECT coalesce(max(migration_id), '') FROM $HISTORY"
}

rls_tables() {
  sql "SELECT coalesce(string_agg(relname, ',' ORDER BY relname), '') FROM pg_class
       WHERE relnamespace = 'public'::regnamespace AND relkind = 'r' AND relrowsecurity AND relforcerowsecurity"
}

trigger_count() {
  sql "SELECT count(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid
       WHERE NOT t.tgisinternal AND c.relnamespace = 'public'::regnamespace"
}

create() {
  recipients
  require_destination
  require_photo_store
  local stamp name partial written stored
  stamp=$(date -u +%Y%m%dT%H%M%SZ)
  name="snapfix-$stamp.age"
  partial="$DEST/$name.partial"
  [[ ! -e "$DEST/$name" ]] || fail "A backup named $name exists already."
  # Left by an interrupted run. Backups run one at a time, from the host script only.
  find "$DEST" -maxdepth 1 -type f -name 'snapfix-*.partial' -delete
  trap 'rm -f "$partial" "$DEST/$name.sha256.partial" "$WORK/database.dump"; unlock || true' EXIT

  say "Closing the database to every other session"
  lock
  fault after-lock

  say "Dumping the database"
  pg_dump -Fc -d "$DB" -f "$WORK/database.dump"
  pg_restore --list "$WORK/database.dump" >/dev/null
  # Each value is read before the manifest is written: a failure inside the here-document below would go unnoticed.
  local latest major rls triggers
  latest=$(latest_migration)
  [[ -n "$latest" ]] && grep -qxF -- "$latest" "$MIGRATIONS" ||
    fail "The database's version ('$latest') is not one this version of SnapFix knows. Nothing was backed up."
  major=$(($(sql 'SHOW server_version_num') / 10000))
  rls=$(rls_tables)
  triggers=$(trigger_count)
  cat >"$WORK/manifest.txt" <<EOF
format=$FORMAT
created=$stamp
latest_migration=$latest
postgres_major=$major
photo_store=${SNAPFIX_PHOTO_STORE:?}
rls_tables=$rls
triggers=$triggers
EOF
  (cd "$WORK" && sha256sum database.dump) >"$WORK/checksums.sha256"
  photo_files | (cd / && xargs -0 -r sha256sum) >>"$WORK/checksums.sha256"

  say "Encrypting to $name"
  written=$( { tar -cf - -C "$WORK" manifest.txt checksums.sha256 database.dump -C / --no-recursion --null -T <(photo_files); } |
    age "${RECIPIENTS[@]}" | tee "$partial" | sha256sum | cut -d' ' -f1)
  rm -f "$WORK/database.dump"
  fault after-write
  sync "$partial"
  stored=$(sha256sum "$partial" | cut -d' ' -f1)
  [[ "$written" == "$stored" ]] || fail "The backup reads back differently from what was written: the destination may be failing."
  [[ "$(head -c 21 "$partial")" == "age-encryption.org/v1" ]] || fail "The written backup is not an age file."

  mv "$partial" "$DEST/$name"
  printf '%s  %s\n' "$stored" "$name" >"$DEST/$name.sha256.partial"
  sync "$DEST/$name.sha256.partial"
  mv "$DEST/$name.sha256.partial" "$DEST/$name.sha256"
  chmod 0640 "$DEST/$name" "$DEST/$name.sha256"
  sync "$DEST"
  trap - EXIT
  unlock
  say "Backup written and read back: $name"

  # Only after a complete, verified backup. A failed run never gets here, so it deletes nothing.
  rotate
  printf '%s\n' "$name"
}

# Keeps the newest backup of each of the last KEEP_DAILY days that have one, the newest of each of the last KEEP_WEEKLY ISO
# weeks that have one, and always the newest backup of all. Names only: it never opens a file.
plan_retention() {
  local daily="${SNAPFIX_BACKUP_KEEP_DAILY:-7}" weekly="${SNAPFIX_BACKUP_KEEP_WEEKLY:-4}" n d w
  [[ "$daily" =~ ^[1-9][0-9]*$ && "$weekly" =~ ^[0-9]+$ ]] ||
    fail "SNAPFIX_BACKUP_KEEP_DAILY must be 1 or more, and SNAPFIX_BACKUP_KEEP_WEEKLY 0 or more."
  local -a sorted=()
  mapfile -t sorted < <(printf '%s\n' "$@" | grep -E "$NAME_RE" | sort -ru || true)
  ((${#sorted[@]})) || return 0
  local -A kept=() days=() weeks=()
  kept["${sorted[0]}"]=1
  for n in "${sorted[@]}"; do
    d=${n:8:8}
    if [[ -z "${days[$d]:-}" ]] && ((${#days[@]} < daily)); then days[$d]=1; kept[$n]=1; fi
    w=$(date -u -d "${d:0:4}-${d:4:2}-${d:6:2}" +%G-W%V)
    if [[ -z "${weeks[$w]:-}" ]] && ((${#weeks[@]} < weekly)); then weeks[$w]=1; kept[$n]=1; fi
  done
  for n in "${sorted[@]}"; do
    [[ -n "${kept[$n]:-}" ]] || printf '%s\n' "$n"
  done
}

rotate() {
  local f
  local -a complete=() doomed=()
  for f in "$DEST"/snapfix-*.age; do
    f=$(basename "$f")
    [[ "$f" =~ $NAME_RE && -f "$DEST/$f.sha256" ]] && complete+=("$f")
  done
  mapfile -t doomed < <(plan_retention "${complete[@]}")
  for f in "${doomed[@]}"; do
    [[ "$f" =~ $NAME_RE ]] || continue
    rm -f -- "$DEST/$f.sha256" "$DEST/$f"
    say "Removed $f (retention)"
  done
}

manifest() { grep -m1 "^$1=" "$WORK/manifest.txt" | cut -d= -f2- || true; }

# Decrypts the whole backup in one pass and checks every entry against the backup's checksums. In verify mode nothing is
# kept but the database dump, briefly, in memory (/work is a tmpfs). In apply mode the photos go into /photos.
read_backup() {
  local mode=$1 file=/restore/backup.age identity=/restore/identity sha
  [[ -f "$file" ]] || fail "No backup file was given."
  [[ -f "$identity" ]] || fail "No identity (private key) file was given."
  [[ "$(head -c 21 "$file")" == "age-encryption.org/v1" ]] || fail "This is not a SnapFix backup (not an age file)."
  sha=$(sha256sum "$file" | cut -d' ' -f1)
  if [[ -n "${SNAPFIX_EXPECTED_SHA256:-}" && "$sha" != "$SNAPFIX_EXPECTED_SHA256" ]]; then
    fail "The backup file changed after it was checked."
  fi

  rm -rf "${WORK:?}"/*
  mkdir -p "$WORK/scratch"
  export SNAPFIX_ENTRY_MODE=$mode
  if ! age -d -i "$identity" "$file" 2>"$WORK/age.err" | tar -xf - -C "$WORK/scratch" --to-command="$ENTRY" 2>"$WORK/tar.err"; then
    if grep -q 'no identity matched' "$WORK/age.err"; then
      fail "This key does not open the backup: it was made for another key."
    elif [[ -s "$WORK/age.err" ]]; then
      fail "The backup is damaged or incomplete: it fails its authentication."
    fi
    fail "The backup's contents could not be read: $(head -c 300 "$WORK/tar.err")"
  fi
  [[ -f "$WORK/manifest.txt" && -f "$WORK/checksums.sha256" && -f "$WORK/actual.sha256" ]] ||
    fail "The backup is missing its manifest or checksums."
  sort "$WORK/checksums.sha256" >"$WORK/expected.sorted"
  sort "$WORK/actual.sha256" >"$WORK/actual.sorted"
  cmp -s "$WORK/expected.sorted" "$WORK/actual.sorted" || fail "The backup's contents do not match its checksums."

  local format latest backup_major tool_major
  format=$(manifest format)
  [[ "$format" == "$FORMAT" ]] || fail "Backup format '$format' is not supported by this version of SnapFix."
  latest=$(manifest latest_migration)
  [[ -n "$latest" ]] || fail "The backup does not record its database version."
  grep -qxF -- "$latest" "$MIGRATIONS" ||
    fail "The backup was made by a newer SnapFix (database version $latest). Restore it with that version or a later one."
  backup_major=$(manifest postgres_major)
  tool_major=$(pg_restore --version | grep -oE '[0-9]+' | head -n1)
  [[ "$backup_major" =~ ^[0-9]+$ ]] && ((backup_major <= tool_major)) ||
    fail "The backup comes from PostgreSQL $backup_major, newer than this version's $tool_major."
  pg_restore --list "$WORK/database.dump" >/dev/null 2>&1 || fail "The backup's database dump is not readable."
  local store rows
  store=$(manifest photo_store)
  LEGACY_PHOTOS=0
  if [[ "$store" != "${SNAPFIX_PHOTO_STORE:?}" ]]; then
    # An older backup's Azurite files cannot be put into the file store. It restores here only if it records no photos;
    # otherwise only the release that made it restores it, with docker-compose.legacy-azurite.yml (README "Older backups").
    [[ "$store" =~ $LEGACY_STORE_RE ]] ||
      fail "The backup's photo store ($store) is not this installation's (${SNAPFIX_PHOTO_STORE})."
    rows=$(dump_photo_rows)
    ((rows == 0)) ||
      fail "The backup holds $rows photos in the older Azurite photo store, which this version cannot restore. Nothing was changed. Restore it with the SnapFix release that made it (README \"Older backups\")."
    LEGACY_PHOTOS=1
  fi
  BACKUP_SHA=$sha
}

verify() {
  read_backup verify
  rm -f "$WORK/database.dump"
  say "The backup is complete and intact: made $(manifest created), database version $(manifest latest_migration)."
  printf 'sha256=%s\n' "$BACKUP_SHA"
}

apply() {
  [[ -n "${SNAPFIX_EXPECTED_SHA256:-}" ]] || fail "apply runs only after verify."
  [[ -z "$(ls -A "$PHOTOS")" ]] || fail "The photo store here is not empty: a restore writes only into a fresh installation."
  [[ "$(sql "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'")" == 0 ]] ||
    fail "The database here is not empty: a restore writes only into a fresh installation."
  say "Checking the backup again while restoring the photos"
  read_backup apply
  # The restored files belong to the API's user, like the folder (Dockerfile), and stay private to it.
  chown -R "$(stat -c %u:%g "$PHOTOS")" "$PHOTOS"
  fault after-photos
  if ((LEGACY_PHOTOS)); then
    say "The backup comes from the older Azurite photo store and records no photos: its store's own files were not restored."
  fi

  say "Restoring the database"
  pg_restore --single-transaction --exit-on-error -d "$DB" "$WORK/database.dump"
  rm -f "$WORK/database.dump"
  fault after-database

  say "Checking roles, row-level security and triggers"
  [[ "$(sql "SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = 'snapfix_app'")" == f ]] ||
    fail "The app role may bypass row-level security."
  [[ "$(rls_tables)" == "$(manifest rls_tables)" ]] || fail "Row-level security differs from the backup's."
  [[ "$(trigger_count)" == "$(manifest triggers)" ]] || fail "The database's triggers differ from the backup's."
  [[ "$(latest_migration)" == "$(manifest latest_migration)" ]] || fail "The database's version differs from the backup's."
  say "Restored the backup made $(manifest created)."
}

command=${1:-}
shift || true
case "$command" in
  init-destination) init_destination ;;
  keygen) keygen "${1:-}" ;;
  check) check ;;
  photo-count) photo_count ;;
  create) create ;;
  unlock) unlock ;;
  verify) verify ;;
  apply) apply ;;
  plan-retention) plan_retention "$@" ;;
  version-status) version_status ;;
  block-app) block_app ;;
  unblock-app) unblock_app ;;
  app-status) app_status ;;
  end-migrations) end_sessions snapfix_migrator ;;
  *) fail "Unknown command. See the comments at the top of snapfix-backup.sh." ;;
esac
