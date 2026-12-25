using System;
using System.Collections.Generic;
using System.IO;
using ProjectM;
using ProjectM.Network;
using Unity.Entities;

namespace SplitScreen;

/// What somebody has finished, unlocked and discovered is told to their client in messages of its own, which a guest has no connection
/// for. So the server half of the mod hands over the whole lists of a guest whenever they change, and the client half keeps them.
public static class Progress {
    private class Kind { public Func<EntityManager, Entity, byte[]> Get; public Action<EntityManager, Entity, byte[]> Set; }
    private static Kind Of<T>() where T : unmanaged => new() { Get = Pack<T>, Set = Unpack<T> };
    // The first is on the entity of the journal, the others on that of the progress.
    private static readonly Kind[] kinds = { Of<AchievementClaimedElement>(), Of<UnlockedProgressionElement>(), Of<UnlockedRecipeElement>(), Of<UnlockedBlueprintElement>(),
        Of<UnlockedShapeshiftElement>(), Of<UnlockedMusicTrackElement>(), Of<DiscoveredMapZoneElement>(), new Kind { Get = Pack<UnlockedSpellPointPassives>, Set = Passives } };

    private static unsafe byte[] Pack<T>(EntityManager em, Entity e) where T : unmanaged {
        if (!em.HasBuffer<T>(e)) return null;
        var all = em.GetBuffer<T>(e);
        var b = new byte[all.Length * sizeof(T)];
        fixed (byte* p = b) for (int i = 0; i < all.Length; i++) ((T*)p)[i] = all[i];
        return b;
    }
    private static unsafe void Unpack<T>(EntityManager em, Entity e, byte[] b) where T : unmanaged {
        var all = em.GetBuffer<T>(e);
        all.Clear();
        fixed (byte* p = b) for (int i = 0; i < b.Length / sizeof(T); i++) all.Add(((T*)p)[i]);
    }
    // These name an entity as well, which is another one here than on the server.
    private static void Passives(EntityManager em, Entity e, byte[] b) {
        Unpack<UnlockedSpellPointPassives>(em, e, b);
        var names = em.World.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabLookupMap;
        var all = em.GetBuffer<UnlockedSpellPointPassives>(e);
        for (int i = 0; i < all.Length; i++) { var v = all[i]; if (names.TryGetValue(v.Prefab, out var here)) { v.Entity = here; all[i] = v; } }
    }

    private static Entity On(EntityManager em, Entity user, int kind) {
        if (!em.Alive(user)) return Entity.Null;
        var e = kind == 0 ? em.GetComponentData<AchievementOwner>(user).Entity._Entity : em.GetComponentData<ProgressionMapper>(user).ProgressionEntity._Entity;
        return em.Alive(e) ? e : Entity.Null;
    }
    private static bool Same(byte[] a, byte[] b) => a != null && b != null && a.AsSpan().SequenceEqual(b);

    private static float next;
    private static bool Due() {
        if (UnityEngine.Time.unscaledTime < next) return false;
        next = UnityEngine.Time.unscaledTime + 0.5f;
        return true;
    }

    // ---- on the server ----

    private static readonly Dictionary<(object, int), byte[]> sent = new();
    public static void Send() {
        if (!Due()) return;
        var em = Server.Guests.World.EntityManager;
        foreach (var key in new List<(object, int)>(sent.Keys)) if (Array.IndexOf(Server.Guests.All, key.Item1) < 0) sent.Remove(key);
        foreach (var g in Server.Guests.All) {
            if (g?.Connection == null) continue;
            for (int i = 0; i < kinds.Length; i++) {
                var on = On(em, g.User, i);
                var now = on == Entity.Null ? null : kinds[i].Get(em, on);
                if (now == null || now.Length > 60000 || sent.TryGetValue((g, i), out var before) && Same(before, now)) continue;
                sent[(g, i)] = now;
                int kind = i;
                Link.Send(Msg.Progress, w => { w.Write((byte)g.Slot); w.Write((byte)kind); w.Write(now.Length); w.Write(now); });
            }
        }
    }

    // ---- on the client ----

    private static readonly Dictionary<(int slot, int kind), byte[]> known = new();
    public static void Take(int slot, BinaryReader r) { int kind = r.ReadByte(); known[(slot, kind)] = r.ReadBytes(r.ReadInt32()); next = 0; }
    public static void Forget(int slot) { for (int i = 0; i < kinds.Length; i++) known.Remove((slot, i)); }
    public static void Keep() {
        if (!Due()) return;
        var em = Client.Session.World.EntityManager;
        foreach (var ((slot, kind), want) in known) {
            var p = Client.Session.Players[slot];
            var on = p == null ? Entity.Null : On(em, p.User, kind);
            if (on == Entity.Null) continue;
            var now = kinds[kind].Get(em, on);
            if (now == null || Same(now, want) || kind == 7 && now.Length == want.Length) continue;
            kinds[kind].Set(em, on, want);
        }
    }
}
