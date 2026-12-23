#!/bin/bash
#
# Installs ClearPath for every user of this Mac, never for one user. Run it on the Mac, or from the RMM.
# It is the macOS counterpart of Install-ClearPath.ps1 and does the same things in the same order.
#
# Downloads the ClearPath package from the portal (or takes it from --source), installs it in /Applications, saves the
# company's enrollment key for all users and sets ClearPath to start when someone signs in.
#
# Who runs it decides how it behaves. A person at a terminal who is not root is asked for their password by sudo,
# and the script goes on with it. The RMM runs it as root and nothing is asked: without root or without a key it
# stops with an exit code. Either way ClearPath is then started for whoever is signed in.
#
# The enrollment key ties the computer to one company. A script passes it with --enrollment-key. Run by hand without
# one, this asks for it. An update keeps the key that is already installed.
#
# With --use-nable-agent no key is needed: ClearPath asks the portal to recognize the computer by its N-able agent,
# which works for a company whose N-central customer ID has been entered in the portal. A computer the portal does
# not recognize asks the person for the key when ClearPath starts.
#
# Exit codes: 0 installed, 2 no usable enrollment key, 3 the package could not be fetched or is incomplete,
# 4 the key could not be saved, 5 no rights as root (not given, or nobody there to ask).
#
#   sudo bash install-clearpath.sh --enrollment-key cp_xxxxxxxx
#   sudo bash install-clearpath.sh
#   sudo bash install-clearpath.sh --use-nable-agent
#   sudo bash install-clearpath.sh --uninstall
#
# Options:
#   --enrollment-key KEY   the company's enrollment key
#   --use-nable-agent      install without a key: the computer is recognized through its N-able agent
#   --server-url URL       the ClearPath portal: the package is downloaded from here and tickets are sent here
#   --source PATH          a folder that holds ClearPath.app, or a .tar.gz of it, instead of downloading
#   --uninstall            remove ClearPath from this Mac
#   --no-launch            do not start ClearPath afterwards
#   --install-dir DIR      for testing without sudo: install here instead of /Applications, keep the configuration
#                          inside the app, and leave out the all-users start-up entry
#
# Written for the bash that ships with macOS (3.2). Plain ASCII.

set -u

SERVER_URL='https://portal.bmbsolutions.com'
ENROLLMENT_KEY=''
USE_NABLE_AGENT=0
SOURCE=''
UNINSTALL=0
NO_LAUNCH=0
INSTALL_DIR=''
LABEL='com.bmbsolutions.clearpath'

stop_with_message() {
  echo "$1" >&2
  exit "$2"
}

ORIGINAL_ARGUMENTS=("$@")
while [ $# -gt 0 ]; do
  case "$1" in
    --enrollment-key) [ $# -ge 2 ] || stop_with_message '--enrollment-key needs a value.' 2; ENROLLMENT_KEY="$2"; shift 2 ;;
    --server-url) [ $# -ge 2 ] || stop_with_message '--server-url needs a value.' 3; SERVER_URL="$2"; shift 2 ;;
    --source) [ $# -ge 2 ] || stop_with_message '--source needs a value.' 3; SOURCE="$2"; shift 2 ;;
    --install-dir) [ $# -ge 2 ] || stop_with_message '--install-dir needs a value.' 3; INSTALL_DIR="$2"; shift 2 ;;
    --use-nable-agent) USE_NABLE_AGENT=1; shift ;;
    --uninstall) UNINSTALL=1; shift ;;
    --no-launch) NO_LAUNCH=1; shift ;;
    -h|--help) sed -n '2,36p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) stop_with_message "Unknown option: $1" 3 ;;
  esac
done

if [ "$(uname -s)" != 'Darwin' ]; then stop_with_message 'This installs the macOS edition of ClearPath. On Windows use Install-ClearPath.ps1.' 3; fi

TESTING=0
if [ -n "$INSTALL_DIR" ]; then TESTING=1; else INSTALL_DIR='/Applications'; fi
APP="$INSTALL_DIR/ClearPath.app"
EXE="$APP/Contents/MacOS/ClearPath"
if [ "$TESTING" -eq 1 ]; then
  CONFIG_DIR="$APP/Contents/MacOS"
else
  CONFIG_DIR='/Library/Application Support/ClearPath'
fi
CONFIG="$CONFIG_DIR/clearpath.json"
LAUNCH_AGENT="/Library/LaunchAgents/$LABEL.plist"

