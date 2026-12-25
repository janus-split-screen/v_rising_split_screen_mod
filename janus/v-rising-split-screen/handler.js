// V Rising, all in one game - Unity 2022.3 (IL2CPP), Windows build under Proton. Split-screen co-op comes from
// the Split Screen mod, which is downloaded from its repository (newest release): up to 4 players in ONE game
// (Game.localMultiplayer), which gets every player's controller. One shared view that splits when the players
// are far apart. Nothing online: the game's "Private Game" starts the server that comes with it.
//
// - BepInEx (the pinned Thunderstore pack, sha256-checked) goes into the per-session mirror, for the game AND
//   for the server it starts: the mod runs in both. The Steam install is never written.
// - Player 1's profile has the worlds. Everybody's character goes by their profile's Steam ID.
// - Goldberg: the game starts without Steam, so nothing here can reach the real achievements or the Steam Cloud.
// - Janus tells the mod who plays with --ss-* arguments, and who joins later in splitscreen-launch.txt.
// - The mod's options changed in the game are kept in player 1's profile (keepOptions): the mirror is rebuilt
//   at every launch.
// - Steam Input mode has no reliable order of the controllers, so it is off.
Game.appid = 1604030;
Game.minimumJanusVersion = "1.0.4";
Game.name = "V Rising";
Game.exeName = "VRising.exe";
Game.maxPlayers = 4;
Game.localMultiplayer = true;
Game.localJoin = true;             // Start on another controller joins the running game
Game.lateJoin = false;             // older Janus: a late joiner would get a game of their own
Game.isolation = "full";
Game.borderless = false;
Game.steamInput = false;
Game.goldberg = true;              // a Steam identity per player, and the mirror
Game.goldbergDisableLan = true;
Game.hostPlayer = 1;
Game.hostNote = "The world is saved in this profile";

// --- The mod: the newest release of its repository -------------------------------
// Looked up at every launch and kept in ~/.local/share/janus/mods/; offline, the one from last time is used.
const REPO = "janus-split-screen/v_rising_split_screen_mod";
const modsDir = ctx => ctx.profilesDir.replace(/\/profiles\/?$/, "") + `/mods/${ctx.appid}`;

// The newest release: {tag, to(path): downloads its SplitScreen.dll}.
function newest() {
  const r = Janus.fetchJson(`https://api.github.com/repos/${REPO}/releases/latest`, {timeout: 10});
  const a = r.assets.find(a => a.name === "SplitScreen.dll");
  const opts = {label: "Split Screen " + r.tag_name}, sha = (a.digest || "").replace(/^sha256:/, "");
  if (sha) opts.sha256 = sha;
  return {tag: r.tag_name, to: p => Janus.download(a.browser_download_url, p, opts)};
}

// Path of the newest SplitScreen.dll there is.
function fetchMod(ctx) {
  const dir = `${modsDir(ctx)}/split-screen`, current = `${dir}/current.txt`, dll = `${dir}/SplitScreen.dll`;
  const have = Janus.exists(current) && Janus.exists(dll) ? Janus.readFile(current).trim() : "";
  try {
    const r = newest();
    if (r.tag !== have) {
      const tmp = `${dir}/download.dll`;
      Janus.mkdir(dir);
      r.to(tmp);
      Janus.copy(tmp, dll);
      Janus.remove(tmp);
      Janus.writeFile(current, r.tag + "\n");
      Janus.log(`Split Screen ${r.tag} downloaded`);
    }
  } catch (e) {
    if (!have)
      throw new Error(`The Split Screen mod couldn't be downloaded from github.com/${REPO}: ${e.message} ` +
                  "Check the internet connection.");
    Janus.warn(`Couldn't look for a newer Split Screen mod; using ${have}.`);
  }
  return dll;
}

Janus.addOption("opening", {
  label: "Start with",
  description: "Last world: in after a few seconds, B to choose another (a new one if there is none). " +
               "Main menu: with the list of worlds open for player 1.",
  type: "choice", choices: ["Last world", "Main menu", "New world"], default: "Last world"});
const AS_SET = "As set in the game";
Janus.addOption("views", {
  label: "Views",
  description: "Merge when close: one view while everybody is near. " + AS_SET + ": what you chose in the mod's own " +
               "menu (Start + Select; at first: merge).",
  type: "choice", choices: [AS_SET, "Merge when close", "Always split"], default: AS_SET});
