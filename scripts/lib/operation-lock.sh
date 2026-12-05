# Sourced by the host scripts (backup, restore, upgrade): one SnapFix operation at a time on this computer (ADR 0017).
#
# The lock is one file for the whole computer, not one per env file or per copy of the scripts: an env file in another folder,
# or a second checkout, used against the same installation is refused like any other. It is /run/lock/snapfix-operation.lock
# (or /tmp/snapfix-operation.lock where /run/lock does not exist), held with flock(1) on file descriptor 9 for as long as the
# script runs. The kernel releases it when the script ends, however it ends, so a crash never leaves it held. PowerShell
# (OperationLock.ps1) takes the same file the same way on Linux, so the two exclude each other. Every user opens it read-only,
# so a lock file created by another user (a scheduled backup run as root, say) still works.
#
#   take_operation_lock || exit 1

operation_lock_file() {
  if [[ -d /run/lock ]]; then echo /run/lock/snapfix-operation.lock; else echo /tmp/snapfix-operation.lock; fi
}

take_operation_lock() {
  local file
  file=$(operation_lock_file)
  if ! command -v flock >/dev/null 2>&1; then
    echo "ERROR: flock is needed to keep backups, restores and upgrades apart (package util-linux; on macOS: brew install flock)." >&2
    return 1
  fi
  [[ -e "$file" ]] || (umask 022 && : >>"$file") 2>/dev/null
  # Grouped: a bare "exec 9<file 2>/dev/null" would silence the whole script's stderr from here on.
  { exec 9<"$file"; } 2>/dev/null || { echo "ERROR: cannot open $file, the lock that keeps backups, restores and upgrades apart." >&2; return 1; }
  if ! flock -n 9; then
    exec 9<&-
    echo "ERROR: another SnapFix backup, restore or upgrade is running on this computer. Nothing was done; try again when it has finished." >&2
    return 1
  fi
}

# Test hook, for scripts/upgrade-test.mjs only: SNAPFIX_TEST_FAULT=STAGE:fail|hang|wait. A shop never sets it. With hang
# or wait, the script writes the file SNAPFIX_TEST_FAULT_MARK; hang then waits until it is interrupted, wait until the test
# deletes that file.
host_fault() {
  local want="${SNAPFIX_TEST_FAULT:-}"
  [[ -n "$want" && "${want%%:*}" == "$1" ]] || return 0
  case "${want#*:}" in
    fail) echo "test fault at $1" >&2; return 1 ;;
    hang)
      echo "test fault: waiting at $1" >&2
      [[ -n "${SNAPFIX_TEST_FAULT_MARK:-}" ]] && : >"$SNAPFIX_TEST_FAULT_MARK"
      while :; do sleep 1; done
      ;;
    wait)
      : >"$SNAPFIX_TEST_FAULT_MARK"
      while [[ -e "$SNAPFIX_TEST_FAULT_MARK" ]]; do sleep 1; done
      ;;
  esac
}
