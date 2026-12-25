#!/usr/bin/env bash
# Runs the Janus handler in janus/ in a real Janus session on an invisible screen: no sound, network, real controllers or real saves.
# The Steam libraries are read-only in it, but for the Steam runtime and Proton, which lock their own files at every start.
# Usage: PLAYERS=Ann,Bo [OPTIONS="key=value;..."] [SPARES=1] [STACKED=1] [PLAIN=1] janus-session.sh     after package.sh
# What BepInEx gets from its makers at the first start comes from $DEV/www. The harness is added (not with PLAIN=1), so tools/snippet.sh works with VRSS_BOX_DIR=$DEV/janus-box. Controllers are virtual ones made with
# Janus's own code (/dev/uinput). The desktop can see them too, so only their sticks are moved, and less than any dead zone; buttons come
# from the harness. In $DEV/janus-command: "stick PLAYER X", "join CONTROLLER [PROFILE]", "stop".
set -eu
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd); . "$HERE/env.sh"
unset WINEDLLOVERRIDES STEAM_COMPAT_CLIENT_INSTALL_PATH # the handler's business
export JANUS=${JANUS:-$HOME/.local/opt/janus} PLAYERS=${PLAYERS:-Ann,Bo} PYTHONDONTWRITEBYTECODE=1
STEAM=$(readlink -f "$HOME/.local/share/Steam"); LIBRARY=${LIBRARY:-$HOME/.local/share/Steam}
BOX=$DEV/janus-box; export COMMAND=$DEV/janus-command PRESSURE_VESSEL_FILESYSTEMS_RW=$BOX
rm -rf -- "$COMMAND" "$BOX"; mkdir -p "$BOX"
RUN=$(mktemp -d /tmp/vrss-janus.XXXXXX); chmod 700 "$RUN"
trap 'for p in ${PADS:-} ${PID:-}; do kill "$p" 2>/dev/null || true; done; rm -rf -- "$RUN"' EXIT; trap 'exit 143' TERM INT
H=$DEV/janus-home; mkdir -p "$H/.local/share/janus/mods/1604030" "$H/.config/janus/games"; ln -sfn "$STEAM" "$H/.local/share/Steam"
# Proton wants Steam's client library, but there is no running Steam to be found (no pipe, no pid).
mkdir -p "$H/.steam"; ln -sfn "$STEAM" "$H/.steam/steam"; ln -sfn "$STEAM" "$H/.steam/root"; ln -sfn "$STEAM/linux64" "$H/.steam/sdk64"; ln -sfn "$STEAM/linux32" "$H/.steam/sdk32"
# There is no network to download it.
PACK=BepInExPack_V_Rising-1.733.2; M=$H/.local/share/janus/mods/1604030
[ -d "$M/$PACK" ] || cp -r "$HOME/.local/share/janus/mods/1604030/$PACK" "$M/"
NAME=v-rising-split-screen; G=$H/.config/janus/games/$NAME; rm -rf -- "$G"; cp -r "$HERE/../janus/$NAME" "$G"; mkdir -p "$G/payload"
# There is no network to download the mod from: the handler takes the one "from last time", this build.
mkdir -p "$M/split-screen"; cp "$HERE/../SplitScreen/bin/SplitScreen.dll" "$M/split-screen/"; echo dev > "$M/split-screen/current.txt"
n=$(( $(echo "$PLAYERS" | tr , '\n' | wc -l) + ${SPARES:-0} ))
if [ -z "${PLAIN:-}" ]; then
cp "$HERE/../Harness/bin/SplitScreenHarness.dll" "$G/payload/"
cat >> "$G/handler.js" <<EOF
const ready = Game.onMirrorReady, play = Game.play;
Game.onMirrorReady = ctx => { ready(ctx); for (const d of ["", "/VRising_Server"]) if (Janus.exists(ctx.gameDir + d + "/BepInEx/plugins")) Janus.copy(Janus.payloadPath("SplitScreenHarness.dll"), ctx.gameDir + d + "/BepInEx/plugins/SplitScreenHarness.dll");
  for (const d of ["", "/VRising_Server"]) if (Janus.exists(ctx.gameDir + d + "/BepInEx/config")) Janus.iniSet(ctx.gameDir + d + "/BepInEx/config/BepInEx.cfg", "IL2CPP", "UnityBaseLibrariesSource", "http://127.0.0.1:18999/{VERSION}.zip");
  for (const d of ["", "/VRising_Server"]) if (Janus.exists(ctx.gameDir + d + "/BepInEx/config")) Janus.iniSet(ctx.gameDir + d + "/BepInEx/config/BepInEx.cfg", "Logging.Disk", "Enabled", "true"); };
