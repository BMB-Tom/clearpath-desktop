#Requires -Version 7
<#
.SYNOPSIS
  Builds the macOS ClearPath packages that install-clearpath.sh downloads, and puts them where the portal serves them.
  It is the macOS counterpart of package.ps1 and runs on this Windows PC: no Mac is needed to build.

.DESCRIPTION
  Publishes a Release build that carries .NET with it for each kind of Mac, as a ClearPath.app, adds a clearpath.json
  with the portal address, the menu and the branding but no enrollment key, and writes

    portal\src\frontend\public\downloads\ClearPath-mac-arm64.tar.gz    Apple Silicon
    portal\src\frontend\public\downloads\ClearPath-mac-x64.tar.gz      Intel
    portal\src\frontend\public\downloads\install-clearpath.sh

  The portal's build copies that folder as it is, so the next portal deploy publishes them at <portal>/downloads/.
  None of the files is committed. Run this, as well as package.ps1, before `npm run deploy:package` whenever the
  desktop app or an install script has changed.

  The archive is a .tar.gz, not a .zip, because it has to carry the Unix permissions that mark the program as
  something macOS may run. Windows files have none, so they are set here as the archive is written.

  The app is signed only "ad hoc" (by the build, with no Apple Developer ID). That is enough for it to run when it is
  installed by install-clearpath.sh. A copy downloaded through a browser and opened by hand is refused by macOS.

  Needs PowerShell 7 (pwsh), for the .tar.gz writer.

.EXAMPLE
  pwsh .\package-mac.ps1
  pwsh .\package-mac.ps1 -ServerUrl http://localhost:5284     # packages for testing against the local portal
#>
[CmdletBinding()]
param(
  [string]$ServerUrl = 'https://portal.bmbsolutions.com',
  # Where the files go. The default is the portal's downloads folder.
  [string]$OutDir,
  # The kinds of Mac to build for: arm64 (Apple Silicon) and x64 (Intel).
  [ValidateSet('arm64', 'x64')]
  [string[]]$Architecture = @('arm64', 'x64')
)

$ErrorActionPreference = 'Stop'
if (-not $OutDir) {
  # Beside the portal's source (the two are worked on together) it is the portal's downloads folder; on its own, a folder here.
  $portalPublic = Join-Path $PSScriptRoot '..\..\portal\src\frontend\public'
  $OutDir = if (Test-Path $portalPublic) { Join-Path $portalPublic 'downloads' } else { Join-Path $PSScriptRoot '..\release' }
}

$project = Join-Path $PSScriptRoot '..\ClearPath.Desktop.Mac\ClearPath.Desktop.Mac.csproj' | Resolve-Path
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

# Files macOS has to be allowed to run. Everything else is only read.
function Test-Runnable([string]$relativePath) {
  $relativePath -eq 'ClearPath.app/Contents/MacOS/ClearPath' -or
  $relativePath -eq 'ClearPath.app/Contents/MacOS/createdump' -or
  $relativePath -like '*.dylib'
}

# Writes $folder (named ClearPath.app) into a .tar.gz with Unix permissions: 755 for folders and programs, 644 for the rest.
function Write-Archive([string]$appFolder, [string]$file) {
  $readOnly = [IO.UnixFileMode]'UserRead, UserWrite, GroupRead, OtherRead'
  $runnable = $readOnly -bor [IO.UnixFileMode]'UserExecute, GroupExecute, OtherExecute'
  $parent = Split-Path $appFolder -Parent
  $out = [IO.File]::Create($file)
  try {
    $gzip = [IO.Compression.GZipStream]::new($out, [IO.Compression.CompressionLevel]::Optimal)
    $tar = [System.Formats.Tar.TarWriter]::new($gzip, [System.Formats.Tar.TarEntryFormat]::Pax, $false)
    try {
      $entries = @(Get-Item -LiteralPath $appFolder) + @(Get-ChildItem -LiteralPath $appFolder -Recurse -Force | Sort-Object FullName)
      foreach ($entry in $entries) {
        $name = [IO.Path]::GetRelativePath($parent, $entry.FullName).Replace('\', '/')
        if ($entry.PSIsContainer) {
          $tarEntry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::Directory, "$name/")
          $tarEntry.Mode = $runnable
          $tar.WriteEntry($tarEntry)
        }
        else {
          $tarEntry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, $name)
          $tarEntry.Mode = if (Test-Runnable $name) { $runnable } else { $readOnly }
          $tarEntry.ModificationTime = $entry.LastWriteTimeUtc
          $stream = [IO.File]::OpenRead($entry.FullName)
          try {
            $tarEntry.DataStream = $stream
            $tar.WriteEntry($tarEntry)
          }
          finally { $stream.Dispose() }
        }
      }
    }
    finally {
      $tar.Dispose()
      $gzip.Dispose()
    }
  }
  finally { $out.Dispose() }
}

$written = @()
foreach ($arch in $Architecture) {
  $staging = Join-Path ([IO.Path]::GetTempPath()) "clearpath-package-mac-$arch-$PID"
  try {
    # Publishing for macOS also assembles ClearPath.app beside the publish folder (see the project file).
    # No debug files: they are of no use on a customer's computer and carry folder names from the computer that built them.
    dotnet publish $project -c Release -r "osx-$arch" --self-contained true -p:DebugType=none -p:DebugSymbols=false -o (Join-Path $staging 'publish') --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "The build for $arch failed (dotnet publish exited with $LASTEXITCODE)." }
    $app = Join-Path $staging 'ClearPath.app'
    $programFolder = Join-Path $app 'Contents\MacOS'
    if (-not (Test-Path (Join-Path $programFolder 'ClearPath'))) { throw "The build for $arch did not produce ClearPath.app." }

    # The shipped configuration: the sample's menu and branding, this portal, and no key. The key is per company and
    # is added on the computer by the install script (or typed into the program on first run).
    $sample = Join-Path $programFolder 'clearpath.sample.json'
    $settings = (Get-Content $sample | Where-Object { $_ -notmatch '^\s*//' }) -join "`n" | ConvertFrom-Json
    $settings.serverUrl = $ServerUrl
    $settings.PSObject.Properties.Remove('enrollmentKey')
    [IO.File]::WriteAllText((Join-Path $programFolder 'clearpath.json'), ($settings | ConvertTo-Json -Depth 10))
    Remove-Item $sample -Confirm:$false

    $archive = Join-Path $OutDir "ClearPath-mac-$arch.tar.gz"
    if (Test-Path $archive) { Remove-Item $archive -Confirm:$false }
    Write-Archive $app $archive
    $written += $archive
  }
  finally {
    if (Test-Path $staging) { Remove-Item $staging -Recurse -Force -Confirm:$false }
  }
}

# The install script goes out with this portal as its default, so running it by hand needs no address. It must reach
# the Mac with Unix line endings, whatever this PC's checkout uses.
$installer = Get-Content (Join-Path $PSScriptRoot 'install-clearpath.sh') -Raw
$installer = $installer -replace "(?m)^SERVER_URL='[^']*'", "SERVER_URL='$ServerUrl'"
$installer = $installer -replace "`r`n", "`n"
[IO.File]::WriteAllText((Join-Path $OutDir 'install-clearpath.sh'), $installer, [Text.UTF8Encoding]::new($false))

foreach ($archive in $written) {
  Write-Host ("Package:        {0}  ({1:N0} MB)" -f $archive, ((Get-Item $archive).Length / 1MB))
}
Write-Host "Install script: $(Join-Path $OutDir 'install-clearpath.sh')"
Write-Host "Portal address: $ServerUrl"
