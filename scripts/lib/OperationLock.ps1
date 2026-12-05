# Dot-sourced by the host scripts (backup, restore, upgrade): one SnapFix operation at a time on this computer (ADR 0017).
#
# The lock is one file for the whole computer, not one per env file or per copy of the scripts: an env file in another folder,
# or a second checkout, used against the same installation is refused like any other. On Windows it is
# %ProgramData%\SnapFix\operation.lock, the same for every user, a scheduled task's too. On Linux it is the file
# operation-lock.sh uses. It is opened without sharing for as long as the script runs. The operating system releases it when
# the process ends, however it ends, so a crash never leaves it held. On Linux, .NET takes flock(2) on the file, as
# operation-lock.sh does, so the PowerShell and bash scripts exclude each other. It is opened read-only, so a lock file
# created by another user still works.
#
#   $operationLock = Lock-SnapFixOperation; if (-not $operationLock) { exit 1 }
#
# Keep the returned stream in a variable for the whole script: closing it releases the lock.

function Get-SnapFixOperationLockPath {
    if ([Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT) {
        return Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'SnapFix\operation.lock'
    }
    if (Test-Path -LiteralPath '/run/lock' -PathType Container) { return '/run/lock/snapfix-operation.lock' }
    return '/tmp/snapfix-operation.lock'
}

function Lock-SnapFixOperation {
    $path = Get-SnapFixOperationLockPath
    try {
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
        # Open, not OpenOrCreate, for a file that exists: Linux refuses O_CREAT on another user's file in /tmp.
        $mode = if (Test-Path -LiteralPath $path) { [IO.FileMode]::Open } else { [IO.FileMode]::OpenOrCreate }
        return [IO.File]::Open($path, $mode, [IO.FileAccess]::Read, [IO.FileShare]::None)
    }
    catch [IO.IOException] {
        [Console]::Error.WriteLine('ERROR: another SnapFix backup, restore or upgrade is running on this computer. Nothing was done; try again when it has finished.')
        return $null
    }
    catch {
        [Console]::Error.WriteLine("ERROR: cannot open $path, the lock that keeps backups, restores and upgrades apart: $($_.Exception.Message)")
        return $null
    }
}

# Test hook, for scripts/upgrade-test.mjs only: SNAPFIX_TEST_FAULT=STAGE:fail|hang|wait. A shop never sets it. Returns
# $false for fail. With hang or wait, it writes the file SNAPFIX_TEST_FAULT_MARK; hang then waits until it is interrupted,
# wait until the test deletes that file.
function Test-HostFault([string] $Stage) {
    $want = "$env:SNAPFIX_TEST_FAULT"
    if (-not $want -or $want.Split(':')[0] -ne $Stage) { return $true }
    switch ($want.Substring($want.IndexOf(':') + 1)) {
        'fail' { [Console]::Error.WriteLine("test fault at $Stage"); return $false }
        'hang' {
            [Console]::Error.WriteLine("test fault: waiting at $Stage")
            if ($env:SNAPFIX_TEST_FAULT_MARK) { [IO.File]::WriteAllText($env:SNAPFIX_TEST_FAULT_MARK, '') }
            while ($true) { Start-Sleep -Seconds 1 }
        }
        'wait' {
            [IO.File]::WriteAllText($env:SNAPFIX_TEST_FAULT_MARK, '')
            while (Test-Path -LiteralPath $env:SNAPFIX_TEST_FAULT_MARK) { Start-Sleep -Seconds 1 }
        }
    }
    return $true
}
