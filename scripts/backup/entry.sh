#!/usr/bin/env bash
# Called by GNU tar (--to-command) once for each file in a backup, with the file's content on standard input. It records the
# file's SHA-256 in /work/actual.sha256, keeps the manifest and checksums, and in apply mode writes each photo into /photos.
# Anything unexpected fails the whole restore: another entry type, an unsafe name, or a name outside the known sections.
set -euo pipefail
umask 077

name=${TAR_FILENAME:?}
case "${TAR_FILETYPE:-}" in
  f) ;;
  d) exit 0 ;;
  *) echo "unexpected entry type in the backup" >&2; exit 1 ;;
esac
case "$name" in
  /* | *..* | *$'\n'* | *\\*) echo "unsafe name in the backup" >&2; exit 1 ;;
esac

target=""
case "$name" in
  manifest.txt | checksums.sha256)
    cat >"/work/$name"
    exit 0
    ;;
  database.dump) target=/work/database.dump ;;
  photos/?*)
    # The manifest comes first. Only a backup of this installation's photo store writes photos: an older backup's Azurite
    # files are checked but never written (snapfix-backup.sh decides whether such a backup may restore at all).
    [[ -f /work/manifest.txt ]] || { echo "the backup's manifest does not come first" >&2; exit 1; }
    store=$(grep -m1 '^photo_store=' /work/manifest.txt | cut -d= -f2- || true)
    if [[ "$store" == "${SNAPFIX_PHOTO_STORE:?}" ]]; then
      rel=${name#photos/}
      # The API's layout only: its marker, or SHOP/PHOTO named by two GUIDs (PhotoStore.PathOf).
      guid='[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}'
      [[ "$rel" == .snapfix-photo-store || "$rel" =~ ^$guid/$guid$ ]] ||
        { echo "unexpected photo name in the backup" >&2; exit 1; }
      [[ "${SNAPFIX_ENTRY_MODE:-}" == apply ]] && target="/photos/$rel"
    fi
    ;;
  *) echo "unexpected entry in the backup" >&2; exit 1 ;;
esac

if [[ -n "$target" ]]; then
  mkdir -p "$(dirname "$target")"
  cat >"$target"
  sum=$(sha256sum <"$target")
else
  sum=$(sha256sum)
fi
printf '%s  %s\n' "${sum%% *}" "$name" >>/work/actual.sha256
