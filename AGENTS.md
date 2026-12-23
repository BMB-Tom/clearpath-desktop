# Notes for anyone (or any agent) changing this code

This repository is public. The portal it talks to is private and is not here.

## Never in this repository

- An enrollment key, a device token, a password or any other secret. Tests use made-up keys (`cp_key-for-tests`) and
  `example.com` addresses.
- A real `clearpath.json`. Only `clearpath.sample.json` is committed, and it carries a placeholder key.
- Anything about the portal's hosting, its database or the people who use it.
- `.claude/`, build output, or the `release\` folder.

Before a commit, look at what is staged for the above.

## Two editions, one feature set

Every change to the Windows app is made to the macOS app as well, and the reverse.

- Behaviour and wording go in `ClearPath.Desktop.Core`. A window only lays out controls and calls into it.
- `EditionParityTests` compares each `.xaml` with its `.axaml`: the same windows, the same named controls in the same
  order, the same labels and length limits. Keep it passing.
- The look comes from `Core\Design.cs`. Do not put a colour, a size or a duration for the shared design into one
  edition only. It has a dark and a light palette: anything drawn on the glass takes its colour and strength from
  the palette in use, never a fixed white or black, and is looked at in both.
- The macOS edition cannot be run on Windows. Say plainly what was only checked from headless pictures.

## Updates

- The app offers whatever release is the repository's latest, to every installed copy. Publishing a release is a
  deployment: do it only when asked, with `tools\release.ps1 -Publish`.
- A release's version comes from `Directory.Build.props`. The Windows installer refuses to install over a higher
  version.
- `Updater` accepts only plain file names, a size and a SHA-256 from the release's list, and only fetches over https
  (or from this computer, for tests). Keep those checks.
- The app updates itself only when it runs from where the installers put it.

## Scripts

- `Install-ClearPath.ps1` runs under Windows PowerShell 5.1 from an RMM: plain ASCII, CRLF line endings.
- `install-clearpath.sh` runs under the bash that ships with macOS (3.2): plain ASCII, LF line endings.
- WiX stays at version 5.
- An install without a key (`-UseNableAgent` / `--use-nable-agent`) saves only the portal's address. Whether the
  computer is then accepted is the portal's decision; the app only reports what the N-able agent's file says.

## Working here

- Run `dotnet test ClearPath.Desktop.Tests\ClearPath.Desktop.Tests.csproj` before saying something works.
- Interface text is short and plain. No jargon in anything a customer reads.
- Commit and push only when asked.
