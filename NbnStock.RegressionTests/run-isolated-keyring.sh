#!/usr/bin/bash
# Opt in with the path to a previously built regression DLL. Never reuse a desktop session.
set -euo pipefail
export PATH=/usr/bin:/bin
if [[ $# != 1 || ! -f "$1" || ${1##*/} != NbnStock.RegressionTests.dll ]]; then
    echo "Usage: bash run-isolated-keyring.sh /path/to/NbnStock.RegressionTests.dll" >&2
    exit 2
fi
for tool in dbus-daemon gnome-keyring-daemon secret-tool dotnet timeout; do
    test -x "/usr/bin/$tool" || { echo "Missing $tool" >&2; exit 2; }
done
umask 077
ulimit -c 0
root=$(mktemp -d /tmp/nbn-keyring-XXXXXXXX)
trap 'rm -rf -- "$root"; test ! -e "$root"' EXIT
mkdir "$root"/{run,data,config,tmp,cache}
env -i PATH=/usr/bin:/bin LANG=C.UTF-8 HOME="$root" XDG_RUNTIME_DIR="$root/run" \
    XDG_DATA_HOME="$root/data" XDG_CONFIG_HOME="$root/config" XDG_CACHE_HOME="$root/cache" \
    TMPDIR="$root/tmp" DOTNET_CLI_HOME="$root" DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DBUS_SESSION_BUS_ADDRESS="unix:path=$root/run/private-bus" \
    /usr/bin/bash -eu -c '
function cleanup() {
    for pid in "${keyring:-}" "${bus:-}"; do
        [[ -n "$pid" ]] || continue
        kill "$pid" 2>/dev/null || true
        wait "$pid" || true
        if kill -0 "$pid" 2>/dev/null; then exit 1; fi
    done
}
trap cleanup EXIT
dbus-daemon --session --nofork --address="$DBUS_SESSION_BUS_ADDRESS" >"$HOME/dbus.log" 2>&1 &
bus=$!
for i in {1..100}; do [[ -S "$XDG_RUNTIME_DIR/private-bus" ]] && break; sleep .05; done
test -S "$XDG_RUNTIME_DIR/private-bus"
gnome-keyring-daemon --foreground --unlock --components=secrets --control-directory="$XDG_RUNTIME_DIR/keyring" \
    < <(printf %s synthetic-fixture) >"$HOME/keyring.log" 2>&1 &
keyring=$!
for i in {1..100}; do [[ -f "$XDG_DATA_HOME/keyrings/login.keyring" ]] && break; sleep .05; done
test -f "$XDG_DATA_HOME/keyrings/login.keyring"
kill -0 "$bus" "$keyring"
export GNOME_KEYRING_CONTROL="$XDG_RUNTIME_DIR/keyring"
timeout -k 5 90 dotnet "$1" --isolated-keyring
' isolated "$1"
rm -rf -- "$root"
test ! -e "$root"
trap - EXIT
echo "PASS Private bus and keyring stopped, temporary home removed"
