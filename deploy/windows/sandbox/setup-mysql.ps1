<#
  TEST ONLY (Windows Sandbox, docs/install-test.md): installs MySQL 8.4 like a store PC Server, from the ZIP archive into
  the default folder (so the backup finds mysqldump), with the required settings (InnoDB, utf8mb4, UTC), Windows
  service MySQL84, database pos_tk01 and the application user pos_app. Root has NO password: never use this on a
  real store PC (follow docs/install-store.md there).

    powershell -ExecutionPolicy Bypass -File C:\TestTools\setup-mysql.ps1
#>
param(
    [string]$Version = "8.4.13",                  # latest 8.4 LTS, as on the HQ server
    [string]$Database = "pos_tk01",
    [string]$AppPassword = "Uji-Pos-2026!"
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$work = "C:\Temp\mysql-setup"
$base = "C:\Program Files\MySQL\MySQL Server 8.4"
$dataRoot = "C:\ProgramData\MySQL\MySQL Server 8.4"
$ini = Join-Path $dataRoot "my.ini"
New-Item -ItemType Directory -Force -Path $work, $dataRoot | Out-Null

Write-Output "Visual C++ runtime..."
Invoke-WebRequest "https://aka.ms/vs/17/release/vc_redist.x64.exe" -OutFile "$work\vc_redist.x64.exe"
Start-Process "$work\vc_redist.x64.exe" -ArgumentList "/install /quiet /norestart" -Wait

Write-Output "MySQL $Version..."
try {
    Invoke-WebRequest "https://dev.mysql.com/get/Downloads/MySQL-8.4/mysql-$Version-winx64.zip" -OutFile "$work\mysql.zip"
} catch {
    # Older releases move to the archive once a newer 8.4 is out.
    Invoke-WebRequest "https://downloads.mysql.com/archives/get/p/23/file/mysql-$Version-winx64.zip" -OutFile "$work\mysql.zip"
}
Expand-Archive "$work\mysql.zip" -DestinationPath $work -Force
New-Item -ItemType Directory -Force -Path (Split-Path $base) | Out-Null
Move-Item "$work\mysql-$Version-winx64" $base

@"
[mysqld]
basedir="$($base -replace '\\','/')"
datadir="$($dataRoot -replace '\\','/')/Data"
port=3306
default-storage-engine=InnoDB
character-set-server=utf8mb4
collation-server=utf8mb4_0900_ai_ci
default-time-zone='+00:00'
"@ | Set-Content -Encoding ascii $ini

& "$base\bin\mysqld.exe" "--defaults-file=$ini" --initialize-insecure
& "$base\bin\mysqld.exe" --install MySQL84 "--defaults-file=$ini"
Start-Service MySQL84

$sql = "CREATE DATABASE $Database CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci; " +
       "CREATE USER 'pos_app'@'localhost' IDENTIFIED BY '$AppPassword'; " +
       "GRANT ALL PRIVILEGES ON $Database.* TO 'pos_app'@'localhost'; " +
       "SELECT @@default_storage_engine, @@character_set_server, @@global.time_zone;"
& "$base\bin\mysql.exe" -u root -e $sql
Write-Output "MySQL84 ready: database $Database, user pos_app / $AppPassword"
