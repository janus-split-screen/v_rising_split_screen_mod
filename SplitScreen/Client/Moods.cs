using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Presentation;
using ProjectM.UI;
using Presentation.Systems;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace SplitScreen.Client;

/// The light, fog and colours of a place: the game works them out for where its player is. Each guest has a record of their own, which
/// the game's system brings up to date in their turn, and which is in force while their view is prepared and drawn.
public static class Moods {
    private class Mood {
        public readonly MoodSystem.Data Record = new();
        public readonly MoodLightingManager Lighting = new(); // light from all around
        public StunlockPlayerSpotlight Lamp;
        public RenderTexture Cube;
        public ComputeBuffer Near, Far;
        public void Keep() { var v = VisionManager.Instance; Cube = v._GlobalCubemap; Near = v._DiffuseAmbientProbe; Far = v._VolumetricAmbientProbe; }
        public void Show() { var v = VisionManager.Instance; v._GlobalCubemap = Cube; v._DiffuseAmbientProbe = Near; v._VolumetricAmbientProbe = Far; }
    }
    private static readonly Dictionary<Player, Mood> moods = new();
    private static RenderTexture cube;
    private static ComputeBuffer near, far;
    private static MoodSystem system;
    private static readonly int RecordAt = (int)IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(Il2CppClassPointerStore<MoodSystem>.NativeClassPtr, "_Data"));
    private static int size;
    private static EntityQuery targets; // what the camera looks at, which is where the system works for
    private static bool second;

    public static void Init() {
        var me = typeof(Moods);
        Plugin.Patches.Patch(AccessTools.Method(typeof(MoodSystem), "OnUpdate"), prefix: new HarmonyMethod(me, nameof(BeforeMood)), postfix: new HarmonyMethod(me, nameof(AfterMood)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(MoodSystem), "UpdateIndoorMusic"), prefix: new HarmonyMethod(me, nameof(Music)));
        foreach (var name in new[] { "UpdateVolumeAndPhysicalParameters", "UpdateCurrentSky" })
            Plugin.Patches.Patch(AccessTools.Method(typeof(HDCamera), name), prefix: new HarmonyMethod(me, nameof(Before)), postfix: new HarmonyMethod(me, nameof(After)));
    }
    public static void Install() { foreach (var p in new List<Player>(moods.Keys)) Forget(p); system = null; targets = Session.World.EntityManager.Query(Ecs.Type<CameraTarget>()); }
    public static void Forget(Player p) {
        if (!moods.Remove(p, out var m)) return;
        Plugin.Try("mood", () => {
            var v = VisionManager.Instance;
            var (a, b, c) = (v._GlobalCubemap, v._DiffuseAmbientProbe, v._VolumetricAmbientProbe);
            m.Lighting.Dispose();
            (v._GlobalCubemap, v._DiffuseAmbientProbe, v._VolumetricAmbientProbe) = (a, b, c);
        });
    }
    public static bool Has(Player p) => moods.ContainsKey(p) && p.View != null && p.View.Shown;
    public static void Lamp(Player p, GameObject lamp) { if (moods.TryGetValue(p, out var m)) m.Lamp = lamp.GetComponent<StunlockPlayerSpotlight>(); }

    private static bool Music() => !second; // one music for all: player 1's

    private static unsafe void Swap(Mood m) {
        byte* a = (byte*)system.Pointer + RecordAt, b = (byte*)m.Record.Pointer + 0x10;
        for (int i = 0; i < size; i++) (a[i], b[i]) = (b[i], a[i]);
    }
    private static void With(Mood m, Action act) {
        var own = system._MoodLightingManager;
        Swap(m);
        system._MoodLightingManager = m.Lighting;
        try { act(); } finally { system._MoodLightingManager = own; Swap(m); }
    }

    /// While the character screen is up, the system takes its light and fog for everybody: a fog 4000 units up, in which the rest of
    /// the world is dark blue. Only whoever makes their vampire shall have it.
    private static OpenHUDMenuSystem menu;
    private static HUDMenuType had;
    private static void Hide(Player p) {
        bool makes = MenuSet.TypeOf(p) == HUDMenuType.CharacterCreationMenu;
        if (makes == (Menus.Type == HUDMenuType.CharacterCreationMenu)) return;
        menu = OpenHUDMenuSystem.Get(Session.World); had = menu.CurrentMenuType;
        menu._CurrentMenuType_k__BackingField = makes ? HUDMenuType.CharacterCreationMenu : HUDMenuType.None;
    }
    private static void Unhide() {
        if (menu != null) menu._CurrentMenuType_k__BackingField = had;
        menu = null;
    }
    private static void BeforeMood(MoodSystem __instance) {
        if (!second && Session.InGame && __instance.World.Equals(Session.World)) Plugin.Try("mood without the character screen", () => Hide(Session.Players[0]));
    }
    private static void AfterMood(MoodSystem __instance) {
        if (!second) Unhide();
        if (second || !Session.InGame || !__instance.World.Equals(Session.World)) return;
        Plugin.Try("moods", () => {
            if (size == 0) { uint align = 0; size = IL2CPP.il2cpp_class_value_size(Il2CppClassPointerStore<MoodSystem.Data>.NativeClassPtr, ref align); }
            system = __instance;
            var v = VisionManager.Instance;
            (cube, near, far) = (v._GlobalCubemap, v._DiffuseAmbientProbe, v._VolumetricAmbientProbe);
            second = true;
            try {
                var em = Session.World.EntityManager;
                if (targets.IsEmpty) return;
                var looks = targets.ToEntityArray(Allocator.Temp)[0];
                var own = em.GetComponentData<CameraTarget>(looks);
                foreach (var p in Session.Players) {
                    if (p == null || p.Slot == 0 || !p.HasPosition) continue;
                    if (!moods.TryGetValue(p, out var m)) m = moods[p] = new Mood();
                    em.SetComponentData(looks, new CameraTarget { Target = p.Character });
                    Hide(p);
                    try { Turn.Take(p, null, () => With(m, system.OnUpdate)); } finally { Unhide(); em.SetComponentData(looks, own); }
                    m.Keep();
                }
            } finally { second = false; Own(); }
        });
    }
    private static void Own() { var v = VisionManager.Instance; v._GlobalCubemap = cube; v._DiffuseAmbientProbe = near; v._VolumetricAmbientProbe = far; }

    private static Mood Of(HDCamera c) {
        if (c?.camera != null) foreach (var (p, m) in moods) if (p.View?.Camera != null && p.View.Camera.Pointer == c.camera.Pointer) return m;
        return null;
    }
    /// What is drawn from here on is this camera's.
    public static void Show(HDCamera c) {
        if (moods.Count == 0) return;
        var m = Of(c);
        if (m == null) Own(); else m.Show();
    }

    private static Mood shown;
    private static MoodLightingManager ownLighting;
    private static StunlockPlayerSpotlight ownLamp;
    private static void Before(HDCamera __instance) {
        if (moods.Count == 0 || system == null || !Session.InGame) return;
        Plugin.Try("mood of a view", () => {
            Show(__instance);
            var m = Of(__instance);
            if (m == null || size == 0) return;
            ownLighting = system._MoodLightingManager; ownLamp = StunlockPlayerSpotlight.Instance;
            Swap(m); shown = m;
            system._MoodLightingManager = m.Lighting;
            if (m.Lamp != null) StunlockPlayerSpotlight.Instance = m.Lamp;
        });
    }
    private static void After(HDCamera __instance) {
        // What is near the camera is darkened, for the tops of trees and walls. Here it is the character.
        if (Mirror.Any && __instance.camera != null) foreach (var p in Session.Players)
            if (Mirror.IsOpen(p) && p.View?.Camera != null && p.View.Camera.Pointer == __instance.camera.Pointer) Plugin.Try("bright mirror", () => {
                var near = __instance.volumeStack?.GetComponent(Il2CppType.Of<DarkForeground>())?.TryCast<DarkForeground>();
                if (near != null) near.intensity.value = 0;
            });
        if (shown == null) return;
        var m = shown; shown = null;
        system._MoodLightingManager = ownLighting;
        Swap(m);
        StunlockPlayerSpotlight.Instance = ownLamp;
    }
}