Janus.addOption("helper", {
  label: "Travel and revive menu",
  description: "Start + Select: go to another player, bring everybody here, revive. Off: only getting unstuck and the options.",
  type: "choice", choices: [AS_SET, "On", "Off"], default: AS_SET});
Janus.addOption("graphics", {
  label: "Graphics",
  description: "\"auto\" = low when this PC's memory is short, else what " +
               "each player set in the game. \"low\"/\"medium\" = always that (it replaces the " +
               "player's own graphics settings). " +
               "\"keep\" = the game's own settings.",
  type: "choice", choices: ["auto", "low", "medium", "keep"], default: "auto"});
Janus.addOption("tutorials", {
  label: "Tutorial hints",
  description: "The game's hints for new players. Off = no hint pop-ups.",
  type: "bool", default: true});

const FIRST = !Janus.exists("~/.local/share/janus/mods/1604030");
Game.launchMessage = (FIRST ? "First start: Janus downloads a mod loader (33 MB) and prepares the game. The " +
  "screen stays black for a few minutes.\n\n" : "") +
  "The others join by themselves once the world has loaded. New vampires wake up together in the crypt: " +
  "Player 1 goes through the first steps.\n\n" +
  "Press Start and Select together (don't hold them): go to another player, revive, options.\n\n" +
  "To stop, player 1 chooses System -> Save & Exit.\n\n" +
  "Beta: this mod is AI written. It has been tested thoroughly, but V Rising is a big game and there may still " +
  `be some issues. Please report them at https://github.com/${REPO}/issues`;

const BEPINEX = {
  url: "https://thunderstore.io/package/download/BepInEx/BepInExPack_V_Rising/1.733.2/",
  sha256: "eabfb53d80bed427ddbd1ecf8af4dcd6e82e152809d44ab3218d0a09984f491c",
  label: "BepInExPack V Rising 1.733.2",
  dir: "BepInExPack_V_Rising-1.733.2",
};
function fetchBepInEx(ctx) {
  const dir = `${modsDir(ctx)}/${BEPINEX.dir}`;
  if (Janus.exists(`${dir}/.complete`)) return dir;
  if (Janus.exists(dir)) Janus.remove(dir);
  const zip = Janus.download(BEPINEX.url, `${dir}.zip`, {sha256: BEPINEX.sha256, label: BEPINEX.label});
  Janus.extract(zip, dir);
  Janus.remove(zip);
  Janus.writeFile(`${dir}/.complete`, BEPINEX.url + "\n");
  return dir;
}

// --- BepInEx's interop assemblies ------------------------------------------
// BepInEx turns the game's IL2CPP code into assemblies on its first run: about a
// minute, 5 GB of memory and 185 MB on disk. So it is done once per game version: every other profile gets
// hard links to the result. The server's code is another one and gets its own.
const INTEROP = "janus-bepinex-interop", SERVER = "-server";
const pfxInterop = (pfx, which = "") => `${pfx}/drive_c/${INTEROP}${which}`;
const interopDone = dir => Janus.exists(`${dir}/interop/assembly-hash.txt`);

function gameKey(ctx) {
  const v = Janus.readFile(`${ctx.installDir}/VERSION`);
  return (/v[\w.-]+/.exec(v) || ["unknown"])[0] + "-" + BEPINEX.dir.split("-").pop();
}

function linkTree(src, dst) {
  const tmp = `${dst}.tmp`;
  for (const d of [tmp, dst]) if (Janus.exists(d)) Janus.remove(d, {force: true});
  Janus.mkdir(dst.replace(/\/[^/]+$/, ""));
  if (Janus.run(["cp", "-al", src, tmp], {timeout: 120}).code !== 0) {
    if (Janus.exists(tmp)) Janus.remove(tmp, {force: true});
    Janus.copy(src, tmp);
  }
  Janus.move(tmp, dst);
}

