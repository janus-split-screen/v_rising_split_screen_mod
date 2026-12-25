using System.Collections.Generic;
using HarmonyLib;
using ProjectM;
using ProjectM.Network;
using ProjectM.Terrain;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace SplitScreen.Client;

/// The client loads, fills in and shows the world only around its own player. This does the same around each guest.
public static class Sight {
    private const float Range = 40;
    private static readonly Dictionary<Player, Entity> loaders = new();
    private static EntityQuery hideable, onScreen, planes, occluded;
    private static int turn;
    private static Entity lent;
    private static float3 own;

    public static void Init() {
        foreach (var type in new[] { typeof(ProjectM.Sequencer.ParticleLifetimeSystem), typeof(ProjectM.Sequencer.GlobalParticleLifetimeSystem), typeof(ProjectM.Sequencer.GlobalParticleDecalLifetimeSystem), typeof(ProjectM.Sequencer.BulletHellParticleLifetimeSystem) })
            Plugin.Patches.Patch(AccessTools.Method(type, "OnUpdate"), prefix: new HarmonyMethod(typeof(Sight), nameof(Everywhere)), postfix: new HarmonyMethod(typeof(Sight), nameof(AfterEverywhere)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(ProjectM.Sequencer.UpdatePresentationPostGraphSystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Sight), nameof(FromNowhere)), postfix: new HarmonyMethod(typeof(Sight), nameof(FromSomewhere)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(ProjectM.Presentation.ProxyPrefabSystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Sight), nameof(Uncover)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(ProjectM.Presentation.CustomCullingSystem), "DistanceCullProxyPrefabs_Execute"), prefix: new HarmonyMethod(typeof(Sight), nameof(CullFar)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(UpdateTileCellsSystem_Client), "OnUpdate"), prefix: new HarmonyMethod(typeof(Sight), nameof(Lend)), postfix: new HarmonyMethod(typeof(Sight), nameof(GiveBack)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(UserActivityGridSystem), "OnUpdate"), postfix: new HarmonyMethod(typeof(Sight), nameof(AfterGrid)));
    }

    // What is far from every user is switched off until somebody comes near: bags, bones, enemies. The client only counts its own
    // player, in a grid of cells that is made anew in every frame.
    private static readonly List<int> marked = new();
    private static unsafe void AfterGrid(UserActivityGridSystem __instance) {
        if (Session.World == null || !Session.World.IsCreated || !__instance.World.Equals(Session.World)) return;
        bool mark = Session.InGame && Session.Count > 1;
        if (!mark && marked.Count == 0) return;
        __instance.Dependency.Complete();
        var both = __instance.GetUserActivityGrid();
        var grid = (int4*)both.BitMaskGrid.m_Buffer; // which users are near each cell
        ulong* any = **(ulong***)System.Runtime.CompilerServices.Unsafe.AsPointer(ref both); // and whether there is one, a bit for each cell
        var own = __instance._CellsSetLastFrame;
        foreach (int c in marked) { grid[c] = default; any[c >> 6] &= ~(1UL << (c & 63)); }
        marked.Clear();
        int bits = own.Length > 0 ? grid[own[0]].x : 0;
        for (int i = 0; i < own.Length; i++) { int c = own[i]; if (grid[c].x == 0) grid[c].x = 1; any[c >> 6] |= 1UL << (c & 63); }
        if (!mark) return;
        int size = UserActivityGridSystem.CELL_SIZE, axis = __instance._CellCountAxis;
        if (bits == 0) bits = 1;
        foreach (var p in Session.Players) {
            if (p == null || p.Slot == 0 || !p.HasPosition) continue;
            int x0 = (int)math.floor(p.Position.x / size) + axis / 2, z0 = (int)math.floor(p.Position.z / size) + axis / 2;
            for (int z = math.max(0, z0 - 2); z <= math.min(axis - 1, z0 + 2); z++) for (int x = math.max(0, x0 - 2); x <= math.min(axis - 1, x0 + 2); x++) {
                int c = z * axis + x;
                if (grid[c].x != 0) continue;
                grid[c].x = bits; any[c >> 6] |= 1UL << (c & 63);
                marked.Add(c);
            }
        }
    }

