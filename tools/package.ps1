<#
.SYNOPSIS
  Builds the ClearPath package that Install-ClearPath.ps1 downloads and the Windows installer, and puts them where
  the portal serves them.

.DESCRIPTION
  Publishes a Release build that carries .NET with it (client computers do not have .NET 10), adds a clearpath.json
  with the portal address, the menu and the branding but no enrollment key, and writes

    portal\src\frontend\public\downloads\ClearPath-x64.zip
    portal\src\frontend\public\downloads\ClearPath-x64.msi       the same files as a Windows Installer package
    portal\src\frontend\public\downloads\Install-ClearPath.ps1

  The installer is built with WiX 5 (desktop\installer), which dotnet fetches from nuget.org the first time.

  The portal's build copies that folder as it is, so the next portal deploy publishes them at
  <portal>/downloads/. None of these files is committed. Run this before `npm run deploy:package` whenever the desktop app
  or the install script has changed.

.EXAMPLE
  .\package.ps1
  .\package.ps1 -ServerUrl http://localhost:5284     # a package for testing against the local portal
#>
[CmdletBinding()]
param(
  [string]$ServerUrl = 'https://portal.bmbsolutions.com',
  # Where the files go. The default is the portal's downloads folder.
  [string]$OutDir
)

$ErrorActionPreference = 'Stop'
if (-not $OutDir) {
  # Beside the portal's source (the two are worked on together) it is the portal's downloads folder; on its own, a folder here.
  $portalPublic = Join-Path $PSScriptRoot '..\..\portal\src\frontend\public'
  $OutDir = if (Test-Path $portalPublic) { Join-Path $portalPublic 'downloads' } else { Join-Path $PSScriptRoot '..\release' }
}

$project = Join-Path $PSScriptRoot '..\ClearPath.Desktop\ClearPath.Desktop.csproj' | Resolve-Path
$staging = Join-Path ([IO.Path]::GetTempPath()) "clearpath-package-$PID"
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$zip = Join-Path $OutDir 'ClearPath-x64.zip'
$msi = Join-Path $OutDir 'ClearPath-x64.msi'
$installerProject = Join-Path $PSScriptRoot '..\installer\ClearPath.Installer.wixproj' | Resolve-Path
$installerOut = "$staging-installer"

try {
  # No debug files: they are of no use on a customer's computer and carry folder names from the computer that built them.
  dotnet publish $project -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o $staging --nologo -v quiet
  if ($LASTEXITCODE -ne 0) { throw "The build failed (dotnet publish exited with $LASTEXITCODE)." }

  # The shipped configuration: the sample's menu and branding, this portal, and no key. The key is per company and
  # is added on the computer by the install script (or typed into the program on first run).
  $sample = Join-Path $staging 'clearpath.sample.json'
  $settings = (Get-Content $sample | Where-Object { $_ -notmatch '^\s*//' }) -join "`n" | ConvertFrom-Json
  $settings.serverUrl = $ServerUrl
  $settings.PSObject.Properties.Remove('enrollmentKey')
  [IO.File]::WriteAllText((Join-Path $staging 'clearpath.json'), ($settings | ConvertTo-Json -Depth 10))
  Remove-Item $sample -Confirm:$false

  if (Test-Path $zip) { Remove-Item $zip -Confirm:$false }
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  [IO.Compression.ZipFile]::CreateFromDirectory($staging, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

  # The Windows installer, from the same files. It holds no key either: see desktop\installer\Package.wxs.
  # Rebuilt from nothing each time: the build cannot tell that the files in the staging folder have changed.
  dotnet build $installerProject -t:Rebuild -c Release "-p:SourceDir=$staging" -o $installerOut --nologo -v quiet
  if ($LASTEXITCODE -ne 0) { throw "The installer could not be built (dotnet build exited with $LASTEXITCODE)." }
  Copy-Item (Join-Path $installerOut 'ClearPath-x64.msi') $msi -Force
}
finally {
  if (Test-Path $staging) { Remove-Item $staging -Recurse -Force -Confirm:$false }
  if (Test-Path $installerOut) { Remove-Item $installerOut -Recurse -Force -Confirm:$false }
}

# The install script goes out with this portal as its default, so running it by hand needs no address.
$installer = Get-Content (Join-Path $PSScriptRoot 'Install-ClearPath.ps1') -Raw
$installer = $installer -replace "\[string\]\`$ServerUrl = '[^']*'", "[string]`$ServerUrl = '$ServerUrl'"
[IO.File]::WriteAllText((Join-Path $OutDir 'Install-ClearPath.ps1'), $installer)

Write-Host ("Package:        {0}  ({1:N0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
Write-Host ("Installer:      {0}  ({1:N0} MB)" -f $msi, ((Get-Item $msi).Length / 1MB))
Write-Host "Install script: $(Join-Path $OutDir 'Install-ClearPath.ps1')"
Write-Host "Portal address: $ServerUrl"
