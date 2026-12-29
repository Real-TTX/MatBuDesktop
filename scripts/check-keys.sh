#!/bin/bash
# Where the recovery keys lie on Linux: in the keyring of the desktop, or in a file that is in no backup. Needs dbus, libsecret and gnome-keyring, so it is for the CI.
#
#   scripts/check-keys.sh <matbu>
set -euo pipefail

cli="$(realpath "$1")"
if [ -z "${CHECK_INSIDE:-}" ]; then
  exec env CHECK_INSIDE=1 dbus-run-session -- bash "$0" "$cli"
fi

unset MATBU_DATA_DIR XDG_DATA_HOME XDG_CONFIG_HOME XDG_CACHE_HOME DISPLAY
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -m 700 "$work"/{run,mit,ohne}
mkdir "$work"/{a,b,c}
export XDG_RUNTIME_DIR="$work/run"
failed=0
problem() { echo "::error::$1"; failed=1; }

# A new user whose keyring is open.
export HOME="$work/mit"
echo "hallo" > "$HOME/brief.txt"
printf 'geheim' | gnome-keyring-daemon --unlock --components=secrets > /dev/null
echo 'yes' | "$cli" add --encrypt "$work/a" "$HOME" > /dev/null || problem 'The first key could not be put into the keyring.'
[ -z "$(find "$HOME/.local/share/Thix/secrets" -type f 2> /dev/null)" ] || problem 'The key lies in a file although there is a keyring.'
[ "$failed" = 1 ] || "$cli" backup 1 || problem 'The key in the keyring is not found again.'

# Without a keyring, and with a second target that everybody may read.
export HOME="$work/ohne"
unset DBUS_SESSION_BUS_ADDRESS
echo 'yes' | "$cli" add --encrypt "$work/b" "$HOME" > /dev/null
[ -n "$(find "$HOME/.local/share/Thix/secrets" -type f)" ] || problem 'The key lies in no file: this checks nothing.'
"$cli" add "$work/c" "$HOME"
"$cli" backup 2
"$cli" restore 2 "$("$cli" versions 2 | awk '/^  / { id = $1 } END { print id }')" "$work/back"
[ -n "$(find "$work/back" -name settings.json)" ] || problem 'The home folder did not come back.'
[ -z "$(find "$work/back" -path '*/Thix/secrets*')" ] || problem 'The backup that everybody may read holds the key of the other one.'

[ "$failed" = 0 ] || exit 1
echo 'ok  the keys lie in the keyring, or in a file that is in no backup'