    public static void Install(World w) {
        loaders.Clear(); marked.Clear();
        Owned.Install(w); Aims.Install();
        occluded = w.EntityManager.Query(Ecs.Type<Unity.Rendering.OcclusionCulling>(), Ecs.Type<LocalToWorld>());
        planes = w.EntityManager.Query(Ecs.Type<HybridCameraFrustumPlanes>());
        var em = w.EntityManager;
        hideable = em.Query(Ecs.Type<Hideable>(), Ecs.Type<Translation>());
        onScreen = em.Query(Ecs.Type<CheckOnScreen>(), Ecs.Type<Translation>());
        Carrier.Install(w, "PresentationSystemGroup", "InventoryRoutePathDebugSystem", "VisibilitySystem_Client", Show);
    }

    public static void Tick() {
        var em = Session.World.EntityManager;
        foreach (var p in Session.Players) {
            if (p == null || p.Slot == 0 || !p.HasPosition) continue;
            if (!loaders.TryGetValue(p, out var l)) {
                var s = Session.World.GetExistingSystemManaged<WorldLoadingManagerSystem>();
                if (s._MaxClientLoadedChunkCount < 24) s._MaxClientLoadedChunkCount = 24; // 6 for one player
                l = loaders[p] = em.CreateEntity();
                em.Put(l, new Translation { Value = p.Position });
                em.AddComponent(l, Ecs.Type<ChunkLoader>());
            }
            em.SetComponentData(l, new Translation { Value = p.Position });
        }
    }

    public static void Forget(Player p) {
        if (loaders.Remove(p, out var l) && Session.World != null && Session.World.IsCreated) Session.World.EntityManager.DestroyEntity(l);
    }

    // Floor heights and walls are only filled in around the local user, so each player gets a turn at being where that user is.
    private static void Lend() {
        lent = Entity.Null;
        if (!Session.InGame || Session.Count < 2) return;
        turn = (turn + 1) % 4;
        var p = Session.Players[turn];
        if (p == null || turn == 0 || !p.HasPosition) return;
        var em = Session.World.EntityManager;
        lent = Session.Players[0].User;
        own = em.GetComponentData<Translation>(lent).Value;
        em.SetComponentData(lent, new Translation { Value = p.Position });
    }
    private static void GiveBack() {
        if (lent != Entity.Null) Session.World.EntityManager.SetComponentData(lent, new Translation { Value = own });
    }