if [ "$TESTING" -eq 0 ] && [ "$(id -u)" -ne 0 ]; then
  # The install is for the whole Mac, so it needs root. A person at a terminal is asked for their password by sudo
  # and the script goes on with it. With nobody to ask (the RMM runs it as root already) it stops here.
  if [ -t 0 ] && [ -f "$0" ]; then
    echo 'ClearPath is installed for the whole Mac, which needs an administrator. sudo is asking for the password now.'
    exec sudo bash "$0" ${ORIGINAL_ARGUMENTS[@]+"${ORIGINAL_ARGUMENTS[@]}"}
  fi
  stop_with_message 'Run this with sudo.' 5
fi

# The person signed in at the screen, if there is one. Empty at the login window.
console_user() {
  local user
  user="$(stat -f%Su /dev/console 2>/dev/null)"
  case "$user" in ''|root|loginwindow|_mbsetupuser) echo '' ;; *) echo "$user" ;; esac
}

stop_installed() {
  local user uid
  user="$(console_user)"
  if [ "$TESTING" -eq 0 ] && [ -n "$user" ]; then
    uid="$(id -u "$user" 2>/dev/null)"
    [ -n "$uid" ] && launchctl bootout "gui/$uid/$LABEL" 2>/dev/null
  fi
  # Any copy started another way (opened from Finder, or another user's session).
  pkill -f "$EXE" 2>/dev/null
  local waited=0
  while pgrep -f "$EXE" >/dev/null 2>&1 && [ "$waited" -lt 15 ]; do sleep 1; waited=$((waited + 1)); done
  return 0
}

if [ "$UNINSTALL" -eq 1 ]; then
  stop_installed
  if [ "$TESTING" -eq 0 ]; then
    rm -f "$LAUNCH_AGENT"
    rm -rf "$CONFIG_DIR"
  fi
  rm -rf "$APP"
  echo 'ClearPath was removed.'
  exit 0
fi

# --- The enrollment key: given, already installed, or asked for ---

trim() { printf '%s' "$1" | sed -e 's/^[[:space:]]*//' -e 's/[[:space:]]*$//'; }

ENROLLMENT_KEY="$(trim "$ENROLLMENT_KEY")"
if [ -z "$ENROLLMENT_KEY" ] && [ -f "$CONFIG" ]; then
  ENROLLMENT_KEY="$(sed -n 's/.*"enrollmentKey"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' "$CONFIG" | head -n 1)"
  ENROLLMENT_KEY="$(trim "$ENROLLMENT_KEY")"
  [ -n "$ENROLLMENT_KEY" ] && echo 'Keeping the enrollment key that is already installed.'
fi
if [ -z "$ENROLLMENT_KEY" ] && [ "$USE_NABLE_AGENT" -eq 0 ] && [ -t 0 ]; then
  # A person at the keyboard is asked. The RMM is not: it has to pass the key.
  printf 'Enrollment key for this company: '
  read -r ENROLLMENT_KEY || ENROLLMENT_KEY=''
  ENROLLMENT_KEY="$(trim "$ENROLLMENT_KEY")"
fi
if [ -z "$ENROLLMENT_KEY" ] && [ "$USE_NABLE_AGENT" -eq 0 ]; then
  stop_with_message 'No enrollment key was given. Pass --enrollment-key.' 2
fi
if [ -n "$ENROLLMENT_KEY" ] && ! printf '%s' "$ENROLLMENT_KEY" | grep -Eq '^[A-Za-z0-9_-]{8,200}$'; then
  stop_with_message 'That does not look like an enrollment key.' 2
fi
if [ -z "$ENROLLMENT_KEY" ]; then
  echo 'No enrollment key: ClearPath will ask the portal to recognize this computer by its N-able agent.'
  if [ ! -d '/Library/N-central Agent' ] && [ ! -d '/Applications/Mac_Agent.app' ] && [ ! -d '/Applications/N-agent.app' ]; then
    echo 'No N-able agent was found on this Mac, so ClearPath will ask for an enrollment key when it starts.'
  fi
fi

# --- The package ---

WORK="$(mktemp -d "${TMPDIR:-/tmp}/clearpath-install.XXXXXX")" || stop_with_message 'A temporary folder could not be made.' 3
cleanup() { rm -rf "$WORK"; }
trap cleanup EXIT

if [ -n "$SOURCE" ] && [ -d "$SOURCE" ]; then
  PACKAGE="$SOURCE"
