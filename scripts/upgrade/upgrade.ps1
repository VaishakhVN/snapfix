# Installs SnapFix, or upgrades it to the version in this folder (README "Upgrades", ADR 0017). Windows PowerShell 5.1 or
# PowerShell 7; upgrade.sh does the same on Linux.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\upgrade\upgrade.ps1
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
$ErrorActionPreference = 'Continue'
# Whether this script is the process's own (powershell -File), not run from someone's open PowerShell window. See the end.
$ownProcess = @([Environment]::GetCommandLineArgs() | Where-Object {
        $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) -and (Resolve-Path -LiteralPath $_).ProviderPath -eq $PSCommandPath
    }).Count -gt 0
Set-Location (Join-Path $PSScriptRoot '..\..')
. (Join-Path $PSScriptRoot '..\lib\OperationLock.ps1')

function Write-Step([string] $message) {
    [Console]::Error.WriteLine(('[{0}] {1}' -f [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'), $message))
}

$envFile = if ($env:SNAPFIX_ENV_FILE) { $env:SNAPFIX_ENV_FILE } else { '.env.production' }
if (-not (Test-Path -LiteralPath $envFile -PathType Leaf)) {
    Write-Step "ERROR: $envFile not found."
    exit 2
}
if (-not $env:COMPOSE_FILE) { $env:COMPOSE_FILE = 'docker-compose.prod.yml' }

$stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')
$pin = "upgrade-$stamp"            # this version's images, for the whole run
$before = "before-upgrade-$stamp"  # the images that ran before, kept for a rollback
$images = @('api', 'migrator', 'backup')
$migrateContainer = "snapfix-upgrade-$stamp-$PID"
$migrations = '/usr/local/share/snapfix/migrations.txt'

# Every Compose call names its images' tag first: never whatever SNAPFIX_IMAGE_TAG happens to say. No named parameter, which
# PowerShell would bind to Compose's own flags (-T is short for -Tag). Docker's output goes to the console, so that the
# function returns only whether the command succeeded.
function Invoke-At {
    $env:SNAPFIX_IMAGE_TAG, $rest = $args
    # Test only (scripts/upgrade-test.mjs): with SNAPFIX_TEST_COMPOSE_WAIT=skip, `up` returns as soon as its containers start,
    # as `up --wait` of Compose before 5.6 can when its wait times out: success, without a healthy service.
    if ($env:SNAPFIX_TEST_COMPOSE_WAIT -eq 'skip' -and "$($rest[0])" -eq 'up') {
        $skip = $false
        $rest = @(foreach ($argument in $rest) {
                if ($skip) { $skip = $false; continue }
                if ("$argument" -eq '--wait') { continue }
                if ("$argument" -eq '--wait-timeout') { $skip = $true; continue }
                $argument
            })
    }
    & docker compose --env-file $envFile @rest | Out-Host
    return ($LASTEXITCODE -eq 0)
}
# Returns standard output's lines, or $null if the command failed.
function Get-At {
    $env:SNAPFIX_IMAGE_TAG, $rest = $args
    $lines = @(& docker compose --env-file $envFile @rest)
    if ($LASTEXITCODE -ne 0) { return $null }
    return , $lines
}
# The previous release's Compose model, when it kept photos in Azurite (docker-compose.legacy-azurite.yml, ADR 0022).
function Invoke-LegacyAt {
    $files = $env:COMPOSE_FILE
    $env:COMPOSE_FILE = "$files$([IO.Path]::PathSeparator)docker-compose.legacy-azurite.yml" # ";" on Windows, ":" elsewhere
    try { return (Invoke-At @args) } finally { $env:COMPOSE_FILE = $files }
}
function Get-LegacyAt {
    $files = $env:COMPOSE_FILE
    $env:COMPOSE_FILE = "$files$([IO.Path]::PathSeparator)docker-compose.legacy-azurite.yml" # ";" on Windows, ":" elsewhere
    try { return (Get-At @args) } finally { $env:COMPOSE_FILE = $files }
}
function Invoke-Tool { return (Invoke-At $pin run --rm -T --no-deps backup @args) }
function Get-Tool { $lines = Get-At $pin run --rm -T --no-deps backup @args; if ($null -eq $lines) { return $null }; return "$($lines | Select-Object -Last 1)" }
# Whether the service runs and Docker's health check calls it healthy (for the API: GET /health/ready), within $seconds. The
# script checks this itself before it says anything runs: `up --wait` can exit 0 without a healthy service.
function Test-Healthy([string] $service, [int] $seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ($true) {
        $id = "$(Get-At local ps -q $service | Select-Object -First 1)".Trim()
        if ($id) {
            $state = "$(& docker inspect -f '{{.State.Status}}/{{if .State.Health}}{{.State.Health.Status}}{{end}}' $id 2>$null)".Trim()
            if ($state -eq 'running/healthy') { return $true }
        }
        if ((Get-Date) -ge $deadline) { return $false }
        Start-Sleep -Seconds 3
    }
}
function Get-ImageId([string] $ref) {
    $id = & docker image inspect -f '{{.Id}}' $ref 2>$null
    if ($LASTEXITCODE -ne 0) { return '' }
    return "$id"
}
function Get-ApiImage {
    $id = "$(Get-At local ps -aq api)".Trim()
    if (-not $id) { return '' }
    return "$(& docker inspect -f '{{.Image}}' $id)"
}
function Set-LocalImages([string] $from) {
    foreach ($image in $images) {
        $source = if ($from -eq 'pinned') { $pinned[$image] } else { "snapfix/${image}:$from" }
        $null = & docker tag $source "snapfix/${image}:local"
    }
}

$operationLock = Lock-SnapFixOperation
if (-not $operationLock) { exit 1 }
$work = Join-Path ([IO.Path]::GetTempPath()) "snapfix-upgrade-$stamp-$PID"
$null = New-Item -ItemType Directory -Path $work

Write-Step 'Building this version (SnapFix keeps running)'
if (-not (Invoke-At $pin --profile tools build)) {
    Write-Step 'Upgrade not started: the build failed. SnapFix was not stopped.'
    exit 1
}
$pinned = @{}
foreach ($image in $images) { $pinned[$image] = Get-ImageId "snapfix/${image}:$pin" }
# Started as it is, never recreated: an upgrade that is refused must not restart the database. This version's definition of
# the database is applied once the API has stopped.
if (-not ((Invoke-At local up -d --wait --no-recreate postgres) -and (Test-Healthy postgres 60))) {
    Write-Step 'Upgrade not started: the database did not start.'
    exit 1
}

# The version that runs now, under a tag of its own, for a rollback. Its migrations decide, at the end of a failed upgrade,
# whether it may run again: only on a database at exactly its own version. Only when snapfix/*:local is that version: after
# an upgrade that stopped, local is already the new version while the API's container still holds the old one.
$running = Get-ApiImage
$previousList = Join-Path $work 'previous-migrations.txt'
$previous = $false
if ($running -and (Get-ImageId 'snapfix/api:local') -eq $running -and (Get-ImageId 'snapfix/backup:local') -and
    (Get-ImageId 'snapfix/migrator:local')) {
    $null = & docker tag $running "snapfix/api:$before"
    $null = & docker tag 'snapfix/migrator:local' "snapfix/migrator:$before"
    $null = & docker tag 'snapfix/backup:local' "snapfix/backup:$before"
    $list = @(& docker run --rm --entrypoint cat "snapfix/backup:$before" $migrations)
    if ($LASTEXITCODE -eq 0) {
        # LF line endings and no byte order mark: the tool reads it with bash.
        [IO.File]::WriteAllText($previousList, (($list -join "`n") + "`n"))
        $previous = $true
    }
}
function Get-PreviousStatus {
    if (-not $previous) { return 'none' }
    $lines = Get-At $pin run --rm -T --no-deps -v "${previousList}:${migrations}:ro" backup version-status
    if ($null -eq $lines) { return $null }
    return "$($lines | Select-Object -Last 1)"
}

$version = Get-Tool version-status
if (-not $version) {
    Write-Step "Upgrade not started: the database's version could not be read."
    exit 1
}
Write-Step "Database: $version"
if ($version -eq 'fresh') {
    Write-Step 'Making or checking the sign-in key certificate'
    if (-not (Invoke-At $pin run --rm -T cert signin-key)) { Write-Step 'Installation not started: the sign-in key certificate (README "Sign-in keys").'; exit 1 }
    Write-Step "A new installation: creating the database's tables"
    if (-not (Invoke-At $pin run --rm -T migrate)) { Write-Step 'Installation FAILED (README "Upgrades").'; exit 1 }
    Set-LocalImages 'pinned'
    if (-not ((Invoke-At local up -d --wait --wait-timeout 300) -and (Test-Healthy api 60))) { Write-Step 'Installation FAILED: SnapFix did not start (README "Upgrades").'; exit 1 }
    Write-Step "Installed. Create the shop and its owner next (README `"Production on the shop's computer`")."
    exit 0
}
# At this version already, the same procedure runs: a backup, a migration with nothing to do, and this build started. Two
# builds of one source need not give the same image ID, so the script does not guess that nothing changed.
elseif ($version -like 'newer *') {
    Write-Step "REFUSED: the database was upgraded by a newer SnapFix ($($version.Substring(6))). This version must never run against it; nothing was changed. Use that newer version, or restore the backup taken before it (README `"Upgrades`")."
    exit 1
}
elseif ($version -notlike 'behind *' -and $version -notlike 'current *') {
    Write-Step "REFUSED: the database's version is not one this SnapFix knows ($version). Nothing was changed (README `"Upgrades`")."
    exit 1
}

# This run's backup and image tags are a way back to the previous version only if the database is at exactly that version's
# own now. After an earlier upgrade stopped part-way through its migration, or after it, they are not: the backup would hold a
# partly or fully upgraded database. Then the first stopped upgrade's names are the way back.
$rollbackHere = ("$(Get-PreviousStatus)" -like 'current *')

# An installation from before ADR 0022 still has its Azurite container. Its photos cannot move to this version's store:
# refuse while any exist, before anything stops.
$config = Get-At local config --format yaml # two words: Get-At splats one word as its characters
$project = if ($config) { "$($config | Where-Object { $_ -like 'name: *' } | Select-Object -First 1)".Substring(6) } else { '' }
if (-not $project) {
    Write-Step 'Upgrade not started: the Compose project could not be read. SnapFix was not stopped.'
    exit 1
}
$legacyStore = @(& docker ps -aq --filter "label=com.docker.compose.project=$project" --filter 'label=com.docker.compose.service=azurite')
$legacy = ($legacyStore.Count -gt 0)
if ($legacy) {
    $photos = Get-Tool photo-count
    if (-not $photos) {
        Write-Step 'Upgrade not started: the photos could not be counted. SnapFix was not stopped.'
        exit 1
    }
    if ($photos -ne '0') {
        Write-Step "REFUSED: this installation keeps $photos photos in the older Azurite photo store, which this version cannot read. Nothing was changed, and SnapFix was not stopped (README `"Upgrades`", `"Photos before files`")."
        exit 1
    }
    Write-Step 'Photos move from Azurite to files: this installation has none. Its Azurite volume is kept for a rollback.'
}
# The previous release takes the backup when it is the way back: then that release can restore it.
$oldTool = ($legacy -and $rollbackHere)

function Write-Instructions {
    $name = if ($backupName) { $backupName } else { "the newest backup taken before $stamp" }
    Write-Step 'To finish the upgrade: fix the cause shown above, then run this script again. It takes a new backup first.'
    if ($legacy) {
        Write-Step 'The previous version kept photos in Azurite: go back to its files FIRST (git checkout <previous tag>), then follow'
        Write-Step "  README `"Rolling back`" with that version's scripts. Its Azurite volume (${project}_blobdata) was kept."
    }
    if (-not $rollbackHere) {
        Write-Step 'To go back to the previous version instead: this run started on a database that an earlier upgrade had already changed,'
        Write-Step "  so this run's backup is NOT a way back. Use the images (before-upgrade-<time>) and the backup that the FIRST upgrade"
        Write-Step '  that stopped printed, as README "Upgrades", "Rolling back" describes.'
        return
    }
    Write-Step 'To go back to the previous version instead (README "Upgrades", "Rolling back"): leave this installation stopped,'
    Write-Step "  run: foreach (`$i in 'api', 'migrator', 'backup') { docker tag snapfix/`${i}:$before snapfix/`${i}:local }"
    Write-Step "  then restore $name into a NEW project with scripts\backup\restore.ps1, and set SNAPFIX_PROJECT to it in $envFile."
}

$status = 1
$stage = 'preparation'
$backupName = ''
try {
    # Left by an interrupted upgrade: then nothing could use the app's role. The API stays stopped while it is let in again.
    if ((Get-Tool app-status) -ne 'open') {
        Write-Step 'An earlier upgrade did not finish: keeping the API stopped'
        if (-not (Invoke-At local stop api)) { throw 'The API did not stop.' }
        if (-not (Invoke-Tool unblock-app)) { throw 'The app could not be let in again.' }
    }
    Write-Step 'Checking the stored shop profiles against this version (nothing is stopped yet)'
    if (-not (Invoke-At $pin run --rm -T --no-deps api preflight)) { throw 'Fix the profiles above first.' }
    Write-Step 'Checking the backup destination, the key and the free space'
    $checked = if ($oldTool) { Invoke-LegacyAt $before run --rm -T --no-deps backup check } else { Invoke-At $pin run --rm -T --no-deps backup check }
    if (-not $checked) { throw 'Backups must work first.' }

    # Made if there is none, or checked against its password (ADR 0023). This version encrypts its sign-in keys with it and,
    # at its first start, removes any key that is not: everyone signs in again once after the upgrade from an earlier version.
    Write-Step 'Making or checking the sign-in key certificate'
    if (-not (Invoke-At $pin run --rm -T cert signin-key)) { throw 'The sign-in key certificate must work first (README "Sign-in keys").' }

    $stage = 'backup'
    if ($legacy) {
        Write-Step 'Stopping the API and the old photo store'
        if (-not (Invoke-LegacyAt local stop api azurite)) { throw 'SnapFix did not stop.' }
    }
    else {
        Write-Step 'Stopping the API'
        if (-not (Invoke-At local stop api)) { throw 'SnapFix did not stop.' }
    }
    # Now that nothing uses it: Compose recreates the database only if this version defines it differently.
    Write-Step "Applying this version's definition of the database"
    if (-not ((Invoke-At local up -d --wait --wait-timeout 120 --no-deps postgres) -and (Test-Healthy postgres 60))) {
        throw 'The database did not start.'
    }
    if (-not (Test-HostFault 'before-backup')) { throw 'test fault' }
    Write-Step 'Closing the database to the app'
    if (-not (Invoke-Tool block-app)) { throw 'The database could not be closed to the app.' }
    Write-Step 'Taking the backup'
    $created = if ($oldTool) { Get-LegacyAt $before run --rm -T backup create } else { Get-At $pin run --rm -T backup create }
    if ($null -eq $created) { throw 'The backup failed.' }
    $backupName = "$($created | Select-Object -Last 1)"
    if ($backupName -notmatch '^snapfix-[0-9]{8}T[0-9]{6}Z\.age$') { throw 'The backup gave no name.' }
    Write-Step "Backup taken and read back: $backupName"
    if (-not (Test-HostFault 'after-backup')) { throw 'test fault' }

    $stage = 'migration'
    if ((Get-ImageId "snapfix/migrator:$pin") -ne $pinned['migrator']) { throw 'The pinned migrator changed.' }
    Write-Step 'Upgrading the database'
    if (-not (Invoke-At $pin run --rm -T --name $migrateContainer migrate)) { throw 'The migration failed.' }
    if (-not (Test-HostFault 'after-migration')) { throw 'test fault' }
    if ((Get-Tool version-status) -notlike 'current *') { throw 'The database is not at this version after the migration.' }

    $stage = 'start'
    Set-LocalImages 'pinned'
    if (-not (Invoke-Tool unblock-app)) { throw 'The app could not be let in again.' }
    Write-Step 'Starting this version'
    if (-not (Invoke-At local up -d --wait --wait-timeout 300 --no-deps --force-recreate api)) { throw 'This version did not start.' }
    if (-not (Test-Healthy api 60)) { throw 'This version did not become healthy.' }
    if ((Get-ApiImage) -ne $pinned['api']) { throw 'The API runs another image than the one built for this upgrade.' }
    $status = 0
    if ($legacy) {
        # Its volume stays: the previous version's way back (README "Rolling back").
        $null = & docker rm -f @legacyStore 2>$null
        if ($LASTEXITCODE -ne 0) { Write-Step 'The old Azurite container could not be removed; remove it by hand.' }
        else { Write-Step "The old Azurite container was removed. Its volume ${project}_blobdata is kept for a rollback." }
    }
}
catch {
    Write-Step "ERROR: $($_.Exception.Message)"
}
finally {
    # Runs on success, on failure and on Ctrl+C. Recovery finishes, even after a second Ctrl+C.
    try { [Console]::TreatControlCAsInput = $true } catch { $null = $_ }
    if ($status -eq 0) {
        foreach ($image in $images) { $null = & docker rmi "snapfix/${image}:$pin" 2>$null }
        Write-Step "Upgraded. The backup from before the upgrade is $backupName; the previous version's images are tagged $before."
    }
    else {
        $null = & docker rm -f $migrateContainer 2>$null
        $null = Invoke-Tool end-migrations
        $now = Get-Tool version-status
        if (-not $now) { $now = 'unknown' }
        $old = Get-PreviousStatus
        Write-Step "Database now: $now"
        if ("$old" -like 'current *') {
            # The database is at exactly the previous version's own: it may run again, as it was.
            Set-LocalImages $before
            $up = (Invoke-Tool unblock-app)
            if ($legacy) {
                if ($up) { $up = (Invoke-LegacyAt local up -d --wait --wait-timeout 300 azurite) }
                if ($up) { $up = (Invoke-LegacyAt local up -d --wait --wait-timeout 300 --no-deps --force-recreate api) }
            }
            elseif ($up) { $up = (Invoke-At local up -d --wait --wait-timeout 300 --no-deps --force-recreate api) }
            if ($up) { $up = (Test-Healthy api 60) }
            if ($up) {
                Write-Step "Upgrade FAILED at '$stage'. The database is as it was, and the previous version runs again."
            }
            else {
                Write-Step "ATTENTION: the upgrade failed at '$stage' and the previous version did not start again. The database is as it was."
                $files = if ($legacy) { '-f docker-compose.prod.yml -f docker-compose.legacy-azurite.yml ' } else { '' }
                Write-Step "Run this script again, or start the previous version: docker compose $files--env-file $envFile up -d --wait"
                $status = 4
            }
        }
        else {
            if ($now -like 'current *') {
                # Upgraded: the previous version must never run against this database again.
                Set-LocalImages 'pinned'
                $null = Invoke-At local stop api
                $null = Invoke-Tool unblock-app
                Write-Step "ATTENTION: the database was upgraded, but the upgrade stopped at '$stage' before this version was running. SnapFix is NOT running."
            }
            else {
                # Part of the migration was applied, or the state is unknown: nothing may use the database until someone decides.
                $null = Invoke-At local stop api
                $null = Invoke-Tool block-app
                Write-Step "ATTENTION: the upgrade stopped at '$stage', part-way through the database's upgrade ($now). SnapFix is NOT running, and the database is closed to it."
            }
            Write-Instructions
            $status = 4
        }
    }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    $operationLock.Dispose()
    # Here, not after the block: on Ctrl+C PowerShell runs this block and then stops, with exit code 0 unless it exits here.
    # The process's exit code is also set directly, only when the process is this script's own (see restore.ps1).
    if ($ownProcess) { $host.SetShouldExit($status) }
    exit $status
}
