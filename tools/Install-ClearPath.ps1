<#
.SYNOPSIS
  Installs ClearPath for every user of this computer. Run it on the computer, or from the RMM.

.DESCRIPTION
  Downloads the ClearPath package from the portal (or takes it from -Source), installs it in Program Files, saves the
  company's enrollment key for all users and sets ClearPath to start when someone signs in. The install is always
  for the whole computer, never for one user.

  Who runs it decides how it behaves:
    A person at the computer   Windows asks them for administrator rights (their own, or a technician's), and the
                               script goes on with those.
    The RMM (system account)   Nothing is asked. Without rights or without a key it stops with an exit code.
  Either way ClearPath is then started for whoever is signed in, in their own session and as themselves.

  The enrollment key ties the computer to one company. A script passes it with -EnrollmentKey. Run by hand without
  one, this asks for it. An update keeps the key that is already installed.

  With -UseNableAgent no key is needed: ClearPath asks the portal to recognize the computer by its N-able agent,
  which works for a company whose N-central customer ID has been entered in the portal. A computer the portal does
  not recognize asks the person for the key when ClearPath starts.

  BMB staff get a copy of this with the company's key filled in from the portal: Companies > Enrollment keys >
  Install.

  Exit codes: 0 installed, 2 no usable enrollment key, 3 the package could not be fetched or is incomplete,
  4 the key could not be saved, 5 no rights as an administrator (not given, or nobody there to ask).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File Install-ClearPath.ps1 -EnrollmentKey cp_xxxxxxxx
  powershell -ExecutionPolicy Bypass -File Install-ClearPath.ps1
  powershell -ExecutionPolicy Bypass -File Install-ClearPath.ps1 -UseNableAgent
  powershell -ExecutionPolicy Bypass -File Install-ClearPath.ps1 -Uninstall
#>
[CmdletBinding()]
param(
  [string]$EnrollmentKey,
  # Install without a key: the computer is recognized through its N-able agent.
  [switch]$UseNableAgent,
  # The ClearPath portal. The package is downloaded from here and the program sends its tickets here.
  [string]$ServerUrl = 'https://portal.bmbsolutions.com',
  # A folder or .zip that holds the program, instead of downloading it.
  [string]$Source,
  [switch]$Uninstall,
  # Do not start ClearPath afterwards.
  [switch]$NoLaunch,
  # For testing without administrator rights: install here instead of Program Files, keep the configuration in the
  # same folder, and leave out the all-users start-up entry and Start menu shortcut.
  [string]$InstallDir
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$testing = [bool]$InstallDir
if (-not $testing) { $InstallDir = Join-Path $env:ProgramFiles 'ClearPath' }
$exe = Join-Path $InstallDir 'ClearPath.exe'
$configDir = if ($testing) { $InstallDir } else { Join-Path $env:ProgramData 'ClearPath' }
$config = Join-Path $configDir 'clearpath.json'
$runKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'ClearPath.lnk'
# Where Windows keeps its list of installed apps (Settings > Apps), and the copy of this script that removes ClearPath.
$appsKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
$uninstaller = Join-Path $InstallDir 'Uninstall-ClearPath.ps1'

function Stop-WithMessage([string]$message, [int]$code) {
  [Console]::Error.WriteLine($message)
  exit $code
}

# Where files that could not be deleted are moved to; see Clear-InstallDir. Beside the install folder, because a
# file can only be renamed within its own drive.
$aside = "$InstallDir.old"

# The ClearPath processes that run from the install folder (or from what was moved aside), whoever they run as.
# Asked of PowerShell and of Windows (CIM): each can see a path the other cannot.
function Get-Installed {
  $ids = @{}
  foreach ($process in @(Get-Process ClearPath -ErrorAction SilentlyContinue)) {
    $path = $null
    try { $path = $process.Path } catch { }
    # One whose path cannot be read is taken for the installed copy, except when testing in another folder.
    if ($path) { if ($path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase)) { $ids[[int]$process.Id] = $true } }
    elseif (-not $testing) { $ids[[int]$process.Id] = $true }
  }
  try {
    foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name = 'ClearPath.exe'" -ErrorAction Stop)) {
      if ($process.ExecutablePath -and $process.ExecutablePath.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase)) { $ids[[int]$process.ProcessId] = $true }
    }
  }
  catch { }
  @($ids.Keys)
}

