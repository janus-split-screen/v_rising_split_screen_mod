#!/usr/bin/env bash
# Installs the Split Screen mod on Linux (also Steam Deck), where V Rising runs through Proton: finds the game, puts
# BepInEx and the newest version of the mod into the game and into its server, and sets the Steam launch options.
# Run it again to update. The game's details are in game.conf.
set -u

usage() {
  cat <<EOF
Usage: bash install_linux.sh [options]
  --game-dir DIR     the game's folder, if it isn't found by itself
  --uninstall        take the mod out again
  --from FILE        install this SplitScreen.dll instead of downloading the newest one
  --no-launch-options   don't touch Steam's settings
  --yes              don't ask anything
EOF
}

HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
conf() { sed -n "s/^$1=//p" "$HERE/game.conf" | tr -d '\r' | head -n 1; }
NAME=$(conf NAME) REPO=$(conf REPO) APPID=$(conf APPID) FOLDER=$(conf FOLDER) EXE_WIN=$(conf EXE_WIN)
[ -n "$NAME" ] && [ -n "$APPID" ] || { echo "game.conf is missing beside install_linux.sh. Unpack the whole installer first."; exit 1; }

BEPINEX=1.733.2
BEPINEX_URL=${BEPINEX_URL:-https://thunderstore.io/package/download/BepInEx/BepInExPack_V_Rising/$BEPINEX/}
BEPINEX_SHA=eabfb53d80bed427ddbd1ecf8af4dcd6e82e152809d44ab3218d0a09984f491c
MOD_URL=${MOD_URL:-https://github.com/$REPO/releases/latest/download/SplitScreen.dll}
MARK=BepInEx/.installed-by-splitscreen
SERVER=VRising_Server

GAME_DIR= UNINSTALL= FROM= OPTIONS=yes ASK=yes IN_TERMINAL=
ARGS=("$@")
while [ $# -gt 0 ]; do
  case $1 in
    --game-dir) GAME_DIR=${2:?--game-dir needs a folder}; shift ;;
    --uninstall) UNINSTALL=yes ;;
    --from) FROM=${2:?--from needs a file}; shift ;;
    --no-launch-options) OPTIONS= ;;
    --yes) ASK= ;;
    --in-terminal) IN_TERMINAL=yes ;; # set by the script itself, below
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option $1"; usage; exit 1 ;;
  esac
  shift
done


say() { printf '%s\n' "$*"; }
die() { printf '\n%s\n' "$*" >&2; exit 1; }

TMP=$(mktemp -d "${TMPDIR:-/tmp}/splitscreen.XXXXXX") || die "Can't make a temporary folder."
trap 'rm -rf -- "$TMP"' EXIT

