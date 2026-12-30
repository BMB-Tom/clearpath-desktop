# ClearPath desktop

The ClearPath support app for Windows and macOS. It sits in the notification area (the menu bar on a Mac) and gives
the people at a company one place to reach their IT support: a popup with contact details and facts about the
computer, a form that files a support ticket through the company's ClearPath portal with an optional screenshot or
screen video, and whatever links and commands the support desk configures.

It is built by BMB Solutions as a replacement for N-able's Connect2Help tray app, and reads that app's configuration.

The portal the app talks to is a separate, private project. This repository holds only the desktop app.

## What is here

| Folder | What it is |
| --- | --- |
| `ClearPath.Desktop.Core` | Everything both editions share: configuration, the portal client, the ticket form's rules and wording, updates, the design's numbers. No windows. |
| `ClearPath.Desktop` | The Windows edition (WinUI 3, Windows App SDK). Windows 10 1809 and later, x64. |
| `ClearPath.Desktop.Mac` | The macOS edition (Avalonia). Apple Silicon and Intel. |
| `ClearPath.Desktop.Tests` | Tests for all three, including checks that the two editions have the same windows, controls and wording. |
| `installer` | The Windows installer (WiX 5). |
| `tools` | Install scripts for both systems, packaging, and the release script. |

Behaviour and wording live in `ClearPath.Desktop.Core`, so the editions cannot drift apart. A change to one edition's
windows is made to the other's as well; the tests fail when it is not.

## Building and testing

Needs the .NET 10 SDK, on Windows.

```powershell
dotnet build ClearPath.Desktop\ClearPath.Desktop.csproj -c Debug -p:Platform=x64
dotnet test  ClearPath.Desktop.Tests\ClearPath.Desktop.Tests.csproj
```

The macOS edition compiles and is tested on Windows (its windows are drawn headless), but it has to be tried on a Mac
before a release: screen capture, the menu bar icon, the glass and the installer only exist there. To look at its
windows on a PC:

```powershell
$env:CLEARPATH_RENDER_DIR = 'C:\some\folder'
dotnet test ClearPath.Desktop.Tests\ClearPath.Desktop.Tests.csproj --filter "FullyQualifiedName~MacWindowTests"
```

## Configuration

The app reads `clearpath.json` from beside the program, or from `%ProgramData%\ClearPath` (on a Mac,
`/Library/Application Support/ClearPath`). `ClearPath.Desktop\clearpath.sample.json` shows every part: the portal's
address, the company's enrollment key, the names and texts shown, and the menu.

- `serverUrl`: the ClearPath portal. Tickets go there.
- `enrollmentKey`: ties the computer to one company. The portal issues it. It is put in place by the installer and is
  never part of a package or of this repository.
- `items`: the menu. Types are `NewTicket`, `OpenPortal`, `WebLink`, `MailLink`, `MailAttach`, `MailNoClient`,
  `LocalCommand` and `Separator`.
- `colors`: optional colours for the popup, as in Connect2Help. Left out, the popup uses the design below.
- `theme`: `dark` or `light`. Left out, the app follows the system's setting.
- `checkForUpdates` (default `true`) and `updateRepository`: see Updates.

A Connect2Help `tray.xml` is converted with `ClearPath.exe --import-tray-xml <tray.xml>`. `ClearPath.exe --help` lists
the other command-line modes.

## Design

Both editions draw from `ClearPath.Desktop.Core\Design.cs`: a sheet of frosted glass lit from behind by three slow
lights in coral, violet and blue; text at three strengths; glass cards with a thin edge; one warm accent (`#FF8A65`)
for the main button; and one easing curve, `cubic-bezier(0.16, 1, 0.3, 1)`, with cards that fade in and rise one
after another.

The design comes in two looks, `Design.Dark` (tint `#12111E`, white ink) and `Design.Light` (tint `#F3F1FA`,
near-black ink). The app follows the system's dark or light setting and changes with it while running.
`"theme": "dark"` or `"light"` in the configuration keeps it in one look.

The lights stop when a window is hidden. On Windows nothing moves when the system's animations are turned off.

On Windows the glass is the system's thin acrylic. On macOS it is Avalonia's acrylic material, falling back to a
solid tint where the system gives no blur.

## Installing

ClearPath is installed for every user of a computer, by an administrator or by the RMM.

