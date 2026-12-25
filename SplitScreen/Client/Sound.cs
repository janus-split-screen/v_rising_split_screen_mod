using System.Runtime.InteropServices;
using ProjectM.Audio;
using Unity.Mathematics;
using UnityEngine;

namespace SplitScreen.Client;

/// The game hears the world from player 1's place only. FMOD can listen from several places at once and takes each sound from the
/// nearest: each guest gets a listener where they are, turned as player 1's is.
public static class Sound {
    [StructLayout(LayoutKind.Sequential)]
    private struct Attributes { public Vector3 Position, Velocity, Forward, Up; }
    [DllImport("fmodstudio")] private static extern int FMOD_Studio_System_SetNumListeners(System.IntPtr system, int count);
    [DllImport("fmodstudio")] private static extern int FMOD_Studio_System_GetListenerAttributes(System.IntPtr system, int index, out Attributes attributes, out Vector3 attenuation);
    [DllImport("fmodstudio")] private static extern int FMOD_Studio_System_SetListenerAttributes(System.IntPtr system, int index, ref Attributes attributes, ref Vector3 attenuation);

    private static StudioManagerSystem manager;

    /// The game sets its one listener anew in every frame, so the others are added right after that.
    public static void Init() => Plugin.Patches.Patch(HarmonyLib.AccessTools.Method(typeof(StudioListenerSystem), "OnUpdate"), postfix: new HarmonyLib.HarmonyMethod(typeof(Sound), nameof(After)));
    private static void After() { if (Session.InGame && Session.World != null && Session.World.IsCreated) Plugin.Try("sound", Tick); }
    private static bool failed;
    private static bool Choosing(Player p) => MenuSet.TypeOf(p) == ProjectM.UI.HUDMenuType.CharacterCreationMenu;

    private static void Tick() {
        if (failed) return;
        // It outlives the world of a game, in the one that was there first.
        if (manager == null || manager.World == null || !manager.World.IsCreated) manager = Unity.Entities.World.DefaultGameObjectInjectionWorld?.GetExistingSystemManaged<StudioManagerSystem>();
        var system = manager?._StudioManager == null ? System.IntPtr.Zero : manager._StudioManager.StudioSystem.handle;
        if (system == System.IntPtr.Zero || Session.Players[0] == null || !Session.Players[0].HasPosition) return;
        try {
            if (FMOD_Studio_System_GetListenerAttributes(system, 0, out var main, out var heard) != 0) return;
            int n = 1;
            var from = (Vector3)Session.Players[0].Position;
            // While somebody has the character screen, the game lifts its listener far into the sky, where nothing of the world is heard.
            // Only those who are choosing shall be up there: the others go on playing.
            var up = new Vector3(0, 1000, 0);
            bool lifted = main.Position.y - from.y > 500;
            if (lifted) { main.Position -= up; heard -= up; }
            if (Choosing(Session.Players[0]) || lifted) {
                var a = main; var at = heard;
                if (Choosing(Session.Players[0])) { a.Position += up; at += up; }
                FMOD_Studio_System_SetListenerAttributes(system, 0, ref a, ref at);
            }
            foreach (var p in Session.Players) {
                if (p == null || p.Slot == 0 || !p.HasPosition) continue;
                // Far enough apart to hear something else: otherwise one listener is enough.
                var by = (Vector3)p.Position - from;
                if (by.sqrMagnitude < 4 && Choosing(p) == Choosing(Session.Players[0])) continue;
                if (Choosing(p)) by += up;
                var a = main; a.Position += by; a.Velocity = default;
                var at = heard + by;
                FMOD_Studio_System_SetNumListeners(system, n + 1);
                FMOD_Studio_System_SetListenerAttributes(system, n++, ref a, ref at);
            }
        } catch (System.Exception e) {
            failed = true;
            Plugin.Logger.LogWarning("Sound for guests: " + e.Message);
        }
    }
}
