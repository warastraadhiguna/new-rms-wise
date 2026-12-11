<#
  Removes the service "PosNodeService" and its firewall rule. Keeps %ProgramData%\PosNodeService (keys, backups,
  logs) and the database: reinstalling continues where it stopped.
#>
$ErrorActionPreference = "Stop"
$name = "PosNodeService"
$service = Get-Service -Name $name -ErrorAction SilentlyContinue
if ($service) {
    if ($service.Status -ne "Stopped") { Stop-Service -Name $name -Force }
    sc.exe delete $name | Out-Null
}
Get-NetFirewallRule -DisplayName "POS Node Service (LAN)" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
Get-NetFirewallRule -DisplayName "POS Node Service discovery (LAN)" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
Write-Output "PosNodeService removed (data kept in $env:ProgramData\$name)."
