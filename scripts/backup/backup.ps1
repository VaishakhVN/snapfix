# Takes one encrypted backup of the SnapFix installation (README "Backups", ADR 0015). Windows PowerShell 5.1 or PowerShell 7;
# backup.sh does the same on Linux.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\backup\backup.ps1     (from Task Scheduler; see README)
#
# Uses .env.production in the repository's root, or SNAPFIX_ENV_FILE. The API and the photo store stop for the backup, so
# that nothing changes while it is taken, and they always start again, whatever happened. Exit codes: 0 done, 1 the backup
# failed (earlier backups are untouched), 2 not configured, 3 SnapFix did not come back up (act now).
$ErrorActionPreference = 'Continue'
Set-Location (Join-Path $PSScriptRoot '..\..')

$envFile = if ($env:SNAPFIX_ENV_FILE) { $env:SNAPFIX_ENV_FILE } else { '.env.production' }
if (-not (Test-Path -LiteralPath $envFile -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: $envFile not found.")
    exit 2
}
if (-not $env:COMPOSE_FILE) { $env:COMPOSE_FILE = 'docker-compose.prod.yml' }
. (Join-Path $PSScriptRoot '..\lib\OperationLock.ps1')

function Write-Step([string] $message) {
    [Console]::Error.WriteLine(('[{0}] {1}' -f [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'), $message))
}

# Docker's output goes to the console, so that the function returns only whether the command succeeded.
function Invoke-Compose {
    & docker compose --env-file $envFile @args | Out-Host
    return ($LASTEXITCODE -eq 0)
}

# One backup, restore or upgrade at a time (ADR 0017). Held until this process ends.
$operationLock = Lock-SnapFixOperation $envFile
if (-not $operationLock) {
    Write-Step 'Backup not started. SnapFix was not stopped.'
    exit 1
}

Write-Step 'Checking the destination, the key and the free space (nothing is stopped yet)'
if (-not (Invoke-Compose run --rm -T backup check)) {
    Write-Step 'Backup not started. SnapFix was not stopped.'
    exit 1
}

$status = 1
try {
    Write-Step 'Stopping the API and the photo store'
    if (Invoke-Compose stop api azurite) {
        Write-Step 'Taking the backup'
        if (Invoke-Compose run --rm -T backup create) { $status = 0 }
    }
}
finally {
    # Runs on success, on failure and on Ctrl+C.
    $up = $true
    Write-Step 'Starting the photo store'
    if (-not (Invoke-Compose up -d --wait azurite)) { $up = $false }
    Write-Step 'Reopening the database'
    if (-not (Invoke-Compose run --rm -T backup unlock)) { $up = $false }
    Write-Step 'Starting the API'
    if (-not (Invoke-Compose up -d --wait api)) { $up = $false }
    if (-not $up) {
        Write-Step "ERROR: SnapFix did not come back up. Run: docker compose -f docker-compose.prod.yml --env-file $envFile run --rm backup unlock, then up -d --wait"
        $status = 3
    }
    elseif ($status -eq 0) { Write-Step 'Backup complete. SnapFix is running.' }
    else { Write-Step 'Backup FAILED. Earlier backups are untouched. SnapFix is running.' }
    # Here, not after the block: on Ctrl+C PowerShell runs this block and then stops, with exit code 0 unless it exits here.
    exit $status
}