else
  ARCHIVE="$SOURCE"
  if [ -z "$ARCHIVE" ]; then
    case "$(uname -m)" in
      arm64) NAME='ClearPath-mac-arm64.tar.gz' ;;
      x86_64) NAME='ClearPath-mac-x64.tar.gz' ;;
      *) stop_with_message "There is no ClearPath package for this kind of Mac ($(uname -m))." 3 ;;
    esac
    ARCHIVE="$WORK/$NAME"
    URL="${SERVER_URL%/}/downloads/$NAME"
    echo "Downloading $URL"
    curl --fail --silent --show-error --location --output "$ARCHIVE" "$URL" \
      || stop_with_message 'The ClearPath package could not be downloaded.' 3
  fi
  PACKAGE="$WORK/package"
  mkdir -p "$PACKAGE"
  tar -xzf "$ARCHIVE" -C "$PACKAGE" 2>/dev/null || stop_with_message 'The ClearPath package could not be opened.' 3
fi
[ -f "$PACKAGE/ClearPath.app/Contents/MacOS/ClearPath" ] || stop_with_message 'The package does not contain ClearPath.app.' 3

# --- Install ---

# In testing the configuration lives inside the app, so it is carried over the replacement.
KEPT_CONFIG=''
if [ "$TESTING" -eq 1 ] && [ -f "$CONFIG" ]; then
  KEPT_CONFIG="$WORK/kept-clearpath.json"
  cp "$CONFIG" "$KEPT_CONFIG"
fi

stop_installed
mkdir -p "$INSTALL_DIR"
rm -rf "$APP"
cp -R "$PACKAGE/ClearPath.app" "$APP" || stop_with_message 'ClearPath could not be copied into place.' 3
chmod 755 "$EXE"
[ -f "$APP/Contents/MacOS/createdump" ] && chmod 755 "$APP/Contents/MacOS/createdump"
# A package fetched through a browser is marked as downloaded, and macOS would refuse to open it.
xattr -dr com.apple.quarantine "$APP" 2>/dev/null
[ -n "$KEPT_CONFIG" ] && cp "$KEPT_CONFIG" "$CONFIG"

# The program writes its own configuration, so the menu and branding shipped in the package are kept.
mkdir -p "$CONFIG_DIR"
if [ -n "$ENROLLMENT_KEY" ]; then
  "$EXE" --set-enrollment-key "$ENROLLMENT_KEY" --server-url "$SERVER_URL" --out "$CONFIG"
else
  # Without a key only the portal's address is saved.
  "$EXE" --set-server-url "$SERVER_URL" --out "$CONFIG"
fi
SAVED=$?
[ "$SAVED" -eq 0 ] || stop_with_message "The enrollment key could not be saved (ClearPath exited with $SAVED)." 4

if [ "$TESTING" -eq 0 ]; then
  # Every user must be able to read the configuration; only root may change it.
  chown -R root:wheel "$APP" "$CONFIG_DIR"
  chmod 755 "$CONFIG_DIR"
  chmod 644 "$CONFIG"
fi

# A package that was built on Windows is not sealed as a whole. Seal it here, unless it already carries a signature
# that checks out (a Developer ID one must be left alone).
if ! codesign --verify --deep --strict "$APP" >/dev/null 2>&1; then
  codesign --force --deep --sign - "$APP" >/dev/null 2>&1 \
    || echo 'Note: the app could not be signed on this Mac. It is installed, but macOS may ask about it.' >&2
fi

if [ "$TESTING" -eq 0 ]; then
  # Starts ClearPath for each person as they sign in.
  cat > "$LAUNCH_AGENT" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key>
    <string>$LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$EXE</string>
    </array>
    <key>RunAtLoad</key>
    <true/>
    <key>LimitLoadToSessionType</key>
    <string>Aqua</string>
    <key>ProcessType</key>
    <string>Interactive</string>
</dict>
</plist>
PLIST
  chown root:wheel "$LAUNCH_AGENT"
  chmod 644 "$LAUNCH_AGENT"
fi

echo "ClearPath is installed in $APP"
if [ "$NO_LAUNCH" -eq 1 ]; then
  echo 'It starts for each person the next time they sign in.'
elif [ "$TESTING" -eq 1 ]; then
  open "$APP"
else
  USER_NOW="$(console_user)"
  if [ -n "$USER_NOW" ] && launchctl bootstrap "gui/$(id -u "$USER_NOW")" "$LAUNCH_AGENT" 2>/dev/null; then
    echo "It is running for $USER_NOW, and starts for each person as they sign in."
  else
    echo 'It starts for each person the next time they sign in.'
  fi
fi
exit 0
