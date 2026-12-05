# Sourced by the host scripts (backup, restore, upgrade): one SnapFix operation at a time per installation (ADR 0017).
#
# The lock is the file .snapfix-operation.lock next to the env file, held with flock(1) on file descriptor 9 for as long as
# the script runs. The kernel releases it when the script ends, however it ends, so a crash never leaves it held. PowerShell
# (OperationLock.ps1) opens the same file without sharing; on Linux .NET takes the same flock, so the two exclude each other.
#
#   take_operation_lock ENV_FILE || exit 1

take_operation_lock() {
  local file
  file="$(dirname "$1")/.snapfix-operation.lock"
  if ! command -v flock >/dev/null 2>&1; then
    echo "ERROR: flock is needed to keep backups, restores and upgrades apart (package util-linux; on macOS: brew install flock)." >&2
    return 1
  fi
  exec 9>>"$file" || { echo "ERROR: cannot open $file." >&2; return 1; }
  if ! flock -n 9; then
    exec 9>&-
    echo "ERROR: another SnapFix backup, restore or upgrade is running for this installation. Nothing was done; try again when it has finished." >&2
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
