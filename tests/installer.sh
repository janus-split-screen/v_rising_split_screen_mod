#!/usr/bin/env bash
# Tests installer/install_linux.sh (Linux) against stand-ins for Steam and the game. Downloads the real BepInEx.
# Nothing outside a temporary folder is touched.
set -u
REPO_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
T=$(mktemp -d "${TMPDIR:-/tmp}/installer-test.XXXXXX"); T=$(cd "$T" && pwd -P); trap 'rm -rf -- "$T"' EXIT
conf() { sed -n "s/^$1=//p" "$REPO_DIR/installer/game.conf" | tr -d '\r'; }
APPID=$(conf APPID) FOLDER=$(conf FOLDER) EXE_WIN=$(conf EXE_WIN)
cp -R "$REPO_DIR/installer" "$T/pkg"; printf 'the mod' > "$T/pkg/SplitScreen.dll"
FAILED=0
check() { if eval "$2" >/dev/null 2>&1; then echo "  ok    $1"; else echo "  FAIL  $1"; FAILED=1; fi; }

make_game() { # name launch-options|none
  H="$T/$1"; ROOT="$H/.local/share/Steam"; LIB="$H/My Library"; G="$LIB/steamapps/common/$FOLDER"; S="$G/VRising_Server"
  V="$ROOT/userdata/111/config/localconfig.vdf"
  mkdir -p "$S" "$ROOT/steamapps" "${V%/*}"
  printf '"libraryfolders"\n{\n\t"0"\n\t{\n\t\t"path"\t\t"%s"\n\t}\n\t"1"\n\t{\n\t\t"path"\t\t"%s"\n\t}\n}\n' "$ROOT" "$LIB" > "$ROOT/steamapps/libraryfolders.vdf"
  printf '"AppState"\n{\n\t"appid"\t\t"%s"\n\t"installdir"\t\t"%s"\n}\n' "$APPID" "$FOLDER" > "$LIB/steamapps/appmanifest_$APPID.acf"
  : > "$G/$EXE_WIN"
  {
    printf '"UserLocalConfigStore"\n{\n\t"Software"\n\t{\n\t\t"Valve"\n\t\t{\n\t\t\t"Steam"\n\t\t\t{\n\t\t\t\t"apps"\n\t\t\t\t{\n'
    printf '\t\t\t\t\t"440"\n\t\t\t\t\t{\n\t\t\t\t\t\t"LaunchOptions"\t\t"-novid"\n\t\t\t\t\t}\n'
    [ "$2" = none ] || printf '\t\t\t\t\t"%s"\n\t\t\t\t\t{\n\t\t\t\t\t\t"LaunchOptions"\t\t"%s"\n\t\t\t\t\t}\n' "$APPID" "$2"
    printf '\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n'
  } > "$V"
}
# Nothing to download from: the copy of the mod beside the installer is used.
mkdir "$T/bin"
run() { HOME="$H" XDG_DATA_HOME= XDG_CONFIG_HOME= NO_STEAM_CHECK=1 MOD_URL="file://$T/nothing" bash "$T/pkg/install_linux.sh" --yes "$@"; }
option() { awk -v id="\"$APPID\"" 'index($0, id) { a=1 } a && /"LaunchOptions"/ { sub(/^[ \t]*"LaunchOptions"[ \t]*/, ""); print; exit }' "$V"; }
installed() { cmp -s "$G/BepInEx/plugins/SplitScreen.dll" "$T/pkg/SplitScreen.dll" && cmp -s "$S/BepInEx/plugins/SplitScreen.dll" "$T/pkg/SplitScreen.dll"; }