- Windows: `ClearPath-x64.msi`, or `tools\Install-ClearPath.ps1 -EnrollmentKey cp_...`
- macOS: `sudo bash tools/install-clearpath.sh --enrollment-key cp_...`

Run again, each of them updates the app and keeps the key that is installed.

On Windows either one lists ClearPath once under Settings > Apps, where it can be removed (the script from 0.3.1);
`Install-ClearPath.ps1 -Uninstall` removes it too. On macOS, `sudo bash tools/install-clearpath.sh --uninstall`.

A computer that has the N-able (N-central) agent can be installed without a key: `Install-ClearPath.ps1
-UseNableAgent`, `install-clearpath.sh --use-nable-agent`, or the MSI under its plain name. The app then sends the
agent's appliance and customer numbers to the portal with the computer's name. The agent keeps its configuration
file from ordinary users (on Windows only administrators and the system account may read it), and the app runs as
the person at the desk. So from 0.3.1 every install, which runs with those rights, copies the two numbers to
`nable-agent.json` beside the machine-wide `clearpath.json`, and the app reads them there when it cannot read the
agent's own file. Run the install again after the agent has been reinstalled. An agent set up with an activation
key holds no customer number: from 0.3.2 the appliance number is then sent alone, and the portal accepts it only
from a computer whose name the RMM server has for that appliance. The portal decides, by asking the RMM server itself, whether that computer belongs to one of its
companies. The app holds no address or sign-in for the RMM server. A computer the portal does not recognize asks for
an enrollment key in the usual window. On macOS this is untested, and the name of the customer setting in the
agent's file is a guess.

## Recording the screen on macOS

macOS lets a program see the screen only after the person has switched it on under Privacy & Security > Screen
Recording. From 0.3.4 "Record a video" is always on the ticket form. Pressed without that permission, it has macOS
ask, opens that page of System Settings and says on the form what to do; "Take a new screenshot" does the same when
it gets no picture. Before, the button was left out until the permission had been given and the app restarted,
which told nobody why. macOS ties the permission to the app's signature, and the app is signed on the computer at
install rather than with an Apple Developer ID, so an update may ask for it again. On macOS this is untested.

## Checking in

From 0.3.3 the app tells the portal that it is running: about half a minute after it starts, every half hour, and
at once when the state of the computer's N-able agent changes. It sends its version, the system's version and one
word for the agent (`running`, `stopped`, or `none` where there is no agent or it cannot be read), with the token the
computer was given when it enrolled. Nothing else goes with it. The support team sees from this which computers
have a working ClearPath and where the agent has stopped. With `"monitorNableAgent": false` nothing is said of the
agent. A check-in never asks the person anything and never enrolls a computer with its key; one that fails is tried
again at the next. `AppSession.StartCheckIns` holds it for both editions. On macOS this is untested.

## Updates

The app looks for a newer version shortly after it starts and a few times a day after that. It reads
`clearpath-update.json` from this repository's latest release: an ordinary download that sends nothing about the
computer or its company. When the release is newer than the running version:

- the popup shows an "Update available" card, the icon's menu gains an "Update to ..." entry, and one notification
  is shown for that version;
- "Update now" downloads the package for this system, checks its size and SHA-256 against the release's list, and
  hands it to the system's installer. That asks for an administrator (the Windows prompt, or the macOS password
  window), because ClearPath is installed for all users. The installer closes the app and starts the new version.

Someone who is not an administrator cannot go past that prompt; their computers are updated by IT support with the
install script or the RMM, as before. A copy that does not run from the usual place (`%ProgramFiles%\ClearPath`,
`/Applications/ClearPath.app`) shows the card without the button.

Set `"checkForUpdates": false` where updates are only ever pushed centrally. `"updateRepository": "owner/name"` takes
releases from another repository.

The packages are not code-signed yet. The download is checked against a list that comes from the same release, which
catches a damaged download, not a release that was tampered with at its source.

### Making a release

1. Raise `<Version>` in `Directory.Build.props`. Both editions take their version from it.
2. Build and try the packages: `pwsh tools\release.ps1 -Notes "What changed, in a line or two."`
   The files go to `release\<version>\`.
3. Publish: the same command with `-Publish` (needs the GitHub CLI, signed in). It creates the release `v<version>`
   with the packages and `clearpath-update.json`.

Every installed copy offers a release once it is the repository's latest, so publish only what has been tried.