function shareInterop(ctx, which = "") {
  const key = gameKey(ctx), cache = `${modsDir(ctx)}/interop${which}-${key}`;
  const mine = pfxInterop(ctx.winePrefix, which), mark = `${mine}/janus-key.txt`;
  if (interopDone(mine) && Janus.exists(mark) && Janus.readFile(mark).trim() === key) {
    if (!interopDone(cache)) linkTree(mine, cache);
    return;
  }
  if (interopDone(cache)) { linkTree(cache, mine); return; }
  if (Janus.exists(mine)) Janus.remove(mine, {force: true});
  Janus.mkdir(mine);
  Janus.writeFile(mark, key + "\n");          // this game makes them now
}

function installBepInEx(ctx, g, which = "") {
  const pack = `${fetchBepInEx(ctx)}/BepInExPack_V_Rising`;
  for (const f of Janus.glob(`${pack}/*`)) Janus.copy(f, `${g}/${f.split("/").pop()}`);
  Janus.copy(`${pack}/.doorstop_version`, `${g}/.doorstop_version`);
  const cfg = `${g}/BepInEx/config/BepInEx.cfg`;
  Janus.iniSet(cfg, "IL2CPP", "IL2CPPInteropAssembliesPath", `C:\\${INTEROP}${which}`);
  // BepInEx's logs cost main-thread time (the pack even opens a console): only with -v.
  // Not UnityLogListening = false: the game then quits at once (2026-12-18).
  const log = ctx.verbose ? "true" : "false";
  Janus.iniSet(cfg, "Logging.Console", "Enabled", "false");
  Janus.iniSet(cfg, "Logging.Disk", "Enabled", log);
}

function installMod(ctx) {
  const g = ctx.gameDir, server = `${g}/VRising_Server`, dll = fetchMod(ctx);
  installBepInEx(ctx, g);
  installBepInEx(ctx, server, SERVER);
  // The game's own loader tells programs it starts not to load mods. This one shall.
  Janus.iniSet(`${server}/doorstop_config.ini`, "General", "ignore_disable_switch", "true");
  for (const dir of [g, server]) {
    Janus.mkdir(`${dir}/BepInEx/plugins`);
    Janus.copy(dll, `${dir}/BepInEx/plugins/SplitScreen.dll`);
  }
  keepOptions(ctx);
}
function keepOptions(ctx) {
  const kept = `${ctx.winePrefix}/drive_c/janus-splitscreen.cfg`;
  if (!Janus.exists(kept)) Janus.writeFile(kept, "");
  Janus.mkdir(`${ctx.gameDir}/BepInEx/config`);
  Janus.symlink(kept, `${ctx.gameDir}/BepInEx/config/splitscreen.cfg`);
}
const laterFile = ctx => `${ctx.gameDir}/splitscreen-launch.txt`;
Game.onPlayerJoin = function (ctx) {
  const p = ctx.player, f = laterFile(ctx);
  Janus.writeFile(f, (Janus.exists(f) ? Janus.readFile(f) : "") +
    `name${p.instance}=${charName(p.profile.name)}\nid${p.instance}=${p.profile.steamId}\n`);
};
function playOne(ctx) {
  const o = ctx.options, players = ctx.players || [], n = ctx.numPlayers || players.length || 1, set = [];
  const choose = (option, value, yes, no) => { if (value === yes || value === no) set.push(`${option}=${value === yes}`); };
  choose("MergeViews", o.views, "Merge when close", "Always split");
  choose("HelpMenuTravel", o.helper, "On", "Off");
  // Two players: split the way their screens were arranged in Janus.
  if (n === 2 && players.length === 2 && players.every(p => p.posX != null && p.posY != null))
    set.push(`ViewsAboveEachOther=${players[0].posX === players[1].posX}`);
  ctx.gameArgs.push("--ss-players", String(n), "--ss-pads", [...Array(n).keys()].join(","),
    "--ss-load", {"Main menu": "pick", "New world": "new"}[o.opening] || "last");
  if (players.length) ctx.gameArgs.push("--ss-names", players.map(p => charName(p.profile.name)).join(","),
    "--ss-ids", players.map(p => p.profile.steamId).join(","));
  if (set.length) ctx.gameArgs.push("--ss-option", set.join(";"));
  if (Janus.exists(laterFile(ctx))) Janus.remove(laterFile(ctx));
}

Game.onMirrorReady = function (ctx) {
  if (!ctx.winePrefix) Janus.error("V Rising: no Wine prefix (expected a Proton launch).");
  installMod(ctx);
  serverSettings(ctx);
};