# Stops them, and looks again until none is left: one may be starting just as the others are stopped.
function Stop-Installed {
  for ($round = 0; $round -lt 8; $round++) {
    $ids = @(Get-Installed)
    if ($ids.Count -eq 0) { return }
    foreach ($id in $ids) { Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }
    Wait-Process -Id $ids -Timeout 10 -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
  }
  Write-Host "ClearPath is still running and could not be stopped (process $((Get-Installed) -join ', '))."
}

function Remove-Aside {
  if (Test-Path -LiteralPath $aside) { Remove-Item -LiteralPath $aside -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue }
}

# Empties the install folder. Windows refuses to delete a program's file while anything still has it open: a
# ClearPath that is only just gone, or a scanner reading it (seen on the first computers this was pushed to, 30
# December 2026: two installs in four stopped here, half-way through deleting). So what will not go is tried again
# for a few seconds, and after that moved aside, which Windows does allow for a file in use. The install then
# always ends with a complete set of new files. What was moved aside is deleted at the end, or by the next install.
function Clear-InstallDir {
  if (-not (Test-Path -LiteralPath $InstallDir)) { return }
  for ($round = 0; $round -lt 5; $round++) {
    Get-ChildItem -LiteralPath $InstallDir -Force | Remove-Item -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
    if (-not (Get-ChildItem -LiteralPath $InstallDir -Force)) { return }
    Start-Sleep -Seconds 2
    Stop-Installed
  }
  $inUse = @(Get-ChildItem -LiteralPath $InstallDir -Force -Recurse | Where-Object { -not $_.PSIsContainer })
  $to = Join-Path $aside ([Guid]::NewGuid().ToString('N'))
  New-Item -ItemType Directory -Force $to | Out-Null
  $number = 0
  foreach ($file in $inUse) {
    try { Move-Item -LiteralPath $file.FullName -Destination (Join-Path $to "$number-$($file.Name)") -Force }
    catch { Stop-WithMessage "ClearPath's files are in use and could not be replaced ($($file.Name): $($_.Exception.Message)). Restart the computer and install again." 6 }
    $number++
  }
  Get-ChildItem -LiteralPath $InstallDir -Force | Remove-Item -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
  Write-Host "$number files were still in use and were moved aside ($aside)."
}

