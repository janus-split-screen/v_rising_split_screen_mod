# Split Screen for V Rising

Up to four players on one PC, in one copy of the game, each with their own controller, character and part of the screen.
Everyone is a full player of the world: their own vampire, gear, blood, spells and progress, in one clan.

Made for V Rising 1.1.13.0 (Steam, PC) with BepInExPack V Rising 1.733.2. Everything runs on your own computer: the game's
*Private Game* starts the server that comes with the game. No online servers, no accounts.

## Install

**Linux, with [Janus Split Screen](https://janus-split-screen.org):** pick V Rising and play. The handler downloads the mod
and BepInEx by itself, and takes the newest version at every launch.

**Windows and Linux, with the installer:** download
[v-rising-split-screen-installer.zip](https://github.com/janus-split-screen/v_rising_split_screen_mod/releases/latest/download/v-rising-split-screen-installer.zip),
unpack it and run the one for your system (`install_windows.bat`, `install_linux.sh`). It puts BepInEx and the mod into
the game and into its server; run it again to update. To take the mod out: `install_windows.bat -Uninstall` or
`bash install_linux.sh --uninstall`.

**By hand:**

1. Get [BepInExPack V Rising](https://thunderstore.io/c/v-rising/p/BepInEx/BepInExPack_V_Rising/) 1.733.2.
2. Copy the pack's contents into the game's folder (`steamapps/common/VRising`), **and a second time** into its
   `VRising_Server` folder: the mod also runs in the server that the game starts.
3. In `VRising_Server/doorstop_config.ini` set `ignore_disable_switch = true`.
4. Put [SplitScreen.dll](https://github.com/janus-split-screen/v_rising_split_screen_mod/releases/latest/download/SplitScreen.dll)
   into `BepInEx/plugins` in both folders.
5. On Linux with Proton, the game's launch options need `WINEDLLOVERRIDES="winhttp=n,b" %command%`.

The first start after installing, and after each update of the game, takes a few minutes more: BepInEx prepares the game and
then the server. The loading screen says "Preparing the server" while it waits.

To uninstall by hand, delete the two `SplitScreen.dll`. Worlds stay as they are and load without the mod; the other players'
characters stay in them, asleep.

## Playing

Start the game, then *Play* → *Private Game*, and continue a world or make a new one (a launcher can do that for you, see
below). Player 1 plays with the first controller, or with keyboard and mouse.

- **Joining:** press **Start** on a free controller, at any time. A notice at the top says so for the first seconds of play.
- **Leaving:** the help menu's *Leave the split screen*. Your vampire stays in the world, asleep, and is yours again when you join.
- **A controller gone:** that player's vampire waits. Press Start on any free controller to take it back (A for player 1).
- **Help menu:** **Select + Start** together (F7 on the keyboard). Each player opens their own, in their own part of the
  screen: go to another player, bring everybody here, help someone up, *Back to where I was* for when you are stuck, change your looks, options, leave or remove a
  player, and what the game's own System page has.

Everybody uses the game's own controller layout, rebinds included: Start for the character menu, Select for the map, A to
interact, Y for building, and so on.

### Views

One view while everybody is close together; it splits when someone walks away, and merges again when they come back. Two
players get halves side by side (or above each other, as an option), three or four get quarters. In a shared view the camera
turns and zooms for all; in your own view it is yours.

### Menus

Everybody has the game's own menus to themselves, in their own part of the screen and at the same time as the others: the
character with crafting, blood and attributes, the map and all its pages, chests, workbenches, furnaces, the castle heart, and the
questions the game asks. The help menu also pauses the game, changes the difficulty, and saves and leaves.

Building works for everybody, one builder at a time.

### Rules

The game's own. Quests, recipes, V Bloods and what is new to you are each player's own; bones found in the crypt, and enemies
slain near each other for the first quests, count for everybody who still needs them. New vampires choose their looks at the same time, each on the game's own screen in
their own view (*Change how I look* in the help menu opens it again), and wake up together in the crypt, beside player 1. Whoever joins later as a new vampire, when player 1 has left the starting area, begins with the crypt too; *Go to* in the help menu skips it. Everybody is in player 1's clan, so the castle
is shared and nobody hurts the others. Down players can be helped up as in the game, or from the help menu. A dead player
chooses where to wake up, as in the game: press A (Interact) for the map with the coffins and waygates.

## Options

In the help menu under *Split screen options*, or in `BepInEx/config/splitscreen.cfg`. Chosen in the game, they are kept.

| Option | Default | |
| --- | --- | --- |
| `MergeViews` | yes | One view while close together |
| `ViewsAboveEachOther` | no | Two players: one view above the other instead of side by side |
| `HelpMenuTravel` | yes | Going to players, bringing everybody and helping up in the help menu |
| `JoinNotice` | yes | Tell how to join |
| `Player1KeyboardOnly` | no | Player 1 has keyboard and mouse only, and every controller is for the others |

## Launch settings

For launchers and shortcuts. Each can be a command-line argument, an environment variable (`SS_PLAYERS` and so on), or a
line in `splitscreen-launch.txt` beside the game (`players=3`).

| Setting | Example | Does |
| --- | --- | --- |
| `--ss-players` | `3` | This many players, who all join by themselves once the world has loaded |
| `--ss-pads` | `2,0,1` | Which controller each player has, by the order in which the game finds them; `keyboard` for player 1's keyboard |
| `--ss-load` | `last`, `new`, `menu`, a world's name or a number | Load a world (newest first) without going through the menus |
| `--ss-names` | `Ann,Bo,Cy` | The players' names, for new vampires and notices |
| `--ss-ids` | `76561198000000002,...` | A Steam number per player: a person keeps their vampire in a world whichever seat they take |
| `--ss-option` | `MergeViews=off;JoinNotice=on` | Options for this session only |

For players who join later, `splitscreen-launch.txt` may hold `name3=Cy` and `id3=...`: it is read again at each join.

## Limits

- Building is one player at a time, and while somebody builds, player 1's and the builder's menus wait. When player 1 goes down, the game ends whoever's building.
- "Cursor Mode" is a setting of the game, so it is the same for everybody.
- Every view is drawn by one game: four views need a strong machine. Low graphics helps.
- Tested on Linux with Proton, on an invisible screen with virtual controllers. Not tested yet: Windows, and how it sounds.

## Building it

`tools/build.sh SplitScreen` builds the mod against the assemblies BepInEx makes from the game. `tools/release.sh` publishes
a release (the mod, the installer and the Janus handler); raise the version in `SplitScreen/Plugin.cs` first. `Harness/` and
the rest of `tools/` are for testing only and are not shipped.
