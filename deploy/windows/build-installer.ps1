<#
  Builds the store installer (Tugas 18c): self-contained win-x64 publish of the Node Service and the cashier app (no
  separate .NET install on the store PCs), then Inno Setup 6 (ISCC.exe) compiles deploy\windows\PosSetup.iss.
  Output: artifacts\installer\PosTokoSetup-<version>.exe

    deploy\windows\build-installer.ps1 [-Version 1.0.0] [-Iscc "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"]
#>
param(
    [string]$Version = "",
    [string]$Iscc = ""
)
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$publish = Join-Path $root "artifacts\publish"
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root "src\node\Directory.Build.props"))).Project.PropertyGroup.Version
}
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }

foreach ($app in @(@{ Project = "Pos.NodeService"; Out = "node" }, @{ Project = "Pos.Desktop"; Out = "desktop" })) {
    dotnet publish (Join-Path $root "src\node\$($app.Project)") -c Release -r win-x64 --self-contained true `
        -p:Version=$Version -p:PublishReadyToRun=false -o (Join-Path $publish $app.Out)
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $($app.Project) failed" }
}
# Never ship a developer's local settings.
Get-ChildItem $publish -Recurse -Filter "appsettings.Local.json" | Remove-Item -Force

if (-not $Iscc) {
    # Machine-wide install, or per user (winget install JRSoftware.InnoSetup without admin rights).
    $Iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc -or -not (Test-Path $Iscc)) { throw "Inno Setup 6 not found. Install it: winget install JRSoftware.InnoSetup" }
& $Iscc "/DAppVersion=$Version" "/DPublishDir=$publish" "/O$(Join-Path $root 'artifacts\installer')" (Join-Path $PSScriptRoot "PosSetup.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }
Write-Output "Installer: artifacts\installer\PosTokoSetup-$Version.exe"
