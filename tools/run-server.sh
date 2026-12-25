#!/usr/bin/env bash
# Runs only the server of the dev copy, without a window or a network. The first start makes the interop assemblies (about 5 GB of memory for a minute).
set -eu
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd); . "$HERE/env.sh"
export DEV VRSS_BOX="Z:${DEV//\//\\}\\box" STEAM_COMPAT_DATA_PATH=$DEV/compat-server HOME=$DEV/home
mkdir -p "$STEAM_COMPAT_DATA_PATH" "$DEV/box"; cd "$DEV/game/VRising_Server"; ulimit -c 0
REAL=${VR_REAL:-$HOME/.local/share/Steam/steamapps/common/VRising}
exec "$HERE/no-internet.sh" bwrap --dev-bind / / --proc /proc --unshare-pid --ro-bind "$REAL" "$REAL" --die-with-parent -- \
  bash -c 'python3 -I -m http.server -b 127.0.0.1 -d "$DEV/www" 18999 >/dev/null 2>&1 & exec "$@"' sh "$PROTON" run ./VRisingServer.exe -batchmode -nographics -persistentDataPath 'C:\save' -serverName test -saveName test -logFile 'C:\server.log' "$@"
