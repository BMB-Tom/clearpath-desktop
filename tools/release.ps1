<#
.SYNOPSIS
  Builds a release of the desktop app: the packages for Windows and macOS and the list the app reads to find out
  that a newer version exists. With -Publish it also puts them on GitHub as a release.

.DESCRIPTION
  The version is the one in desktop\Directory.Build.props. Raise it there first: the app only offers a release whose
  version is higher than its own.

  Writes into desktop\release\<version>\ (or -OutDir):

    ClearPath-x64.msi            Windows installer; what the app's own "Update now" runs
    ClearPath-x64.zip            the same files, for Install-ClearPath.ps1
    Install-ClearPath.ps1
    ClearPath-mac-arm64.tar.gz   Apple Silicon
    ClearPath-mac-x64.tar.gz     Intel
    install-clearpath.sh
    clearpath-update.json        the list: the version, and each system's files with their sizes and SHA-256

  None of these holds an enrollment key. They do hold the portal address given with -ServerUrl.

  The running app reads <repository>/releases/latest/download/clearpath-update.json, so a release is offered to every
  installed copy as soon as it is published and marked as the latest. Publish only what has been tried.

  Needs PowerShell 7 (pwsh) for the macOS archives, and the GitHub CLI (gh), signed in, for -Publish.

.EXAMPLE
  pwsh .\release.ps1 -Notes 'Screenshots and videos on tickets.'
  pwsh .\release.ps1 -Notes 'Screenshots and videos on tickets.' -Publish
#>
[CmdletBinding()]
param(
  # A line or two for the people who are offered the update. Shown in the app.
  [string]$Notes = '',
  [string]$ServerUrl = 'https://portal.bmbsolutions.com',
  [string]$Repository = 'BMB-Tom/clearpath-desktop',
  [string]$OutDir,
  # Leave out the macOS packages (they are then not offered to Macs).
  [switch]$SkipMac,
  # Create the release on GitHub from the files.
  [switch]$Publish
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

$properties = [xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)
$version = "$($properties.Project.PropertyGroup.Version)".Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "The version in Directory.Build.props ('$version') is not of the form 1.2.3." }
if ($Notes.Length -gt 400) { throw 'Keep the notes under 400 characters; the app shows them in a small card.' }

if (-not $OutDir) { $OutDir = Join-Path $root "release\$version" }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

& (Join-Path $PSScriptRoot 'package.ps1') -ServerUrl $ServerUrl -OutDir $OutDir
if (-not $SkipMac) { & (Join-Path $PSScriptRoot 'package-mac.ps1') -ServerUrl $ServerUrl -OutDir $OutDir }

function Get-ReleaseFile([string]$name) {
  $path = Join-Path $OutDir $name
  if (-not (Test-Path $path)) { throw "$name was not built." }
  [ordered]@{ name = $name; sha256 = (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant(); size = (Get-Item $path).Length }
}

$systems = [ordered]@{ 'windows-x64' = [ordered]@{ package = Get-ReleaseFile 'ClearPath-x64.msi' } }
$files = @('ClearPath-x64.msi', 'ClearPath-x64.zip', 'Install-ClearPath.ps1')
if (-not $SkipMac) {
  foreach ($arch in 'arm64', 'x64') {
    $systems["mac-$arch"] = [ordered]@{ package = Get-ReleaseFile "ClearPath-mac-$arch.tar.gz"; installer = Get-ReleaseFile 'install-clearpath.sh' }
  }
  $files += 'ClearPath-mac-arm64.tar.gz', 'ClearPath-mac-x64.tar.gz', 'install-clearpath.sh'
}
$manifest = [ordered]@{ version = $version; notes = $Notes; systems = $systems }
$manifestPath = Join-Path $OutDir 'clearpath-update.json'
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 6))
$files += 'clearpath-update.json'

Write-Host ''
Write-Host "Release $version is in $OutDir"

if (-not $Publish) {
  Write-Host 'Not published. Run again with -Publish to put it on GitHub.'
  return
}

$tag = "v$version"
gh release view $tag --repo $Repository *> $null
if ($LASTEXITCODE -eq 0) { throw "$Repository already has a release $tag. Raise the version in Directory.Build.props." }
$paths = $files | ForEach-Object { Join-Path $OutDir $_ }
$releaseNotes = if ($Notes) { $Notes } else { "ClearPath $version" }
gh release create $tag @paths --repo $Repository --title "ClearPath $version" --notes $releaseNotes --latest
if ($LASTEXITCODE -ne 0) { throw "The release could not be created (gh exited with $LASTEXITCODE)." }
Write-Host "Published: https://github.com/$Repository/releases/tag/$tag"