Game.play = ctx => { play(ctx); if ("${LOG:-}") { ctx.env.PROTON_LOG = "1"; ctx.env.PROTON_LOG_DIR = "$BOX"; } if (ctx.instance === 1) ctx.env.VRSS_BOX = "Z:" + "$BOX".replace(/\//g, "\\\\"); Janus.writeFile("$BOX/args-" + ctx.instance + ".txt", ctx.gameArgs.join("\\n") + "\\n"); };
EOF
fi
python3 "$HERE/janus_pads.py" "$RUN/pads" "$n" & PADS=$!
for _ in $(seq 50); do [ -s "$RUN/pads" ] && break; sleep 0.1; done
export NODES=$(cat "$RUN/pads") RUN
export HOME=$H XDG_RUNTIME_DIR=$RUN XDG_CONFIG_HOME=$H/.config XDG_DATA_HOME=$H/.local/share XDG_CACHE_HOME=$H/.cache
unset DISPLAY WAYLAND_DISPLAY DBUS_SESSION_BUS_ADDRESS XAUTHORITY SESSION_MANAGER SteamClientLaunch
export PULSE_SERVER=unix:/nonexistent PIPEWIRE_REMOTE=/nonexistent ALSA_CONFIG_PATH=$DEV/silent-asound.conf
hide=(--tmpfs /dev/input --tmpfs /run/udev --perms 1777 --tmpfs /tmp --perms 1777 --dir /tmp/.X11-unix --bind "$RUN" "$RUN")
for x in $NODES; do hide+=(--dev-bind "${x#*=}" "${x#*=}"); done
for d in /dev/uinput /dev/hidraw*; do [ -e "$d" ] && hide+=(--dev-bind /dev/null "$d"); done
# A copy of the handler that comes with this Janus would win over the one being tested.
[ -d "$JANUS/handlers/$NAME" ] && hide+=(--bind "$G" "$JANUS/handlers/$NAME")
for d in "$STEAM" "$LIBRARY"; do hide+=(--ro-bind "$d" "$d"); for r in "$d"/steamapps/common/SteamLinuxRuntime* "$d"/steamapps/common/Proton*; do [ -d "$r" ] && hide+=(--bind "$r" "$r"); done; done
# Janus links a new profile's Windows folder to Steam's prefix of the game, and Proton touches that: writes go to a layer in memory.
C=$LIBRARY/steamapps/compatdata/1604030; [ -d "$C" ] && hide+=(--overlay-src "$C" --tmp-overlay "$C")
ulimit -c 0
"$HERE/no-internet.sh" bwrap --dev-bind / / --proc /proc --unshare-pid "${hide[@]}" --die-with-parent -- \
  bash -c 'python3 -I -m http.server -b 127.0.0.1 -d "$0" 18999 >/dev/null 2>&1 & exec "$@"' "$DEV/www" \
  dbus-run-session --config-file="$HERE/dbus-empty.conf" -- kwin_wayland --virtual --xwayland --no-lockscreen --no-global-shortcuts \
  --width 1920 --height 1080 --socket vrss-janus --exit-with-session "python3 $HERE/janus_session.py" &
PID=$!
wait "$PID"
