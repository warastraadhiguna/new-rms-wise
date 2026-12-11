<#
  Installs or updates the Windows service "PosNodeService" (Tugas 18a). Run as administrator; the installer (18c)
  calls it after copying the files. Safe to run again (upgrade): configuration, keys and data are kept.

  - Automatic (delayed) start; restart after a crash or a failed start (5 s, 10 s, 60 s; counter reset after a day).
    -MySqlService makes it wait for that MySQL service; when omitted, the name saved by the installer
    (%ProgramData%\PosNodeService\config\appsettings.Local.json, Install:MySqlService) is used, so a reinstall
    restores the dependency.
  - %ProgramData%\PosNodeService\keys, \config and \backups: only SYSTEM and Administrators (DPAPI LocalMachine files,
    the installer's settings with the MySQL password, dumps).
  - Windows Firewall: inbound TCP on the Node Service port for the PRIVATE profile and the local subnet only
    (never Public), limited to Pos.NodeService.exe; UDP 5081 likewise, so cashier PCs can find the server on the LAN.
#>
param(
    [Parameter(Mandatory = $true)][string]$InstallDir,
    [int]$Port = 5080,
    [int]$DiscoveryPort = 5081,
    [string]$MySqlService = "",
    [switch]$NoStart
)
$ErrorActionPreference = "Stop"
$name = "PosNodeService"
$ruleName = "POS Node Service (LAN)"
$discoveryRule = "POS Node Service discovery (LAN)"
$exe = Join-Path $InstallDir "Pos.NodeService.exe"
if (-not (Test-Path $exe)) { throw "Pos.NodeService.exe not found in $InstallDir" }

if (-not $MySqlService) {
    $settings = Join-Path $env:ProgramData "$name\config\appsettings.Local.json"
    if (Test-Path $settings) {
        $saved = (Get-Content -Raw $settings | ConvertFrom-Json).Install.MySqlService
        if ($saved) { $MySqlService = $saved }
    }
}

$existing = Get-Service -Name $name -ErrorAction SilentlyContinue
if ($existing) {
    if ($existing.Status -ne "Stopped") { Stop-Service -Name $name -Force }
    sc.exe config $name binPath= "`"$exe`"" | Out-Null
} else {
    New-Service -Name $name -BinaryPathName "`"$exe`"" -DisplayName "POS Node Service" `
        -Description "POS multi-branch: local API for the cashier PCs and sync with HQ." -StartupType Automatic | Out-Null
}
sc.exe config $name start= delayed-auto | Out-Null
if ($MySqlService) { sc.exe config $name depend= $MySqlService | Out-Null }
sc.exe failure $name reset= 86400 actions= restart/5000/restart/10000/restart/60000 | Out-Null
sc.exe failureflag $name 1 | Out-Null

$data = Join-Path $env:ProgramData $name
foreach ($folder in @("keys", "config", "backups", "logs")) {
    $path = Join-Path $data $folder
    New-Item -ItemType Directory -Force -Path $path | Out-Null
    if ($folder -ne "logs") {
        # SYSTEM (S-1-5-18) and Administrators (S-1-5-32-544) only, inherited rules removed.
        icacls $path /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" | Out-Null
    }
}

Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port `
    -Profile Private -RemoteAddress LocalSubnet -Program $exe | Out-Null
Get-NetFirewallRule -DisplayName $discoveryRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName $discoveryRule -Direction Inbound -Action Allow -Protocol UDP -LocalPort $DiscoveryPort `
    -Profile Private -RemoteAddress LocalSubnet -Program $exe | Out-Null

if (-not $NoStart) { Start-Service -Name $name }
Write-Output "PosNodeService installed (port $Port)."
