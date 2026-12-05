# Restores an encrypted backup into a NEW Compose project (README "Backups", ADR 0015). Windows PowerShell 5.1 or
# PowerShell 7; restore.sh does the same on Linux.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\backup\restore.ps1 -Backup FILE -Identity FILE -Project NAME [-HttpPort PORT] [-HttpsPort PORT]
#
# The whole backup is decrypted and checked before anything is created. The project must not exist: a restore never writes
# into an existing installation, so a failed restore cannot damage one. If the restore fails or is interrupted, the new project
# is removed again. Uses .env.production in the repository's root, or SNAPFIX_ENV_FILE. Exit codes: 0 restored, 1 refused or
# failed (nothing is left behind), 2 usage.
param(
    [Parameter(Mandatory = $true)] [string] $Backup,
    [Parameter(Mandatory = $true)] [string] $Identity,
    [Parameter(Mandatory = $true)] [string] $Project,
    [int] $HttpPort = 0,
    [int] $HttpsPort = 0
)
$ErrorActionPreference = 'Continue'
# Whether this script is the process's own (powershell -File), not run from someone's open PowerShell window. See the end.
$ownProcess = @([Environment]::GetCommandLineArgs() | Where-Object {
        $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) -and (Resolve-Path -LiteralPath $_).ProviderPath -eq $PSCommandPath
    }).Count -gt 0

function Write-Step([string] $message) {
    [Console]::Error.WriteLine(('[{0}] {1}' -f [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'), $message))
}

if (-not (Test-Path -LiteralPath $Backup -PathType Leaf) -or -not (Test-Path -LiteralPath $Identity -PathType Leaf)) {
    Write-Step 'ERROR: the backup and the identity must be existing files.'
    exit 2
}
$Backup = (Resolve-Path -LiteralPath $Backup).ProviderPath
$Identity = (Resolve-Path -LiteralPath $Identity).ProviderPath
if ($Project -cnotmatch '^[a-z0-9][a-z0-9_-]*$') {
    Write-Step 'ERROR: a project name has lower-case letters, digits, - and _ only.'
    exit 2
}
if (@('snapfix', 'snapfix-demo', 'snapfix-e2e') -contains $Project) {
    Write-Step "ERROR: $Project is a development project."
    exit 2
}
if ($HttpPort -gt 0) { $env:SNAPFIX_HTTP_PORT = "$HttpPort" }
# While the old installation still runs, the restored one needs ports of its own.
if ($HttpsPort -gt 0) { $env:SNAPFIX_HTTPS_PORT = "$HttpsPort" }

Set-Location (Join-Path $PSScriptRoot '..\..')
$envFile = if ($env:SNAPFIX_ENV_FILE) { $env:SNAPFIX_ENV_FILE } else { '.env.production' }
if (-not (Test-Path -LiteralPath $envFile -PathType Leaf)) {
    Write-Step "ERROR: $envFile not found."
    exit 2
}
if (-not $env:COMPOSE_FILE) { $env:COMPOSE_FILE = 'docker-compose.prod.yml' }
. (Join-Path $PSScriptRoot '..\lib\OperationLock.ps1')
# One backup, restore or upgrade at a time (ADR 0017). Held until this process ends.
$operationLock = Lock-SnapFixOperation $envFile
if (-not $operationLock) {
    Write-Step 'Restore not started. Nothing was created.'
    exit 1
}

# Docker's output goes to the console, so that the function returns only whether the command succeeded.
function Invoke-Compose {
    & docker compose --env-file $envFile -p $Project @args | Out-Host
    return ($LASTEXITCODE -eq 0)
}
$mounts = @('-v', "${Backup}:/restore/backup.age:ro", '-v', "${Identity}:/restore/identity:ro")

$existing = @(& docker volume ls -q --filter "label=com.docker.compose.project=$Project") +
    @(& docker ps -aq --filter "label=com.docker.compose.project=$Project") | Where-Object { $_ }
if ($existing.Count -gt 0) {
    Write-Step "ERROR: project $Project exists already. A restore never writes into an existing installation: choose a new name."
    exit 1
}

Write-Step 'Checking the whole backup (nothing is created yet)'
$result = & docker compose --env-file $envFile -p $Project run --rm -T --no-deps @mounts restore-check verify
$verified = ($LASTEXITCODE -eq 0)
$sha = $null
foreach ($line in @($result)) { if ("$line" -match '^sha256=([0-9a-f]{64})$') { $sha = $Matches[1] } }
if (-not $verified -or -not $sha) {
    $null = Invoke-Compose down --remove-orphans
    Write-Step 'Restore refused. Nothing was created.'
    exit 1
}

# From here on, the project and its volumes are this restore's own: they did not exist before it.
# The daemon's own clock, so that it compares with its volumes' creation times.
$started = "$(& docker system info --format '{{.SystemTime}}')".Substring(0, 19)
$status = 1
try {
    Write-Step "Starting a fresh database for $Project"
    if (Invoke-Compose up -d --wait postgres) {
        Write-Step 'Restoring the photos and the database'
        if (Invoke-Compose run --rm -T @mounts -e "SNAPFIX_EXPECTED_SHA256=$sha" restore apply) {
            # A backup from an earlier version is brought up to this one: the API starts only on a database at its own
            # version (ADR 0017).
            Write-Step 'Bringing the database up to this version'
            if (Invoke-Compose run --rm -T migrate) {
                Write-Step "Starting $Project"
                if (Invoke-Compose up -d --wait) { $status = 0 }
            }
        }
    }
}
finally {
    if ($status -ne 0) {
        # Belt and braces: never remove a volume older than this restore, whatever the check above concluded.
        $older = @(& docker volume ls -q --filter "label=com.docker.compose.project=$Project" | Where-Object { $_ } |
            Where-Object { [string]::CompareOrdinal("$(& docker volume inspect -f '{{.CreatedAt}}' $_)".Substring(0, 19), $started) -lt 0 })
        if ($older.Count -gt 0) {
            Write-Step "Restore FAILED. Volumes older than this restore were found ($($older -join ', ')); nothing was removed. Check $Project by hand."
        }
        else {
            Write-Step "Restore FAILED. Removing the new project $Project, which held nothing else"
            # An assignment, not a pipeline: after Ctrl+C a pipeline here would end this block before its exit.
            $null = Invoke-Compose --profile tools down -v --remove-orphans
        }
    }
    else {
        Write-Step "Restored into $Project. To use it, set SNAPFIX_PROJECT=$Project in $envFile, stop the old installation, and start this one (README `"Backups`"). Everyone signs in again."
    }
    # Here, not after the block: on Ctrl+C PowerShell runs this block and then stops, with exit code 0 unless it exits here.
    # Windows PowerShell 5.1 still ends a script with parameters with 0 after Ctrl+C (tested), so the process's exit code
    # is also set directly. Only when the process is this script's own: in an open window it would close the window.
    if ($ownProcess) { $host.SetShouldExit($status) }
    exit $status
}
