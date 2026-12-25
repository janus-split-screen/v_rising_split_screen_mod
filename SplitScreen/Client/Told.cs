using System.Collections.Generic;
using System.IO;
using ProjectM;
using ProjectM.Network;
using ProjectM.Terrain;
using ProjectM.UI;
using Unity.Collections;
using Unity.Entities;

namespace SplitScreen.Client;

/// What the server told a guest. The game's systems react to such a message in the frame it arrives, and take it as meant for player 1.
/// So a guest's are put there only for the length of their turn, and only for the systems below; player 1's are out of sight meanwhile.
public static class Told {
    private static readonly List<(int slot, ComponentType type, byte[] data)> waiting = new();
    private static readonly List<Entity> shown = new(), hidden = new();
    private static readonly List<SystemBase> readers = new();
    private static EntityQuery received;
    private static World world;
    public static readonly List<string> Seen = new(); // for tests

    public static void Install(World w) {
        waiting.Clear(); shown.Clear(); hidden.Clear(); readers.Clear();
        world = w;
        received = w.EntityManager.Query(Ecs.Type<ReceiveNetworkEventTag>());
    }

    public static void Take(int slot, BinaryReader r) {
        var type = TypeManager.GetTypeIndexFromStableTypeHash(r.ReadUInt64());
        var data = r.ReadBytes(r.ReadUInt16());
        if (type == TypeIndex.Null || Session.Players[slot] == null || waiting.Count > 200) return;
        waiting.Add((slot, ComponentType.FromTypeIndex(type), data));
    }

    // Those that keep a list of what a player has found and done, or give a sign that something didn't work.
    private static void Find() {
        void Add(SystemBase s) { if (s != null) readers.Add(s); }
        Add(world.GetExistingSystemManaged<DiscoveredMapZonesClientSystem>());
        Add(world.GetExistingSystemManaged<RevealDiscoveredMapZonePresentationSystem>());
        Add(world.GetExistingSystemManaged<ClaimedAchievementsClientSystem>());
        Add(world.GetExistingSystemManaged<HandleClientActionResponseSystem>());
        Add(world.GetExistingSystemManaged<HandleJewelEquippedResponseSystem>());
        Add(world.GetExistingSystemManaged<GetVBloodsPositionResponseSystem>());
    }

    /// In the player's turn, before the systems of their HUD.
    public static void Begin(Player p) {
        if (world == null || waiting.Count == 0 || !waiting.Exists(m => m.slot == p.Slot)) return;
        readers.Clear(); Find(); // in this turn some of them are the guest's own, and go when the guest leaves
        var em = world.EntityManager;
        foreach (var e in received.ToEntityArray(Allocator.Temp)) { em.AddComponent(e, Ecs.Type<Disabled>()); hidden.Add(e); }
        for (int i = 0; i < waiting.Count; i++) {
            if (waiting[i].slot != p.Slot) continue;
            if (waiting[i].type.TypeIndex == Ecs.Type<RevealedMapEvent>().TypeIndex) { var m = waiting[i].data; waiting.RemoveAt(i--); Plugin.Try("map", () => Map(em, m)); continue; }
            var e = em.CreateEntity();
            shown.Add(e);
            em.PutBytes(e, waiting[i].type, waiting[i].data);
            em.AddComponent(e, Ecs.Type<ReceiveNetworkEventTag>());
            if (Seen.Count < 1000) Seen.Add(p.Slot + " " + waiting[i].type);
            waiting.RemoveAt(i--);
        }
        foreach (var s in readers) Plugin.Try(s.GetIl2CppType().Name, s.Update);
    }
    /// The game keeps one picture of what has been seen of each map. What any of the players has seen is on it for all of them.
    private static void Map(EntityManager em, byte[] data) {
        int head = System.Runtime.CompilerServices.Unsafe.SizeOf<WorldZoneId>();
        foreach (var e in em.Query(Ecs.Type<RevealedMap_Client>(), Ecs.Type<WorldZoneId>()).ToEntityArray(Allocator.Temp)) {
            var zone = Ecs.Raw(em.GetComponentData<WorldZoneId>(e));
            bool same = true;
            for (int i = 0; i < head && same; i++) same = zone[i] == data[i];
            if (!same) continue;
            var picture = em.GetBuffer<RevealedMap_Client>(e);
            for (int i = head; i < data.Length; i++)
                for (int k = 0; k < 8; k++) { int at = (i - head) * 8 + k; if ((data[i] >> k & 1) != 0 && at < picture.Length) picture[at] = new RevealedMap_Client { Pixel = 255 }; }
        }
    }
    /// What only its owner is sent. Put in again all the time, as an update of the character brings the old number back.
    public static void Keep() {
        var em = Session.World.EntityManager;
        foreach (var p in Session.Players) {
            if (p == null || p.Slot == 0 || p.Blood < 0) continue;
            if (em.Alive(p.Character) && em.HasComponent<Blood>(p.Character)) {
                var b = em.GetComponentData<Blood>(p.Character);
                if (b.Value != p.Blood) { b.Value = p.Blood; em.SetComponentData(p.Character, b); }
            }
            if (em.Alive(p.User) && em.HasComponent<CurrentWorldRegion>(p.User)) {
                var r = em.GetComponentData<CurrentWorldRegion>(p.User);
                if ((int)r.CurrentRegion != p.Region.now) em.SetComponentData(p.User, new CurrentWorldRegion { CurrentRegion = (WorldRegionType)p.Region.now, LastValidRegion = (WorldRegionType)p.Region.last });
            }
        }
    }
    public static void End() {
        if (shown.Count == 0 && hidden.Count == 0) return;
        var em = world.EntityManager;
        foreach (var e in shown) if (em.Exists(e)) em.DestroyEntity(e);
        foreach (var e in hidden) if (em.Exists(e)) em.RemoveComponent(e, Ecs.Type<Disabled>());
        shown.Clear(); hidden.Clear();
    }
}
