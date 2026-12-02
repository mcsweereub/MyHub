<#
.SYNOPSIS
    Removes MyHub.exe and its shortcuts. Your settings are kept unless you pass -RemoveSettings.
    Only MyHub's own file is deleted, never the rest of the install folder (C:\Code by default).
#>
param(
    [string]$InstallDir = 'C:\Code',
    [switch]$RemoveSettings
)
$ErrorActionPreference = 'Stop'

Get-Process MyHub -ErrorAction SilentlyContinue | ForEach-Object {
    $_.CloseMainWindow() | Out-Null
    if (-not $_.WaitForExit(5000)) { $_.Kill() }
}

$links = @(
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'MyHub.lnk'),
    (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'MyHub.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Startup')) 'MyHub.lnk')
)
foreach ($l in $links) { if (Test-Path $l) { Remove-Item $l; Write-Host "Removed $l" } }

$exe = Join-Path $InstallDir 'MyHub.exe'
if (Test-Path $exe) { Remove-Item -Force $exe; Write-Host "Removed $exe" }

$data = Join-Path $env:APPDATA 'MyHub'
if ($RemoveSettings -and (Test-Path $data)) { Remove-Item -Recurse -Force $data; Write-Host "Removed $data" }
elseif (Test-Path $data) { Write-Host "Kept your settings in $data (use -RemoveSettings to delete them)." }