    // The game hides what its player can't see. Nobody hides anything from their partners, who look at the same screen.
    private static void Show() {
        if (!Session.InGame || Session.Count < 2) return;
        Owned.Tick();
        var em = Session.World.EntityManager;
        hideable.CompleteDependency();
        foreach (var e in hideable.ToEntityArray(Allocator.Temp)) {
            if (!NearGuest(em.GetComponentData<Translation>(e).Value, out _)) continue;
            var h = em.GetComponentData<Hideable>(e);
            if (!h.IsHidden && h.Visibility >= 1) continue;
            h.IsHidden = false; h.Visibility = 1;
            em.SetComponentData(e, h);
        }
        Uncover();
        // An effect's particles are only made within the view of player 1's camera. Nothing else asks for these planes.
        foreach (var e in planes.ToEntityArray(Allocator.Temp)) {
            var six = em.GetBuffer<HybridCameraFrustumPlanes>(e);
            for (int i = 0; i < six.Length; i++) six[i] = new HybridCameraFrustumPlanes { Plane = new float4(0, 0, 0, 1e6f) };
        }
        onScreen.CompleteDependency();
        foreach (var e in onScreen.ToEntityArray(Allocator.Temp)) {
            var at = em.GetComponentData<Translation>(e).Value;
            if (!NearGuest(at, out var guest)) continue;
            var c = em.GetComponentData<CheckOnScreen>(e);
            // Where it is for player 1, and how far from their camera. What is too far gets no name or health bar, in any view.
            var camera = c.IsOnScreen ? null : Views.Of(guest)?.Camera;
            if (camera != null) {
                var seen = camera.WorldToScreenPoint(at);
                c.ScreenPosition = new float3(seen.x - camera.pixelRect.x, seen.y - camera.pixelRect.y, seen.z); // from the corner of the view
            }
            c.IsOnScreen = c.HasLineOfSight = true;
            em.SetComponentData(e, c);
        }
    }
    /// Models and flames that are out of player 1's view, or behind something there, count as hidden.
    /// There are thousands, and to ask for each by itself took longer than all of the game's own systems. In memory they lie in chunks,
    /// one after the other in the order of the list, so it is enough to ask where each chunk begins.
    private static unsafe void Uncover() {
        if (!Session.InGame || Session.Count < 2) return;
        var em = Session.World.EntityManager;
        int guests = 0;
        var near = stackalloc float2[4];
        foreach (var p in Session.Players) if (p != null && p.Slot > 0 && p.HasPosition) near[guests++] = p.Position.xz;
        if (guests == 0) return;
        occluded.CompleteDependency();
        var chunks = occluded.ToArchetypeChunkArray(Allocator.Temp);
        var all = occluded.ToEntityArray(Allocator.Temp);
        var chunk = (ArchetypeChunk*)chunks.m_Buffer;
        var first = (Entity*)all.m_Buffer;
        var seenType = Ecs.Type<Unity.Rendering.OcclusionCulling>().TypeIndex; var placeType = Ecs.Type<LocalToWorld>().TypeIndex;
        int left = all.Length, count = chunks.Length;
        for (int c = 0; c < count && left > 0; c++) {
            int n = math.min(chunk[c].Count, left);
            var seen = (Unity.Rendering.OcclusionCulling*)em.GetComponentDataRawRO(*first, seenType);
            var place = (LocalToWorld*)em.GetComponentDataRawRO(*first, placeType);
            bool changed = false;
            for (int i = 0; i < n; i++) {
                if (seen[i].Visible) continue;
                float x = place[i].Value.c3.x, z = place[i].Value.c3.z;
                for (int g = 0; g < guests; g++) {
                    float dx = x - near[g].x, dz = z - near[g].y;
                    if (dx * dx + dz * dz >= Range * Range) continue;
                    if (!changed) { changed = true; em.GetComponentDataRawRW(*first, seenType); } // notes that the chunk has changed
                    seen[i].Visible = true;
                    break;
                }
            }
            first += n; left -= n;
        }
    }
    // Flames, smoke and the like are switched off further than 46 m from player 1.
    private static bool CullFar() => !Spread;
    // And new particles only appear within 64 m of player 1, if there is one.
    private static void Everywhere(out (Entity, Entity) __state) { __state = Spread && Turn.Now == null ? Turn.HideCharacter() : default; }
    private static void AfterEverywhere((Entity, Entity) __state) { if (__state != default) Turn.ShowCharacter(__state); }
    // Nor do effects ask for particles further than that from player 1's camera. No distance to "not a number" is too far.
    private static void FromNowhere(out float3 __state) {
        __state = default;
        if (!Spread || planes.IsEmpty) return;
        var e = planes.GetSingletonEntity();
        var em = Session.World.EntityManager;
        if (!em.HasComponent<HybridCameraData>(e)) return;
        var c = em.GetComponentData<HybridCameraData>(e);
        __state = c.Position; c.Position = float.NaN;
        em.SetComponentData(e, c);
    }
    private static void FromSomewhere(float3 __state) {
        if (math.all(__state == float3.zero) || planes.IsEmpty) return;
        var e = planes.GetSingletonEntity();
        var em = Session.World.EntityManager;
        var c = em.GetComponentData<HybridCameraData>(e);
        c.Position = __state;
        em.SetComponentData(e, c);
    }
    private static bool Spread {
        get {
            var one = Session.Players[0];
            if (!Session.InGame || one == null) return false;
            foreach (var p in Session.Players) if (p != null && p.Slot > 0 && p.HasPosition && math.distance(p.Position.xz, one.Position.xz) > 15) return true;
            return false;
        }
    }

    private static bool NearGuest(float3 at, out Player nearest) {
        nearest = null;
        float best = Range * Range;
        foreach (var p in Session.Players) {
            if (p == null || p.Slot == 0 || !p.HasPosition) continue;
            float d = math.lengthsq((at - p.Position).xz);
            if (d < best) { best = d; nearest = p; }
        }
        return nearest != null;
    }
}
