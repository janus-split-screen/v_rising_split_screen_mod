#!/usr/bin/env bash
# Compiles a C# snippet (a file with a static Run()) against the game and the mod, and runs it in the running test game.
# Usage: snippet.sh client|server file.cs [timeout in seconds]
set -eu
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd); . "$HERE/env.sh"
OUT=$(mktemp -d "${VRSS_BOX_DIR:-$DEV}/snip.XXXXXX"); trap 'rm -rf -- "$OUT"' EXIT
G="$DEV/game"; [ "$1" = server ] && [ -d "$DEV/game/VRising_Server/BepInEx/interop" ] && G="$DEV/game/VRising_Server"
args=(-nologo -target:library -unsafe -langversion:latest -nostdlib -noconfig "-nowarn:CS0436,CS1701,CS1702,CS0162,CS0168,CS0219,CS8632" "-out:$OUT/s$RANDOM$RANDOM.dll")
for f in "$DEV"/game/dotnet/*.dll; do case "$f" in *.Native.dll) ;; */System*|*/mscorlib.dll|*/netstandard.dll|*/Microsoft.CSharp.dll) args+=("-r:$f");; esac; done
for f in "$G"/BepInEx/interop/*.dll "$DEV"/game/BepInEx/core/{BepInEx,0Harmony,Il2CppInterop}*.dll "$G"/BepInEx/plugins/*.dll; do args+=("-r:$f"); done
"$DOTNET_ROOT/dotnet" "$(ls -d "$DOTNET_ROOT"/sdk/*/Roslyn/bincore/csc.dll | tail -1)" "${args[@]}" "$2"
python3 -I "$HERE/send.py" "${VRSS_BOX_DIR:-$DEV/box}" "$1" "$(ls "$OUT"/*.dll)" "${3:-60}"
