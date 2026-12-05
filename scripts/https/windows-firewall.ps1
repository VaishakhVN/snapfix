# Limits who can reach SnapFix on the shop's network, on Windows with Docker Desktop (README "HTTPS on the shop's network",
# ADR 0016). Windows PowerShell 5.1 or PowerShell 7.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\https\windows-firewall.ps1            (checks; changes nothing)
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\https\windows-firewall.ps1 -Apply     (as administrator)
#
# Docker Desktop's installer allows every inbound connection to its backend, which forwards every published port, on the
# Public profile and from any address. A SnapFix rule alone cannot narrow that, so -Apply:
# - limits Docker Desktop's own inbound rules to the Private profile and the local subnet;
# - adds "SnapFix HTTPS (shop network)": the HTTPS port only, Private profile, local subnet only.
# The shop's network must be Private: the script refuses otherwise and says how to change it. Docker Desktop may restore its
# rules when it updates: run the check after every update. Exit codes: 0 as it should be, 1 a problem (listed), 2 usage.
#
# Review before applying: -Apply -WhatIf lists every change and makes none. For each Docker rule it changes, the script
# prints the rule's current values and the exact command that restores them; keep that output. The changes affect every
# container Docker Desktop publishes on this computer, not only SnapFix (README "HTTPS on the shop's network").
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch] $Apply,
    [string] $EnvFile = ''
)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..\..')
if (-not $EnvFile) { $EnvFile = if ($env:SNAPFIX_ENV_FILE) { $env:SNAPFIX_ENV_FILE } else { '.env.production' } }
if (-not (Test-Path -LiteralPath $EnvFile -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: $EnvFile not found.")
    exit 2
}

function Read-Setting([string] $name, [string] $default) {
    $line = Get-Content -LiteralPath $EnvFile | Where-Object { $_ -match "^\s*$name\s*=" } | Select-Object -Last 1
    if ($line) { return ($line -split '=', 2)[1].Trim() }
    return $default
}
$lanIp = Read-Setting 'SNAPFIX_LAN_IP' ''
$port = [int](Read-Setting 'SNAPFIX_HTTPS_PORT' '443')
$ruleName = 'SnapFix HTTPS (shop network)'
$problems = New-Object System.Collections.Generic.List[string]

$interface = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -eq $lanIp }
if (-not $interface) {
    [Console]::Error.WriteLine("ERROR: SNAPFIX_LAN_IP ($lanIp) is not an address of this computer. Set it in $EnvFile.")
    exit 2
}
$profile = Get-NetConnectionProfile -InterfaceIndex $interface.InterfaceIndex
Write-Output "Shop network: $($profile.InterfaceAlias) ($($profile.Name)), profile $($profile.NetworkCategory); SnapFix at ${lanIp}:$port."
if ($profile.NetworkCategory -ne 'Private') {
    $problems.Add("The shop's network is '$($profile.NetworkCategory)', not Private. As administrator: Set-NetConnectionProfile -InterfaceIndex $($interface.InterfaceIndex) -NetworkCategory Private (only on the shop's own network, never public Wi-Fi).")
    if ($Apply -and -not $WhatIfPreference) {
        # The rules it would add admit the Private profile only: on this network they would let nothing in, and the
        # change would be made on the wrong network. Nothing is changed.
        [Console]::Error.WriteLine("PROBLEM: $($problems[0])")
        [Console]::Error.WriteLine('Nothing was changed.')
        exit 1
    }
}

$dockerRules = @(Get-NetFirewallRule -Direction Inbound -Enabled True -Action Allow -ErrorAction SilentlyContinue |
    Where-Object { (($_ | Get-NetFirewallApplicationFilter).Program) -like '*com.docker.backend.exe' })
foreach ($rule in $dockerRules) {
    $remote = @(($rule | Get-NetFirewallAddressFilter).RemoteAddress)
    $tooWide = ($rule.Profile -ne 'Private') -or -not ($remote.Count -eq 1 -and $remote[0] -eq 'LocalSubnet')
    Write-Output ("Docker rule '{0}': profile {1}, from {2}{3}" -f $rule.DisplayName, $rule.Profile, ($remote -join ','),
        $(if ($tooWide) { ' (too wide)' } else { '' }))
    if ($tooWide) {
        # Quoted so that it can be pasted back as it is, to restore the rule.
        $was = ($remote | ForEach-Object { "'$_'" }) -join ','
        Write-Output ("  To restore it: Set-NetFirewallRule -Name '{0}' -Profile {1} -RemoteAddress {2}" -f $rule.Name,
            ($rule.Profile.ToString() -replace ' ', ''), $was)
        if ($Apply -and $PSCmdlet.ShouldProcess($rule.DisplayName, 'Limit to the Private profile and the local subnet')) {
            Set-NetFirewallRule -InputObject $rule -Profile Private -RemoteAddress LocalSubnet
        }
        elseif (-not $Apply) {
            $problems.Add("Docker Desktop's rule '$($rule.DisplayName)' admits $($rule.Profile) networks or other subnets. Run with -Apply as administrator.")
        }
    }
}

$own = Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
if (-not $own) {
    if ($Apply -and $PSCmdlet.ShouldProcess($ruleName, "Allow TCP $port from the local subnet, Private profile")) {
        New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Action Allow -Protocol TCP -LocalAddress $lanIp `
            -LocalPort $port -RemoteAddress LocalSubnet -Profile Private | Out-Null
        Write-Output "  To remove it: Remove-NetFirewallRule -DisplayName '$ruleName'"
    }
    elseif (-not $Apply) {
        $problems.Add("The rule '$ruleName' is missing. Run with -Apply as administrator.")
    }
}

if ($problems.Count -gt 0) {
    foreach ($problem in $problems) { [Console]::Error.WriteLine("PROBLEM: $problem") }
    exit 1
}
Write-Output $(if ($Apply) { 'Done. Run the check again to confirm.' } else { 'The firewall admits SnapFix from the shop network only.' })
exit 0
