#!/usr/bin/env bash
# Builds the given projects and puts them into the dev copy, client and server. Usage: build.sh SplitScreen Harness
set -eu
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd); . "$HERE/env.sh"
for p in "$@"; do
  "$DOTNET_ROOT/dotnet" build "$HERE/../$p" -c Release -o "$HERE/../$p/bin" -v q --nologo -clp:NoSummary
  for g in game game/VRising_Server; do
    [ -d "$DEV/$g/BepInEx" ] || continue
    mkdir -p "$DEV/$g/BepInEx/plugins"
    cp "$HERE/../$p"/bin/SplitScreen*.dll "$DEV/$g/BepInEx/plugins/"
  done
done
