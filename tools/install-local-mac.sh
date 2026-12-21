#!/bin/bash
#
# Installs the ClearPath menu bar app for the current Mac user, for testing. No sudo needed.
# It is the macOS counterpart of install-local.ps1. Run it on a Mac that has the .NET 10 SDK, from a checkout.
#
# Publishes a Release build for this Mac, copies ClearPath.app to ~/Applications, sets it to start at sign-in and
# starts it. Run it again after a code change to update the installed copy.
#
# The first install copies clearpath.sample.json as clearpath.json, which points at the local portal
# (http://localhost:5284) and uses the local enrollment key from the seed. An existing clearpath.json is kept.
#
#   ./install-local-mac.sh
#   ./install-local-mac.sh --no-startup     do not start ClearPath when signing in
#   ./install-local-mac.sh --no-launch      install without starting the app afterwards
#   ./install-local-mac.sh --uninstall      remove everything it added
#
# Written for the bash that ships with macOS (3.2). Plain ASCII.

set -eu

UNINSTALL=0
NO_STARTUP=0
NO_LAUNCH=0
for argument in "$@"; do
  case "$argument" in
    --uninstall) UNINSTALL=1 ;;
    --no-startup) NO_STARTUP=1 ;;
    --no-launch) NO_LAUNCH=1 ;;
    -h|--help) sed -n '2,16p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "Unknown option: $argument" >&2; exit 1 ;;
  esac
done

TOOLS="$(cd "$(dirname "$0")" && pwd)"
PROJECT="$TOOLS/../ClearPath.Desktop.Mac/ClearPath.Desktop.Mac.csproj"
INSTALL_DIR="$HOME/Applications"
APP="$INSTALL_DIR/ClearPath.app"
PROGRAM_DIR="$APP/Contents/MacOS"
EXE="$PROGRAM_DIR/ClearPath"
CONFIG="$PROGRAM_DIR/clearpath.json"
LABEL='com.bmbsolutions.clearpath'

stop_installed() {
  launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
  pkill -f "$EXE" 2>/dev/null || true
  local waited=0
  while pgrep -f "$EXE" >/dev/null 2>&1 && [ "$waited" -lt 10 ]; do sleep 1; waited=$((waited + 1)); done
}

if [ "$UNINSTALL" -eq 1 ]; then
  stop_installed
  rm -f "$HOME/Library/LaunchAgents/$LABEL.plist"
  rm -rf "$APP"
  # The device token and log are per user and separate from the program; they go too so a reinstall enrolls afresh.
  rm -rf "$HOME/Library/Application Support/ClearPath"
  echo 'ClearPath was removed.'
  exit 0
fi

case "$(uname -m)" in
  arm64) RID='osx-arm64' ;;
  *) RID='osx-x64' ;;
esac

STAGING="$(mktemp -d "${TMPDIR:-/tmp}/clearpath-publish.XXXXXX")"
cleanup() { rm -rf "$STAGING"; }
trap cleanup EXIT

# Publishing for macOS also assembles ClearPath.app beside the publish folder (see the project file).
dotnet publish "$PROJECT" -c Release -r "$RID" --self-contained true -o "$STAGING/publish" --nologo -v quiet

# Everything is replaced except the configuration, which belongs to whoever is testing.
KEPT=''
if [ -f "$CONFIG" ]; then
  KEPT="$STAGING/kept-clearpath.json"
  cp "$CONFIG" "$KEPT"
fi
stop_installed
mkdir -p "$INSTALL_DIR"
rm -rf "$APP"
cp -R "$STAGING/ClearPath.app" "$APP"
chmod 755 "$EXE"
if [ -n "$KEPT" ]; then cp "$KEPT" "$CONFIG"; else cp "$PROGRAM_DIR/clearpath.sample.json" "$CONFIG"; fi

# Seal the app as a whole, so macOS keeps one set of permissions (screen recording, mail) for it between starts.
codesign --force --deep --sign - "$APP" >/dev/null 2>&1 || echo 'Note: the app could not be signed.' >&2

if [ "$NO_STARTUP" -eq 1 ]; then "$EXE" --unregister-startup >/dev/null; else "$EXE" --register-startup >/dev/null; fi
if [ "$NO_LAUNCH" -eq 0 ]; then open "$APP"; fi

echo "ClearPath is installed in $APP"
echo "Configuration: $CONFIG"
