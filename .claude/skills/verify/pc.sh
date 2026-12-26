#!/usr/bin/env bash
# Runs the real RemEx PC app on a private virtual screen with throwaway data. Usage is in SKILL.md.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
export REMEX_VERIFY="${REMEX_VERIFY:-/tmp/remex-verify}"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
# An Android SDK on the machine would make remex.core add its Android target, which needs a .NET workload.
unset ANDROID_HOME ANDROID_SDK_ROOT
v="$REMEX_VERIFY"
app="$repo/artifacts/bin/remex.agent/debug/Remex.Agent"

screen_env=(DISPLAY=:99 HOME="$v/home" XDG_RUNTIME_DIR="$v/run"
    DBUS_SESSION_BUS_ADDRESS="unix:path=$v/run/bus" PATH="$v/fake:$PATH")

on_screen() { env "${screen_env[@]}" "$@"; }

# launch <name> <command...>: keeps running after this script ends. `exec` keeps the recorded pid the real one.
launch() {
    local name="$1"; shift
    # From the test home, so anything the app writes relative to the current folder lands there.
    (cd "$v/home" && exec env "${screen_env[@]}" setsid "$@") >"$v/$name.log" 2>&1 </dev/null &
    echo $! >"$v/run/$name.pid"
}

stop_one() {
    [[ -f "$v/run/$1.pid" ]] || return 0
    local pid; pid="$(cat "$v/run/$1.pid")"
    # The app swallows SIGTERM (its web host stops waiting for it, the window stays), so don't wait long.
    # Two seconds is enough for settings to be saved.
    kill "$pid" 2>/dev/null || true
    for _ in $(seq 8); do kill -0 "$pid" 2>/dev/null || break; sleep 0.25; done
    # Then whatever it left behind in its own session, such as the accessibility bus.
    pkill -9 -s "$pid" 2>/dev/null || true
    rm -f "$v/run/$1.pid"
}

install() {
    local sudo=""; [[ $EUID -eq 0 ]] || sudo="sudo"
    $sudo apt-get update -qq
    $sudo env DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends \
        dotnet-sdk-10.0 xvfb x11-utils x11-xserver-utils imagemagick ffmpeg xdotool curl procps \
        libfontconfig1 libice6 libsm6 dbus at-spi2-core python3-gi gir1.2-atspi-2.0 >/dev/null
    build
}

build() {
    # -t:Rebuild because an incremental build can skip a broken .axaml and still say it succeeded.
    mkdir -p "$v"
    if ! { dotnet build "$repo/remex.agent/remex.agent.csproj" -c Debug -t:Rebuild -v quiet &&
           dotnet build "$here/phone.cs" -o "$v/phone" -v quiet; } >"$v/build.log" 2>&1; then
        grep -E 'error' "$v/build.log" | sort -u >&2
        echo "BUILD FAILED, full output in $v/build.log" >&2
        return 1
    fi
    echo "built: the app and the phone stand-in"
}

seed() {
    [[ -d "$v/home" ]] && return 0
    # .local/share must exist: without it the app writes its certificate into the current folder.
    mkdir -p "$v/home/.local/share/Remex" "$v/home/Downloads/Holiday" "$v/home/Documents" "$v/home/Pictures" "$v/home/Desktop"
    echo '{"hasCompletedTutorial":true}' >"$v/home/.local/share/Remex/dashboard_layout.json"
    printf 'line 1\nline 2\nline 3\n' >"$v/home/Downloads/notes.txt"
    head -c 3000000 /dev/zero >"$v/home/Downloads/big.bin"
    convert -size 640x480 gradient:orange-purple "$v/home/Downloads/Holiday/sunset.jpg"
    echo "seeded: test files in $v/home/Downloads"
}

# Power actions are written to power.log instead of happening. Anything else reaches the real tool.
fake_power_tools() {
    mkdir -p "$v/fake"
    for tool in shutdown systemctl loginctl; do
        cat >"$v/fake/$tool" <<EOF
#!/bin/sh
case "$tool \$*" in
    shutdown*|*poweroff*|*reboot*|*suspend*|*hibernate*|*lock-session*|*terminate-session*) echo "$tool \$*" >>"$v/power.log" ;;
    *) PATH="\${PATH#*:}" exec $tool "\$@" ;;
