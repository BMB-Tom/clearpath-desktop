<#
.SYNOPSIS
  Installs the ClearPath tray app for the current Windows user, for testing. No administrator rights needed.

.DESCRIPTION
  Publishes a Release build and copies it to %LOCALAPPDATA%\Programs\ClearPath, adds a Start menu shortcut, sets it to
  start at sign-in and starts it. Run it again after a code change to update the installed copy.

  The first install copies clearpath.sample.json as clearpath.json, which points at the local portal
  (http://localhost:5284) and uses the local enrollment key from the seed. An existing clearpath.json is kept.

  This stands in for the MSI until there is one. -Uninstall removes everything it added.

.EXAMPLE
  .\install-local.ps1
  .\install-local.ps1 -NoStartup
  .\install-local.ps1 -Uninstall
#>
[CmdletBinding()]
param(
  [switch]$Uninstall,
  # Do not start ClearPath when signing in to Windows.
  [switch]$NoStartup,
  # Install without starting the app afterwards.
  [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\ClearPath'
$exe = Join-Path $installDir 'ClearPath.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'ClearPath.lnk'
$project = Join-Path $PSScriptRoot '..\ClearPath.Desktop\ClearPath.Desktop.csproj' | Resolve-Path

function Stop-Installed {
  $running = Get-Process ClearPath -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($installDir, 'OrdinalIgnoreCase') }
  if ($running) {
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
  }
}

if ($Uninstall) {
  Stop-Installed
  Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name ClearPath -ErrorAction SilentlyContinue
  if (Test-Path $shortcut) { Remove-Item $shortcut -Confirm:$false }
  if (Test-Path $installDir) { Remove-Item $installDir -Recurse -Force -Confirm:$false }
  # The device token and log are per user and separate from the program; they go too so a reinstall enrolls afresh.
  $data = Join-Path $env:LOCALAPPDATA 'ClearPath'
  if (Test-Path $data) { Remove-Item $data -Recurse -Force -Confirm:$false }
  Write-Host 'ClearPath was removed.'
  return
}

$staging = Join-Path ([IO.Path]::GetTempPath()) "clearpath-publish-$PID"
try {
  dotnet publish $project -c Release -p:Platform=x64 -o $staging --nologo -v quiet
  if ($LASTEXITCODE -ne 0) { throw "The build failed (dotnet publish exited with $LASTEXITCODE)." }

  Stop-Installed
  New-Item -ItemType Directory -Force $installDir | Out-Null
  # Everything in the folder is replaced except the configuration, which belongs to whoever is testing.
  Get-ChildItem $installDir -Exclude 'clearpath.json' | Remove-Item -Recurse -Force -Confirm:$false
  Copy-Item (Join-Path $staging '*') $installDir -Recurse -Force -Exclude 'clearpath.json'
}
finally {
  if (Test-Path $staging) { Remove-Item $staging -Recurse -Force -Confirm:$false }
}

$config = Join-Path $installDir 'clearpath.json'
if (-not (Test-Path $config)) { Copy-Item (Join-Path $installDir 'clearpath.sample.json') $config }

$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.Arguments = '--show-popup'
$link.WorkingDirectory = $installDir
$link.Description = 'ClearPath support'
$link.Save()

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ($NoStartup) { Remove-ItemProperty $runKey -Name ClearPath -ErrorAction SilentlyContinue }
else { Set-ItemProperty $runKey -Name ClearPath -Value "`"$exe`"" }

if (-not $NoLaunch) { Start-Process $exe -WorkingDirectory $installDir }

Write-Host "ClearPath is installed in $installDir"
Write-Host "Configuration: $config"