// Defaults of the server the host's game starts, in the mirror only.
// Janus stops a session by killing the games, so the server never gets to save on
// exit: at most a minute of play is lost instead of two.
function serverSettings(ctx) {
  const f = `${ctx.gameDir}/VRising_Server/VRisingServer_Data/StreamingAssets/Settings/ServerHostSettings.json`;
  const s = JSON.parse(Janus.readFile(f).replace(/^\uFEFF/, ""));
  s.AutoSaveInterval = 60;
  Janus.writeFile(f, JSON.stringify(s, null, 2));
}

// --- settings ---------------------------------------------------------------
const dataDir = pfx =>
  `${pfx}/drive_c/users/steamuser/AppData/LocalLow/Stunlock Studios/VRising`;

function memoryGb() {
  const m = /MemTotal:\s+(\d+)/.exec(Janus.readFile("/proc/meminfo"));
  return m ? Number(m[1]) / 1048576 : 64;
}

function graphicsArg(ctx) {
  const o = ctx.options.graphics;
  if (o === "low" || o === "medium") return `-${o}Graphics`;
  // A client takes about 5 GB at the game's defaults, the server 2.7.
  if (o === "auto" && memoryGb() < 13) return "-lowGraphics";
  return null;
}

function writeSettings(ctx) {
  const f = `${dataDir(ctx.winePrefix)}/Settings/v4/ClientSettings.json`;
  let s = {};
  if (Janus.exists(f)) { try { s = Janus.readJson(f); } catch (e) { s = {}; } }
  const sec = k => (s[k] = s[k] || {});
  // Start-up screens: brightness, the licence, region and date of birth. Nobody's
  // age is made up: a player who hasn't answered counts as too young for chat and
  // voice, all the date is for.
  const g = sec("General");
  g.HasCompletedFirstStartupV4 = true;
  g.HasCompletedInitialBrightnessCalibration = true;
  if (!g.AgeGateUnlockDate) g.AgeGateUnlockDate = {Year: 2999, Month: 1, Day: 1};
  Object.assign(sec("GameClient"), {HasSeenCinematic: true, AnalyticsEnabled: false});
  const ui = sec("Interface");
  ui.DisableChat = true;
  ui.TutorialsEnabled = ctx.options.tutorials;
  const snd = sec("Sound");
  snd.SoundInBackground = true;
  snd.VOIPAutojoin = false;
  snd.DisableMusic = ctx.instance > 1;        // one soundtrack
  const gfx = sec("GraphicSettings");
  if (ctx.width && ctx.height) gfx.Resolution = {x: ctx.width, y: ctx.height};
  gfx.WindowMode = 3;
  Janus.writeJson(f, s);
}

// The worlds a profile hosts.
Game.profileInfo = function (ctx) {
  const worlds = Janus.glob(`${dataDir(ctx.saveRoot + "/compatdata/pfx")}/CloudSaves/*/v4/*/ServerHostSettings.json`)
    .map(f => { try { return Janus.readJson(f).Name; } catch (e) { return null; } })
    .filter(n => n);
  if (!worlds.length) return null;
  return `${worlds.length} world${worlds.length > 1 ? "s" : ""}: ${worlds.slice(0, 2).join(", ")}`.slice(0, 60);
};

// Names the game takes: letters and digits, up to 20.
const charName = name => name.normalize("NFD").replace(/[^A-Za-z0-9]/g, "").slice(0, 20);

Game.play = function (ctx) {
  shareInterop(ctx);
  shareInterop(ctx, SERVER);
  writeSettings(ctx);
  const dlls = ctx.env.WINEDLLOVERRIDES;
  ctx.env.WINEDLLOVERRIDES = (dlls ? dlls + ";" : "") + "winhttp=n,b";
  ctx.env.ENABLE_GAMESCOPE_WSI = "0";   // Unity can freeze through that layer
  playOne(ctx);
  const gfx = graphicsArg(ctx);
  if (gfx) ctx.gameArgs.push(gfx);
  if (ctx.width && ctx.height)
    ctx.gameArgs.push("-screen-fullscreen", "0", "-popupwindow",
                      "-screen-width", String(ctx.width), "-screen-height", String(ctx.height));
};