esac
EOF
        chmod +x "$v/fake/$tool"
    done
}

start() {
    # Always rebuilt, so a check can never run against the code from before the change.
    if [[ "${1:-}" == "--no-build" ]]; then shift; else build; fi
    stop
    seed
    fake_power_tools
    mkdir -p "$v/run"; chmod 700 "$v/run"
    if curl -ks -m 2 https://localhost:5005/ >/dev/null; then
        echo "Something else already listens on port 5005. Stop it first." >&2; exit 1
    fi

    rm -f "$v/run/bus"
    launch screen Xvfb :99 -screen 0 1440x900x24 -nolisten tcp
    launch dbus dbus-daemon --session --nofork --address="unix:path=$v/run/bus"
    for _ in $(seq 40); do [[ -S "$v/run/bus" ]] && DISPLAY=:99 xdpyinfo >/dev/null 2>&1 && break; sleep 0.25; done

    launch app "$app" "$@"
    for _ in $(seq 120); do
        if curl -ks -m 2 https://localhost:5005/ >/dev/null; then
            on_screen /usr/bin/python3 "$here/ui.py" ready
            echo "running: port 5005, log $v/app.log"
            return 0
        fi
        kill -0 "$(cat "$v/run/app.pid")" 2>/dev/null || break
        sleep 0.5
    done
    echo "The app did not start. Last lines of $v/app.log:" >&2; tail -20 "$v/app.log" >&2; exit 1
}

stop() { stop_one app; stop_one dbus; stop_one screen; }

# pair [pin]: pairs the phone stand-in with the PIN shown in the PC window, or with a wrong one you pass.
pair() {
    # The PC shows the PIN only while its pairing panel is open. The button is on Home and Settings.
    on_screen /usr/bin/python3 "$here/ui.py" press "Pair a phone" ||
        { echo "Open Home or Settings first, for example: start --no-build --view Settings" >&2; exit 1; }
    "$v/phone/phone" pair >"$v/pair.log" 2>&1 &
    local phone=$! pin="${1:-}"
    for _ in $(seq 60); do grep -q 'WAITING FOR PIN' "$v/pair.log" && break; kill -0 "$phone" 2>/dev/null || break; sleep 0.25; done
    if [[ -z "$pin" ]] && kill -0 "$phone" 2>/dev/null; then
        for _ in $(seq 20); do
            pin="$(on_screen /usr/bin/python3 "$here/ui.py" tree | grep -oE '^label: [0-9]{6}$' | grep -oE '[0-9]{6}' | head -1 || true)"
            [[ -n "$pin" ]] && break; sleep 0.5
        done
        [[ -n "$pin" ]] || { kill "$phone"; echo "The PC window never showed a PIN." >&2; exit 1; }
        echo "PIN on the PC window: $pin"
    fi
    echo "$pin" >"$v/pin"
    local rc=0; wait "$phone" || rc=$?
    cat "$v/pair.log"
    return $rc
}

case "${1:-}" in
    install|build|stop) "$1" ;;
    start) shift; start "$@" ;;
    reset) stop; rm -rf "$v/home" "$v/phone.txt" "$v/power.log"; echo "test data wiped" ;;
    shot)  on_screen import -window root "$2"; echo "saved $2" ;;
    ui)    shift; on_screen /usr/bin/python3 "$here/ui.py" "$@" ;;
    pair)  shift; pair "$@" ;;
    phone) shift; [[ -f "$v/run/app.pid" ]] || { echo "The app is not running. Run: pc.sh start" >&2; exit 1; }
           timeout 60 "$v/phone/phone" "$@" ;;
    log)   [[ -f "$v/app.log" ]] || { echo "The app has not been started." >&2; exit 1; }
           # The stand-in hangs up without a goodbye, which the app logs every time.
           grep -E '^(warn|fail|crit)' -A2 --no-group-separator "$v/app.log" | paste - - - |
               grep -v 'without completing the close handshake' | tr '\t' '\n' | grep -v '^info' || echo "no warnings or errors in the log" ;;
    *) echo "usage: pc.sh install | build | start [--no-build] [--view Name] | shot <png> | ui tree|press <name> | pair [pin] | phone ... | log | stop | reset" >&2; exit 2 ;;
esac