# Started from a file manager there is no terminal: nothing would be seen and nothing could be asked. Open one.
popup() {
  if command -v kdialog >/dev/null 2>&1; then kdialog --title "Split Screen installer" --msgbox "$1"
  elif command -v zenity >/dev/null 2>&1; then zenity --info --no-wrap --title "Split Screen installer" --text "$1"
  elif command -v xmessage >/dev/null 2>&1; then xmessage "$1"
  elif command -v notify-send >/dev/null 2>&1; then notify-send "Split Screen installer" "$1"
  fi 2>/dev/null
}
open_terminal() {
  local term run started="$TMP/started"
  run=(bash -c ': 2>/dev/null > "$0"; bash "$@"; echo; read -r -p "Press Enter to close this window." _; exit 0' "$started" "$HERE/install_linux.sh" --in-terminal ${ARGS[@]+"${ARGS[@]}"})
  for term in "${TERMINAL:-}" xdg-terminal-exec konsole gnome-terminal ptyxis kgx xfce4-terminal mate-terminal lxterminal tilix kitty alacritty foot wezterm x-terminal-emulator xterm; do
    [ -n "$term" ] && command -v "$term" >/dev/null 2>&1 || continue
    case ${term##*/} in
      xdg-terminal-exec|kitty|foot) "$term" "${run[@]}" ;;
      gnome-terminal|ptyxis) "$term" -- "${run[@]}" ;;
      xfce4-terminal|mate-terminal) "$term" -x "${run[@]}" ;;
      wezterm) "$term" start -- "${run[@]}" ;;
      lxterminal) "$term" -e "$(printf '%q ' "${run[@]}")" ;;
      *) "$term" -e "${run[@]}" ;;
    esac && return 0
    # Whatever it says on closing: once the script has run in it, no other terminal is opened.
    [ ! -e "$started" ] || return 0
  done
  return 1
}
if [ -n "$ASK" ] && [ -z "$IN_TERMINAL" ] && [ ! -t 0 ] && [ ! -t 1 ] && [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then
  open_terminal && exit 0
  popup "No terminal program was found. Open a terminal in this folder and run:  bash install_linux.sh"
  exit 1
fi
[ -t 0 ] || ASK=

# ---- finding the game --------------------------------------------------------------------

is_game() { [ -f "$1/$EXE_WIN" ] && [ -d "$1/$SERVER" ]; }

steam_roots() {
  printf '%s\n' "$HOME/.steam/steam" "$HOME/.steam/root" "${XDG_DATA_HOME:-$HOME/.local/share}/Steam" \
    "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam" "$HOME/.var/app/com.valvesoftware.Steam/data/Steam" \
    "$HOME/snap/steam/common/.local/share/Steam"
}

real() { (cd "$1" 2>/dev/null && pwd -P); }

# Every Steam installation, once.
steams() { steam_roots | while IFS= read -r r; do [ -d "$r/steamapps" ] && real "$r"; done | awk '!seen[$0]++'; }

# Every library of them.
libraries() {
  steams | while IFS= read -r root; do
    printf '%s\n' "$root"
    [ -f "$root/steamapps/libraryfolders.vdf" ] &&
      sed -n 's/^[[:space:]]*"path"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$root/steamapps/libraryfolders.vdf" | sed 's/\\\\/\\/g'
  done | while IFS= read -r l; do real "$l"; done | awk '!seen[$0]++'
}

find_games() {
  libraries | while IFS= read -r lib; do
    m="$lib/steamapps/appmanifest_$APPID.acf"
    [ -f "$m" ] || continue
    dir=$(sed -n 's/^[[:space:]]*"installdir"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$m" | head -n 1)
    printf '%s\n' "$lib/steamapps/common/${dir:-$FOLDER}"
  done | while IFS= read -r d; do
    is_game "$d" && real "$d"
  done | awk '!seen[$0]++'
}

# The Steam library a game folder belongs to, or nothing.
library_of() {
  case $1 in */steamapps/common/*) printf '%s\n' "${1%/steamapps/common/*}" ;; esac
}

# ---- downloading -------------------------------------------------------------------------

get() { # url file
  if command -v curl >/dev/null 2>&1; then curl -fsSL --retry 3 --connect-timeout 20 -o "$2" "$1"
  elif command -v wget >/dev/null 2>&1; then wget -q -O "$2" "$1"
  else die "Neither curl nor wget is installed."; fi
}

sha256() { sha256sum "$1" | cut -d' ' -f1; }

unpack() { # zip folder
  if command -v unzip >/dev/null 2>&1; then unzip -oq "$1" -d "$2"
  elif command -v python3 >/dev/null 2>&1; then python3 -I -m zipfile -e "$1" "$2"
  elif command -v bsdtar >/dev/null 2>&1; then bsdtar -xf "$1" -C "$2"
  else die "Please install unzip."; fi
}

# The newest release; if that can't be had, the copy that came with this installer.
fetch_mod() {
  MOD="$TMP/SplitScreen.dll"
  if [ -n "$FROM" ]; then
    cp "$FROM" "$MOD" || die "Can't read $FROM"
    return
  fi
  say "Looking for the newest version of the mod..."
  if get "$MOD_URL" "$MOD" 2>/dev/null && [ -s "$MOD" ]; then say "Downloaded it."; return; fi
  if [ -f "$HERE/SplitScreen.dll" ]; then
    cp "$HERE/SplitScreen.dll" "$MOD"
    say "It can't be downloaded right now. Using the version that came with this installer."
    return
  fi
  die "The mod can't be downloaded. Check the internet connection, or download SplitScreen.dll yourself and run: bash install_linux.sh --from SplitScreen.dll"
}

# What the pack puts beside the game. Which of these were not there before is noted, to be removed again later.
PACK_FILES="BepInEx dotnet winhttp.dll doorstop_config.ini .doorstop_version changelog.txt"

get_pack() {
  PACK="$TMP/pack/BepInExPack_V_Rising"
  [ ! -d "$PACK" ] || return 0
  say "Downloading BepInExPack V Rising $BEPINEX (the mod loader)..."
  local zip="$TMP/bepinex.zip"
  get "$BEPINEX_URL" "$zip" || die "BepInEx can't be downloaded. Check the internet connection."
  [ "$(sha256 "$zip")" = "$BEPINEX_SHA" ] || die "The BepInEx download is damaged (wrong checksum). Run the installer again."
  mkdir -p "$TMP/pack" && unpack "$zip" "$TMP/pack" || die "BepInEx can't be unpacked."
}

# Sets "key = value" in an ini file that has the key already.
set_ini() { # file section key value
  [ -f "$1" ] || return 0
  awk -v section="[$2]" -v key="$3" -v value="$4" '
    /^\[/ { line=$0; sub(/\r$/, "", line); inside = line == section }
    inside && $1 == key && $2 == "=" { print key " = " value (/\r$/ ? "\r" : ""); next }
    { print }' "$1" > "$TMP/ini" && cat "$TMP/ini" > "$1"
}

install_bepinex() { # folder
  [ ! -f "$1/BepInEx/core/BepInEx.dll" ] || die "BepInEx 5 is installed in $1. This mod needs BepInEx 6: remove BepInEx 5 first."
  if [ -f "$1/BepInEx/core/BepInEx.Core.dll" ] && [ -f "$1/winhttp.dll" ]; then say "BepInEx is there already in $1."; return; fi
  get_pack
  local new= f
  for f in $PACK_FILES; do [ -e "$1/$f" ] || new="$new $f"; done
  cp -R "$PACK/." "$1/" || die "Can't write to $1"
  case " $new " in *" BepInEx "*)
    printf '%s\n' $new > "$1/$MARK"
    # The pack opens a second window with its log.
    set_ini "$1/BepInEx/config/BepInEx.cfg" Logging.Console Enabled false ;;
  esac
}

backup_saves() { # folder
  local lib d
  lib=$(library_of "$1")
  [ -n "$lib" ] || return 0
  d="$lib/steamapps/compatdata/$APPID/pfx/drive_c/users/steamuser/AppData/LocalLow/Stunlock Studios/VRising/CloudSaves"
  [ -d "$d" ] || return 0
  [ -e "$d-before-split-screen" ] && return 0
  cp -R "$d" "$d-before-split-screen" && say "Your saves are backed up in: $d-before-split-screen"
}

# ---- Steam's launch options --------------------------------------------------------------

steam_running() {
  [ -n "${NO_STEAM_CHECK:-}" ] && return 1
  if [ "$OS" = Darwin ]; then pgrep -x steam_osx >/dev/null 2>&1; else pgrep -x steam >/dev/null 2>&1; fi
}

# Reads a localconfig.vdf and writes it with the game's LaunchOptions changed. MODE: set or remove.
# The new value is worked out from the old one, so that options people have set themselves stay.
edit_vdf() {
  awk '
    function unesc(s,   o,i,c) { o=""; for (i=1;i<=length(s);i++) { c=substr(s,i,1); if (c=="\\" && i<length(s)) { i++; c=substr(s,i,1) } o=o c } return o }
    function esc(s,   o,i,c) { o=""; for (i=1;i<=length(s);i++) { c=substr(s,i,1); if (c=="\\" || c=="\"") o=o "\\"; o=o c } return o }
    function swap(s,from,to,   p) { p=index(s,from); return p ? substr(s,1,p-1) to substr(s,p+length(from)) : s }
    function value(old,   mine,kind,r) {
      mine=ENVIRON["SS_PART"]
      if (ENVIRON["SS_MODE"]=="remove") {
        r=swap(swap(old, mine " ", ""), mine, "")
        gsub(/^ +| +$/, "", r); if (r=="%command%") r=""
        return r
      }
      if (index(old, "winhttp=n")) return old
      if (old=="") return mine " %command%"
      if (index(old,"%command%")) return mine " " old
      return mine " %command% " old
    }
    function tabs(n,   s) { s=""; while (n-- > 0) s=s "\t"; return s }
    function line(v) { return tabs(depth) "\"LaunchOptions\"\t\t\"" esc(v) "\"" }
    function block(   n) { n=tabs(depth); print n "\"" ENVIRON["SS_APPID"] "\""; print n "{"; depth++; print line(value("")); depth--; print n "}" }
    BEGIN { depth=0; steam="userlocalconfigstore/software/valve/steam"; apps=steam "/apps"; app=apps "/" ENVIRON["SS_APPID"] }
    {
      raw=$0; t=$0; sub(/\r$/,"",t); gsub(/^[ \t]+|[ \t]+$/,"",t)
      if (t=="{") { depth++; path[depth]=(depth>1 ? path[depth-1] "/" : "") tolower(key); print raw; next }
      if (t=="}") {
        here=path[depth]
        if (here==app && !done) { print line(value("")); done=1 }
        if (here==apps && !done && ENVIRON["SS_MODE"]!="remove") { block(); done=1 }
        if (here==steam && !done && ENVIRON["SS_MODE"]!="remove") { print tabs(depth) "\"apps\""; print tabs(depth) "{"; depth++; block(); depth--; print tabs(depth) "}"; done=1 }
        depth--; print raw; next
      }
      if (t ~ /^"([^"\\]|\\.)*"$/) { key=substr(t,2,length(t)-2); print raw; next }
      if (depth>0 && path[depth]==app && match(t, /^"[Ll]aunch[Oo]ptions"[ \t]+"/)) {
        old=substr(t, RLENGTH+1, length(t)-RLENGTH-1)
        print line(value(unesc(old))); done=1; next
      }
      print raw
    }
    END { if (!done && ENVIRON["SS_MODE"]!="remove") exit 3 }
  ' "$1"
}

# The part of the launch options that loads the mod.
PART='WINEDLLOVERRIDES="winhttp=n,b"'

by_hand() {
  say ""
  say "Set it yourself: in Steam, right click $NAME, Properties, and put this in Launch Options:"
  say ""
  say "    $PART %command%"
}

launch_options() { # folder set|remove
  local lib file found= out
  lib=$(library_of "$1")
  [ -n "$lib" ] || return 0
  if [ -z "$OPTIONS" ]; then [ "$2" = set ] && by_hand; return; fi
  while steam_running; do
    if [ -z "$ASK" ]; then
      say "Steam is running, which would undo changes to its settings."
      [ "$2" = set ] && { by_hand; say "Or close Steam and run the installer again."; FAILED=yes; }
      return
    fi
    say ""
    say "Please close Steam completely (Steam menu, Exit), then press Enter. Type s and Enter to skip."
    read -r answer || answer=s
    [ "$answer" = s ] && { [ "$2" = set ] && by_hand; return; }
    sleep 2
  done
  while IFS= read -r file; do
    [ -f "$file" ] || continue
    out="$TMP/localconfig.vdf"
    if SS_APPID=$APPID SS_PART=$PART SS_MODE=$2 edit_vdf "$file" > "$out"; then
      found=yes
      cmp -s "$out" "$file" && continue
      cp "$file" "$file.before-split-screen"
      cat "$out" > "$file" || die "Can't write $file"
    fi
  done <<EOF
$(steams | while IFS= read -r r; do for f in "$r"/userdata/*/config/localconfig.vdf; do printf '%s\n' "$f"; done; done)
EOF
  if [ "$2" = set ]; then
    if [ -n "$found" ]; then say "Steam's launch options are set."; else by_hand; FAILED=yes; fi
  fi
}

# ---- install and uninstall ---------------------------------------------------------------

install_into() { # folder
  say ""
  say "== $1"
  [ -w "$1" ] && [ -w "$1/$SERVER" ] || die "You can't write to $1"
  backup_saves "$1"
  local dir
  for dir in "$1" "$1/$SERVER"; do
    install_bepinex "$dir"
    mkdir -p "$dir/BepInEx/plugins" && cp "$MOD" "$dir/BepInEx/plugins/SplitScreen.dll" || die "Can't write to $dir. Is the game still running?"
  done
  # The game tells the programs it starts not to load mods. Its server shall.
  set_ini "$1/$SERVER/doorstop_config.ini" General ignore_disable_switch true
  say "The mod is installed."
  launch_options "$1" set
}

uninstall_from() { # folder
  local dir f others
  say ""
  say "== $1"
  for dir in "$1/$SERVER" "$1"; do
    rm -f "$dir/BepInEx/plugins/SplitScreen.dll" || die "Can't remove the mod. Is the game still running?"
    others=$(find "$dir/BepInEx/plugins" -name '*.dll' 2>/dev/null | head -n 1)
    if [ -f "$dir/$MARK" ] && [ -z "$others" ]; then
      [ "$dir" != "$1" ] || launch_options "$1" remove
      # Only names the pack has are removed, whatever the note says.
      local made=" $(tr '\r\n' '  ' < "$dir/$MARK") "
      for f in $PACK_FILES; do case $made in *" $f "*) rm -rf -- "${dir:?}/$f" ;; esac; done
      say "Removed the mod and BepInEx from $dir."
    else
      say "Removed the mod from $dir. BepInEx stays: it was there before, or other mods use it."
    fi
  done
}

