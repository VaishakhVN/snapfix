# Dot-sourced by the host scripts (backup, restore, upgrade): one SnapFix operation at a time per installation (ADR 0017).
#
# The lock is the file .snapfix-operation.lock next to the env file, opened without sharing for as long as the script runs.
# Windows releases it when the process ends, however it ends, so a crash never leaves it held. On Linux, .NET takes flock(2)
# on the file, as operation-lock.sh does, so the PowerShell and bash scripts exclude each other.
#
#   $operationLock = Lock-SnapFixOperation $envFile; if (-not $operationLock) { exit 1 }
#
# Keep the returned stream in a variable for the whole script: closing it releases the lock.

function Lock-SnapFixOperation([string] $EnvFile) {
    $folder = Split-Path -Parent (Resolve-Path -LiteralPath $EnvFile).ProviderPath
    $path = Join-Path $folder '.snapfix-operation.lock'
    try {
        return [IO.File]::Open($path, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    }
    catch [IO.IOException] {
        [Console]::Error.WriteLine('ERROR: another SnapFix backup, restore or upgrade is running for this installation. Nothing was done; try again when it has finished.')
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
