#!/usr/bin/env bash
# Builds the mod and makes what a release consists of, in dist/: the mod itself, the installer for Linux and Windows
# (with a copy of the mod, for when it can't be downloaded) and the Janus handler. No game files in any of them.
set -eu
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd); . "$HERE/env.sh"
cd "$HERE/.."
"$HERE/build.sh" SplitScreen
rm -rf -- dist; T=dist/v-rising-split-screen; mkdir -p "$T"
cp installer/* SplitScreen/bin/SplitScreen.dll README.md "$T/"
cp SplitScreen/bin/SplitScreen.dll dist/
(cd dist && zip -qrX v-rising-split-screen-installer.zip v-rising-split-screen)
(cd janus && zip -qrX ../dist/v-rising-split-screen-janus.zip v-rising-split-screen)
rm -rf -- "$T"
ls -l dist
