using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace SplitScreen.Client;

/// The numbers that fly off whoever is hit. The game shows those of player 1's fights and throws all others away. Each guest gets
/// another pair of the systems that do it, and each pair is only let near the messages of its own player.
public class Numbers {
    private static readonly int ListAt = (int)IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(Il2CppClassPointerStore<ScrollingCombatTextParentBinderSystem>.NativeClassPtr, "_Entries"));
    private static EntityQuery messages, cameras;
    private static readonly HashSet<IntPtr> readers = new();
    private static readonly Dictionary<Entity, int> whose = new();
    private static RectTransform mine;

    private readonly Player player;
    private readonly RectTransform layer;
    private readonly ScrollingCombatTextParentBinderSystem read;
    private readonly ScrollingCombatTextParentMapper show;

    public static void Init() =>
        Plugin.Patches.Patch(AccessTools.Method(typeof(ScrollingCombatTextParentBinderSystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Numbers), nameof(Before)));
    public static void Install(World w) {
        var b = new EntityQueryBuilder(Allocator.Temp);
        b.AddAll(Ecs.Type<ScrollingCombatTextMessage>());
        b.WithOptions(EntityQueryOptions.IncludeDisabledEntities);
        messages = w.EntityManager.CreateEntityQuery(ref b);
        cameras = w.EntityManager.Query(Ecs.Type<HybridCameraData>());
        readers.Clear(); whose.Clear(); mine = null; collections = default;
    }

    private static bool Is(Player p, Entity e) => e != Entity.Null && (e == p.Character || e == p.User);
    /// What passes between two players comes as a message for each of them.
    private static int Whose(EntityManager em, Entity e) {
        if (whose.TryGetValue(e, out int slot) && Session.Players[slot] != null) return slot;
        var m = em.GetComponentData<ScrollingCombatTextMessage>(e);
        int best = -1, least = int.MaxValue;
        foreach (var p in Session.Players) {
            if (p == null || !(Is(p, m.Source._Entity) || Is(p, m.Target._Entity))) continue;
            int has = 0;
            foreach (var (other, s) in whose) {
                if (s != p.Slot || !em.Alive(other)) continue;
                var o = em.GetComponentData<ScrollingCombatTextMessage>(other);
                if (o.Source._Entity == m.Source._Entity && o.Target._Entity == m.Target._Entity && o.Type == m.Type && o.Value == m.Value) has++;
            }
            if (has < least) { least = has; best = p.Slot; }
        }
        if (best < 0) {
            // Meant for everybody near: it goes to whoever is nearest.
            best = 0;
            float near = float.MaxValue;
            if (m.ShowForAll) foreach (var p in Session.Players) if (p != null && p.HasPosition) { float d = math.distancesq(p.Position, m.Position); if (d < near) { near = d; best = p.Slot; } }
        }
        return whose[e] = best;
    }

    private static void Before(ScrollingCombatTextParentBinderSystem __instance) {
        if (Session.World != null && __instance.World != null && __instance.World.Equals(Session.World) && !readers.Contains(__instance.Pointer)) Plugin.Try("numbers", () => LetSee(0));
    }
    /// A system that has nothing to read isn't even asked, so this has to be done before it is.
    private static void LetSee(int slot) {
        if (messages.IsEmpty) { whose.Clear(); return; }
        var em = Session.World.EntityManager;
        var off = Ecs.Type<Disabled>();
        var all = messages.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < all.Length; i++) {
            bool theirs = Whose(em, all[i]) == slot, hidden = em.HasComponent(all[i], off);
            if (theirs && hidden) em.RemoveComponent(all[i], off);
            else if (!theirs && !hidden) em.AddComponent(all[i], off);
        }
    }

    public Numbers(Player p, Transform canvas) {
        player = p;
        layer = Bars.NewLayer(canvas);
        var w = Session.World;
        read = w.CreateSystemManaged<ScrollingCombatTextParentBinderSystem>();
        show = w.CreateSystemManaged<ScrollingCombatTextParentMapper>();
        readers.Add(read.Pointer);
    }

    /// How long the ability still takes that was just pressed. Player 1 gets this from the step that starts their abilities, which only runs for them.
    public static void Cooling(Player p, float seconds) {
        var em = Session.World.EntityManager;
        if (collections == default) collections = em.SystemQuery<RootPrefabCollection>();
        if (collections.IsEmpty) return;
        var roots = collections.GetSingleton<RootPrefabCollection>();
        var text = new FixedString512Bytes(seconds >= 1 ? math.ceil(seconds) + "s" : seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s");
        ScrollingCombatTextMessage.CreateLocal(em, ref roots, ref text, p.Position, default, p.Character, 0, new Stunlock.Core.PrefabGUID(CastFailed));
    }
    private const int CastFailed = -1404311249;
    private static EntityQuery collections;

    /// In the player's turn.
    public unsafe void Update() {
        var camera = Views.Of(player)?.Camera;
        if (camera == null || cameras.IsEmpty) return;
        Bars.Over(layer, camera.rect);
        var em = Session.World.EntityManager;
        var it = cameras.GetSingletonEntity();
        var type = Ecs.Type<HybridCameraData>();
        var own = em.Bytes(it, type);
        var now = new byte[own.Length];
        fixed (byte* b = now) Bars.Fill(b, camera);
        em.PutBytes(it, type, now);
        LetSee(player.Slot);
        try { read.Update(); } finally { em.PutBytes(it, type, own); LetSee(0); }

        // The one that shows them asks the world for the first system that reads them, which is player 1's, and the game's list of
        // places to put things for where they go.
        var first = Session.World.GetExistingSystemManaged<ScrollingCombatTextParentBinderSystem>();
        var places = Turn.Ui.UI.CanvasBase;
        IntPtr* theirs = (IntPtr*)(first.Pointer + ListAt), ours = (IntPtr*)(read.Pointer + ListAt);
        var list = *theirs;
        var parent = places.SCTParent;
        *theirs = *ours;
        places.SCTParent = layer;
        try { show.Update(); } finally { *theirs = list; places.SCTParent = parent; }
    }

    /// Player 1's are placed as if their view began in the corner of the screen.
    public static void Tick() {
        if (Views.Main == null) return;
        if (mine == null) {
            var places = Turn.Ui.UI?.CanvasBase;
            var shown = Session.World.GetExistingSystemManaged<ScrollingCombatTextParentMapper>();
            if (places?.SCTParent == null || shown == null) return;
            mine = Bars.NewLayer(places.SCTParent);
            places.SCTParent = mine;
            shown._Elements = null; // it makes them anew, in the new place
        }
        Bars.Over(mine, Views.Main.rect);
    }

    public void Remove() {
        readers.Remove(read.Pointer);
        if (Session.World == null || !Session.World.IsCreated) return;
        Session.World.DestroySystemManaged(show); Session.World.DestroySystemManaged(read);
    }
}
