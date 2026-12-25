using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using ProjectM;
using UnityEngine;

namespace SplitScreen.Client;

/// The game asks its own server for a connection once, as soon as its screens are loaded. The server's first start with
/// BepInEx takes minutes, and the question would go unheard: so it is only asked when the server is there.
public static class Waiting {
    private static GameBootstrap game;
    private static float since = -1;
    private static bool modded;

    public static void Init() {
        var server = Path.Combine(Paths.GameRootPath, "VRising_Server", "BepInEx", "plugins");
        modded = Directory.Exists(server) && Directory.EnumerateFiles(server, "SplitScreen.dll", SearchOption.AllDirectories).Any();
        if (!modded) { Plugin.Logger.LogWarning("The mod isn't in the game's VRising_Server folder: nobody can join."); return; }
        Plugin.Patches.Patch(AccessTools.Method(typeof(ClientBootstrapSystem), nameof(ClientBootstrapSystem.UpdateConnectRequest)), prefix: new HarmonyMethod(typeof(Waiting), nameof(MayConnect)));
    }

    public static bool MayConnect() {
        try {
            if (!Link.ServerReady) {
                if (game == null) game = Object.FindObjectOfType<GameBootstrap>();
                if (game != null && game.IsDedicatedServerRunning) {
                    if (since < 0) since = Time.realtimeSinceStartup;
                    return false;
                }
            }
        } catch (System.Exception e) { Plugin.Report("waiting", e); }
        if (since >= 0) { since = -1; }
        return true;
    }
}