WINE='WINEDLLOVERRIDES=\"winhttp=n,b\"'
echo "== Linux"; make_game linux none
SAVES="$LIB/steamapps/compatdata/$APPID/pfx/drive_c/users/steamuser/AppData/LocalLow/Stunlock Studios/VRising/CloudSaves"
mkdir -p "$SAVES"; : > "$SAVES/a.save"
run; check "finds the game and installs into game and server" installed
check "loader in both" '[ -f "$G/winhttp.dll" ] && [ -f "$S/winhttp.dll" ] && [ -f "$G/BepInEx/core/BepInEx.Core.dll" ] && [ -d "$S/dotnet" ]'
check "server loads mods" 'grep -q "^ignore_disable_switch = true" "$S/doorstop_config.ini" && grep -q "^ignore_disable_switch = false" "$G/doorstop_config.ini"'
check "no console window" 'grep -A8 "^\[Logging.Console\]" "$G/BepInEx/config/BepInEx.cfg" | grep -q "^Enabled = false"'
check "saves backed up" '[ -f "$SAVES-before-split-screen/a.save" ]'
check "launch option" '[ "$(option)" = "\"$WINE %command%\"" ]'
check "other games untouched" 'grep -q -- "-novid" "$V"'
cp "$V" "$T/once.vdf"; run; check "a second run changes nothing" 'cmp -s "$V" "$T/once.vdf"'
run --uninstall; check "uninstall" '[ "$(option)" = "\"\"" ] && [ ! -e "$G/BepInEx" ] && [ ! -e "$S/BepInEx" ] && [ ! -e "$G/winhttp.dll" ] && [ ! -e "$S/dotnet" ] && [ -f "$G/$EXE_WIN" ]'

echo "== Own launch options"; make_game own 'PROTON_LOG=1 %command%'
run; check "kept beside ours" '[ "$(option)" = "\"$WINE PROTON_LOG=1 %command%\"" ]'
run --uninstall; check "back as before" '[ "$(option)" = "\"PROTON_LOG=1 %command%\"" ]'
make_game args '-popupwindow'; run; check "arguments only" '[ "$(option)" = "\"$WINE %command% -popupwindow\"" ]'

echo "== Started from a file manager: no terminal"; make_game files none
# No real terminal may open: the desktop is hidden, and every name the installer knows is a stand-in.
for n in xdg-terminal-exec konsole gnome-terminal ptyxis kgx xfce4-terminal mate-terminal lxterminal tilix kitty alacritty foot wezterm x-terminal-emulator xterm; do
  printf '#!/bin/sh\necho %s >> "%s"\nexit 1\n' "$n" "$T/terminal.log" > "$T/bin/$n"; chmod +x "$T/bin/$n"
done
printf '#!/bin/sh\nshift\necho opened >> "%s"\n"$@"\nexit 1\n' "$T/terminal.log" > "$T/bin/fake-terminal"; chmod +x "$T/bin/fake-terminal"
PATH="$T/bin:$PATH" HOME="$H" XDG_DATA_HOME= XDG_CONFIG_HOME= NO_STEAM_CHECK=1 DISPLAY=:none WAYLAND_DISPLAY= TERMINAL="$T/bin/fake-terminal" MOD_URL="file://$T/nothing" bash "$T/pkg/install_linux.sh" </dev/null >/dev/null 2>&1
check "opens one terminal, only one, and installs there" '[ "$(cat "$T/terminal.log")" = opened ] && installed'

echo "== BepInEx and another mod already there"; make_game other none
mkdir -p "$G/BepInEx/core" "$G/BepInEx/plugins"; : > "$G/BepInEx/core/BepInEx.Core.dll"; : > "$G/winhttp.dll"; : > "$G/BepInEx/plugins/Other.dll"
run; check "installs beside it" installed
run --uninstall; check "their BepInEx stays, ours in the server goes" '[ -f "$G/BepInEx/core/BepInEx.Core.dll" ] && [ -f "$G/BepInEx/plugins/Other.dll" ] && [ ! -e "$G/BepInEx/plugins/SplitScreen.dll" ] && [ ! -e "$S/BepInEx" ]'
[ $FAILED = 0 ] && echo "All passed." || echo "Something failed."
exit $FAILED