FAILED=
say "Split Screen for $NAME"
if [ -n "$GAME_DIR" ]; then
  GAMES=$(real "$GAME_DIR")
  [ -n "$GAMES" ] && is_game "$GAMES" || die "$NAME is not in $GAME_DIR"
else
  GAMES=$(find_games)
  if [ -z "$GAMES" ] && [ -n "$ASK" ]; then
    say "$NAME wasn't found. Drag the game's folder into this window (in Steam: Manage, Browse local files) and press Enter:"
    read -r typed || typed=
    typed=${typed%% }
    typed=${typed#\'}; typed=${typed%\'}
    typed=$(printf '%s' "$typed" | sed 's/\\\(.\)/\1/g')
    GAMES=$(real "$typed")
    [ -n "$GAMES" ] && is_game "$GAMES" || die "$NAME is not in that folder."
  fi
  [ -n "$GAMES" ] || die "$NAME wasn't found. Run again with --game-dir followed by the game's folder."
fi

[ -n "$UNINSTALL" ] || fetch_mod
# Not a pipe: the loop may ask questions.
while IFS= read -r game <&3; do
  if [ -n "$UNINSTALL" ]; then uninstall_from "$game"; else install_into "$game"; fi
done 3<<EOF
$GAMES
EOF

say ""
if [ -n "$UNINSTALL" ]; then say "Done."
elif [ -n "$FAILED" ]; then say "Almost done: see the step above."; exit 2
else say "Done. Start the game from Steam as usual; then Play, Private Game. Another player presses Start on their controller to join."; fi
