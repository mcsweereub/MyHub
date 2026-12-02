<#
.SYNOPSIS
    Builds MyHub and installs it for the current user, with a Start Menu entry.

.EXAMPLE
    ./scripts/install.ps1              # install C:\Code\MyHub.exe and launch it
    ./scripts/install.ps1 -Desktop     # also add a desktop shortcut
    ./scripts/install.ps1 -NoLaunch    # don't start MyHub afterwards
#>
param(
    [string]$InstallDir = 'C:\Code',
    [switch]$Desktop,
    [switch]$NoLaunch
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\src\MyHub\MyHub.csproj'

# Close a running copy so its files can be replaced (settings are saved on exit).
Get-Process MyHub -ErrorAction SilentlyContinue | ForEach-Object {
    $_.CloseMainWindow() | Out-Null
    if (-not $_.WaitForExit(5000)) { $_.Kill() }
}

Write-Host "Building MyHub..." -ForegroundColor Cyan
# Publish to a staging folder first, then copy only MyHub.exe, so nothing else lands in $InstallDir.
$staging = Join-Path $env:TEMP "MyHub-publish-$PID"
dotnet publish $project -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=none -o $staging --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

New-Item -ItemType Directory -Force $InstallDir | Out-Null
$exe = Join-Path $InstallDir 'MyHub.exe'
Copy-Item (Join-Path $staging 'MyHub.exe') $exe -Force
Remove-Item -Recurse -Force $staging

# Clean up the old install location from earlier versions of this script.
$old = Join-Path $env:LOCALAPPDATA 'Programs\MyHub'
if ((Test-Path $old) -and ((Resolve-Path $old).Path -ne (Resolve-Path $InstallDir).Path)) { Remove-Item -Recurse -Force $old }
$shell = New-Object -ComObject WScript.Shell
function New-Shortcut([string]$path) {
    $lnk = $shell.CreateShortcut($path)
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $InstallDir
    $lnk.IconLocation = "$exe,0"
    $lnk.Description = 'MyHub - your apps and dashboard in one place'
    $lnk.Save()
}

New-Shortcut (Join-Path ([Environment]::GetFolderPath('Programs')) 'MyHub.lnk')
if ($Desktop) { New-Shortcut (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'MyHub.lnk') }

# If "start with Windows" was switched on from a dev build, point it at the installed copy.
$startup = Join-Path ([Environment]::GetFolderPath('Startup')) 'MyHub.lnk'
if (Test-Path $startup) {
    New-Shortcut $startup
    $l = $shell.CreateShortcut($startup); $l.Arguments = '--minimized'; $l.Save()
}

Write-Host "Installed to $InstallDir" -ForegroundColor Green
Write-Host "MyHub is in your Start Menu. Press Ctrl+Alt+H any time to bring it to the front."
if (-not $NoLaunch) { Start-Process $exe }