# Lists ClearPath among the installed apps, with an Uninstall that runs this script's -Uninstall. The Windows
# installer (.msi) lists ClearPath itself: where it has, nothing is added, so the app is never listed twice.
function Register-InstalledApp {
  $fromInstaller = Get-ChildItem $appsKey -ErrorAction SilentlyContinue | ForEach-Object { Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue } |
    Where-Object { $_.DisplayName -eq 'ClearPath' -and $_.WindowsInstaller -eq 1 }
  if ($fromInstaller) {
    Remove-Item (Join-Path $appsKey 'ClearPath') -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
    return
  }
  if (-not $PSCommandPath) { return }
  Copy-Item -LiteralPath $PSCommandPath -Destination $uninstaller -Force
  $shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
  $remove = "`"$shell`" -NoProfile -ExecutionPolicy Bypass -File `"$uninstaller`" -Uninstall"
  $version = "$((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion)".Split('+')[0]
  $size = [int]((Get-ChildItem -LiteralPath $InstallDir -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
  $key = Join-Path $appsKey 'ClearPath'
  New-Item $key -Force | Out-Null
  Set-ItemProperty $key -Name DisplayName -Value 'ClearPath'
  Set-ItemProperty $key -Name DisplayVersion -Value $version
  Set-ItemProperty $key -Name Publisher -Value 'BMB Solutions'
  Set-ItemProperty $key -Name DisplayIcon -Value $exe
  Set-ItemProperty $key -Name InstallLocation -Value $InstallDir
  Set-ItemProperty $key -Name InstallDate -Value (Get-Date -Format 'yyyyMMdd')
  Set-ItemProperty $key -Name UninstallString -Value $remove
  Set-ItemProperty $key -Name QuietUninstallString -Value $remove
  Set-ItemProperty $key -Name EstimatedSize -Value $size -Type DWord
  Set-ItemProperty $key -Name NoModify -Value 1 -Type DWord
  Set-ItemProperty $key -Name NoRepair -Value 1 -Type DWord
}

# The N-able agent's appliance and customer number, which ClearPath sends to the portal to be recognized without a
# key. The agent keeps its files from ordinary users, so they are copied for the program while this runs with full
# rights. The program does that itself when it saves its settings; this does the same reading where the program did
# not, and says what it found, because the RMM's output is all anyone sees of an install that nobody watched.
function Save-AgentNumbers {
  $saved = Join-Path $configDir 'nable-agent.json'
  # Saved by the program, which has said so: nothing to add. The RMM keeps only the first lines of all this.
  if (Test-Path $saved) { return }
  $folders = @()
  $service = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\Windows Agent Service' -ErrorAction SilentlyContinue
  if ($service -and $service.ImagePath -match '^"?([^"]+\.exe)') { $folders += Split-Path (Split-Path $Matches[1]) }
  $folders += Join-Path ${env:ProgramFiles(x86)} 'N-able Technologies\Windows Agent'
  $file = $folders | ForEach-Object { Join-Path $_ 'config\ApplianceConfig.xml' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
  if (-not $file) { Write-Host "The N-able agent's ApplianceConfig.xml was not found in: $($folders -join '; ')"; return }
  try { $xml = New-Object System.Xml.XmlDocument; $xml.Load($file) }
  catch { Write-Host "The N-able agent's file $file could not be read: $($_.Exception.Message)"; return }
  $elements = @($xml.SelectNodes('//*'))
  $read = { param($name) "$(($elements | Where-Object { $_.LocalName -ieq $name } | Select-Object -First 1).InnerText)".Trim() }
  $appliance = & $read 'ApplianceID'
  $customer = & $read 'CustomerID'
  $isNumber = { param($value) $value -match '^\d{1,10}$' -and $value -notmatch '^0+$' }
  # The appliance number is what counts. An agent set up with an activation key holds -1 for its customer: that is
  # left empty, and the portal asks the RMM server whose the appliance is.
  if (& $isNumber $appliance) {
    if (-not (& $isNumber $customer)) { $customer = '' }
    New-Item -ItemType Directory -Force $configDir | Out-Null
    [IO.File]::WriteAllText($saved, "{`"applianceId`":`"$appliance`",`"customerId`":`"$customer`"}")
    Write-Host "Saved the N-able agent's numbers for ClearPath (read by this script; the program had not)."
    return
  }
  # Shapes, not values: 9 for a digit and a for a letter, so it shows whether a number is there at all.
  $shape = { param($value) if ($value) { ($value.Substring(0, [Math]::Min(24, $value.Length)) -replace '\d', '9' -replace '[A-Za-z]', 'a') + " ($($value.Length) characters)" } else { 'absent' } }
  Write-Host "The N-able agent's file $file holds no usable numbers. ApplianceID: $(& $shape $appliance). CustomerID: $(& $shape $customer)."
  Write-Host "It holds: $((@($elements | ForEach-Object { $_.LocalName } | Select-Object -Unique | Select-Object -First 40)) -join ', ')"
}

# A person at the keyboard can be asked things. The RMM (and anything started with -NonInteractive) cannot.
$personPresent = [Environment]::UserInteractive -and -not ([Environment]::GetCommandLineArgs() -match '^-NonI')

if (-not $testing) {
  $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
  $isAdministrator = (New-Object Security.Principal.WindowsPrincipal $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
  if (-not $isAdministrator) {
    if (-not $personPresent -or -not $PSCommandPath) { Stop-WithMessage 'Run this as an administrator.' 5 }
    # Start again with administrator rights: Windows asks the person for them, and this window waits for the result.
    $again = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    foreach ($name in $PSBoundParameters.Keys) {
      $value = $PSBoundParameters[$name]
      if ($value -is [switch]) { if ($value) { $again += "-$name" } }
      elseif ("$value" -match '"') { Stop-WithMessage "-$name cannot contain a quotation mark." 2 }
      else { $again += "-$name"; $again += "`"$value`"" }
    }
    Write-Host 'ClearPath is installed for the whole computer, which needs administrator rights. Windows is asking for them now.'
    try { $elevated = Start-Process powershell.exe -ArgumentList $again -Verb RunAs -Wait -PassThru }
    catch { Stop-WithMessage 'Administrator rights were not given, so nothing was changed.' 5 }
    switch ($elevated.ExitCode) {
      0 { Write-Host 'Done.' }
      2 { [Console]::Error.WriteLine('No usable enrollment key was given.') }
      3 { [Console]::Error.WriteLine('The ClearPath package could not be fetched or is incomplete.') }
      4 { [Console]::Error.WriteLine('The enrollment key could not be saved.') }
      6 { [Console]::Error.WriteLine('ClearPath''s files are in use. Restart the computer and install again.') }
      default { [Console]::Error.WriteLine("It did not finish (exit code $($elevated.ExitCode)).") }
    }
    exit $elevated.ExitCode
  }
}

if ($Uninstall) {
  Stop-Installed
  if (-not $testing) {
    Remove-ItemProperty $runKey -Name ClearPath -ErrorAction SilentlyContinue
    if (Test-Path $shortcut) { Remove-Item $shortcut -Force -Confirm:$false }
    if (Test-Path $configDir) { Remove-Item $configDir -Recurse -Force -Confirm:$false }
    Remove-Item (Join-Path $appsKey 'ClearPath') -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
  }
  # Started from Settings, this script is the copy inside that folder: leave the folder before removing it.
  Set-Location $env:SystemRoot
  Clear-InstallDir
  if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue }
  Remove-Aside
  if (Test-Path -LiteralPath $aside) { Write-Host "Some files were still in use. They are in $aside and can be deleted after a restart." }
  Write-Host 'ClearPath was removed.'
  exit 0
}

# --- The enrollment key: given, already installed, or asked for ---

$EnrollmentKey = "$EnrollmentKey".Trim()
if (-not $EnrollmentKey -and (Test-Path $config)) {
  try { $EnrollmentKey = "$((Get-Content -LiteralPath $config -Raw | ConvertFrom-Json).enrollmentKey)".Trim() } catch { $EnrollmentKey = '' }
  if ($EnrollmentKey) { Write-Host 'Keeping the enrollment key that is already installed.' }
}
if (-not $EnrollmentKey -and -not $UseNableAgent) {
  # A person is asked. The RMM is not: it has to pass the key.
  if ($personPresent) {
    try { $EnrollmentKey = "$(Read-Host 'Enrollment key for this company')".Trim() } catch { $EnrollmentKey = '' }
  }
}
if (-not $EnrollmentKey -and -not $UseNableAgent) { Stop-WithMessage 'No enrollment key was given. Pass -EnrollmentKey.' 2 }
if ($EnrollmentKey -and $EnrollmentKey -notmatch '^[A-Za-z0-9_-]{8,200}$') { Stop-WithMessage 'That does not look like an enrollment key.' 2 }
if (-not $EnrollmentKey) {
  Write-Host 'No enrollment key: ClearPath will ask the portal to recognize this computer by its N-able agent.'
  if (-not (Get-Service -Name 'Windows Agent Service' -ErrorAction SilentlyContinue)) {
    Write-Host 'No N-able agent was found on this computer, so ClearPath will ask for an enrollment key when it starts.'
  }
}

# --- The package ---

$work = Join-Path ([IO.Path]::GetTempPath()) "clearpath-install-$PID"
try {
  if ($Source -and (Test-Path -LiteralPath $Source -PathType Container)) {
    $package = (Resolve-Path -LiteralPath $Source).Path
  }
  else {
    New-Item -ItemType Directory -Force $work | Out-Null
    $zip = $Source
    if (-not $zip) {
      $zip = Join-Path $work 'ClearPath.zip'
      $url = "$($ServerUrl.TrimEnd('/'))/downloads/ClearPath-x64.zip"
      Write-Host "Downloading $url"
      try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing
      }
      catch { Stop-WithMessage "The ClearPath package could not be downloaded: $($_.Exception.Message)" 3 }
    }
    $package = Join-Path $work 'package'
    try {
      Add-Type -AssemblyName System.IO.Compression.FileSystem
      [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $zip).Path, $package)
    }
    catch { Stop-WithMessage "The ClearPath package could not be opened: $($_.Exception.Message)" 3 }
  }
  if (-not (Test-Path (Join-Path $package 'ClearPath.exe'))) { Stop-WithMessage 'The package does not contain ClearPath.exe.' 3 }

  # --- Install ---

  Stop-Installed
  Remove-Aside
  New-Item -ItemType Directory -Force $InstallDir | Out-Null
  Clear-InstallDir
  Copy-Item (Join-Path $package '*') $InstallDir -Recurse -Force

  # The program writes its own configuration, so the menu and branding shipped in the package are kept.
  $arguments = @('--set-enrollment-key', $EnrollmentKey, '--server-url', $ServerUrl, '--out', "`"$config`"")
  # Without a key only the portal's address is saved.
  if (-not $EnrollmentKey) { $arguments = @('--set-server-url', $ServerUrl, '--out', "`"$config`"") }
  # What the program says about that step is passed on: it names the files it wrote, never the key.
  $said = Join-Path ([IO.Path]::GetTempPath()) "clearpath-install-$PID.txt"
  $saved = Start-Process -FilePath $exe -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden -RedirectStandardOutput $said
  if (Test-Path -LiteralPath $said) {
    Get-Content -LiteralPath $said | Where-Object { $_ } | ForEach-Object { Write-Host "ClearPath.exe: $_" }
    Remove-Item -LiteralPath $said -Force -Confirm:$false -ErrorAction SilentlyContinue
  }
  if ($saved.ExitCode -ne 0) { Stop-WithMessage "The enrollment key could not be saved (ClearPath.exe exited with $($saved.ExitCode))." 4 }
  # Never a reason to fail an install: without the numbers ClearPath asks for an enrollment key, as it always could.
  if (-not $EnrollmentKey) { try { Save-AgentNumbers } catch { Write-Host "The N-able agent's numbers could not be saved: $($_.Exception.Message)" } }

  if (-not $testing) {
    Set-ItemProperty $runKey -Name ClearPath -Value "`"$exe`""
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($shortcut)
    $link.TargetPath = $exe
    $link.Arguments = '--show-popup'
    $link.WorkingDirectory = $InstallDir
    $link.Description = 'ClearPath support'
    $link.Save()
    # Never a reason to fail an install that has otherwise worked.
    try { Register-InstalledApp } catch { Write-Host "ClearPath could not be added to the list of installed apps: $($_.Exception.Message)" }
  }
}
finally {
  if (Test-Path $work) { Remove-Item $work -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue }
}
Remove-Aside

Write-Host "ClearPath $("$((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion)".Split('+')[0]) is installed in $InstallDir"
if ($NoLaunch) {
  Write-Host 'It starts for each person the next time they sign in.'
}
elseif ($testing) {
  Start-Process -FilePath $exe
}
else {
  # This runs as an administrator or as the system account, not as the person at the desk. The program starts
  # itself in the session of everyone who is signed in, as them (a short-lived scheduled task for the Users group).
  $started = Start-Process -FilePath $exe -ArgumentList '--start-for-signed-in-users' -PassThru -WindowStyle Hidden
  $null = $started.Handle   # without this, Windows PowerShell does not report the exit code
  # It takes a few seconds. An older ClearPath (from -Source) does not know this option and would start the program
  # itself, under this account, and never return: that one is stopped, and the program starts at the next sign-in.
  if (-not $started.WaitForExit(120000)) {
    Stop-Process -Id $started.Id -Force -ErrorAction SilentlyContinue
    Write-Host 'It starts for each person the next time they sign in.'
  }
  elseif ($started.ExitCode -eq 0) { Write-Host 'It is running for whoever is signed in, and starts for each person as they sign in.' }
  else { Write-Host 'It starts for each person the next time they sign in.' }
}
exit 0
