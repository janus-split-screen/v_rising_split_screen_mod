# V Rising Split-Screen mod

This mod lets you play V Rising in Split-Screen with up to 4 players.

> **Beta:** this mod is AI written. It has been tested thoroughly, but V Rising is a big game and there may still be some
> issues. Please [report them](https://github.com/janus-split-screen/v_rising_split_screen_mod/issues).

# Features

- Players can join and leave mid-game at any time. Join by pressing "Start" with a second controller.
- Everyone is a full player of the world, with their own vampire, gear, blood, spells and progress, in one clan.
- One shared view while everybody is close together, which splits when players walk apart.
- Everybody can use their own menus at the same time: inventory, map, crafting, chests, workbenches and more.
- Press "Select" and "Start" together to travel to another player, bring everybody to you, revive or change options.
- 100% local multiplayer: everything runs on your own computer, with no online servers or accounts.

# Install

If you are on Linux or SteamOS, install easily with [Janus Split Screen](https://janus-split-screen.org).

For Windows/Linux, download [v-rising-split-screen-installer.zip](https://github.com/janus-split-screen/v_rising_split_screen_mod/releases/latest/download/v-rising-split-screen-installer.zip) from the latest release and run the installer for your operating system (install_windows.bat, install_linux.sh).

Then start the game and choose *Play* → *Private Game*. The first start takes a few minutes longer than usual.

Alternatively, SplitScreen.dll can be loaded with BepInEx 6 ([BepInExPack V Rising](https://thunderstore.io/c/v-rising/p/BepInEx/BepInExPack_V_Rising/)). Both BepInEx and the DLL have to go into the game's folder *and* into its `VRising_Server` folder, with `ignore_disable_switch = true` in `VRising_Server/doorstop_config.ini`. On Linux, also add `WINEDLLOVERRIDES="winhttp=n,b" %command%` to the game's launch options.

# Troubleshooting

Please report any issues in [GitHub issues](https://github.com/janus-split-screen/v_rising_split_screen_mod/issues).

- Made for V Rising 1.1.13.0. A game update may break the mod.
- Testing was done on Linux with Proton and virtual controllers. The mod has not been played on Windows yet.
- Only one player can build at a time.
- Four views need a strong computer. Lower the graphics settings if it runs slowly.
