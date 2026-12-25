using System.Collections.Generic;
using ProjectM;
using ProjectM.Network;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace SplitScreen.Server;

/// What the help menu can do to the characters.
public static class Cheats {
    private static readonly List<float3>[] trail = { new(), new(), new(), new() };
    private static readonly bool[] bring = new bool[4]; // to the others once they live again
    private static float next;

    internal static Entity User(int slot) => slot == 0 ? Guests.UserOf(Guests.Host) : Guests.All[slot]?.User ?? Entity.Null;
    internal static Entity Body(int slot) {
        var em = Guests.World.EntityManager;
        var u = User(slot);
        var c = em.Alive(u) ? em.GetComponentData<User>(u).LocalCharacter._Entity : Entity.Null;
        return em.Alive(c) && em.HasComponent<Translation>(c) ? c : Entity.Null;
    }
    private static float3 At(Entity e) => Guests.World.EntityManager.GetComponentData<Translation>(e).Value;
    internal static bool Dead(Entity e) => Guests.World.EntityManager.GetComponentData<Health>(e).IsDead;

    /// Where everybody has been, for those who get stuck.
    public static void Tick() {
        if (UnityEngine.Time.unscaledTime < next) return;
        next = UnityEngine.Time.unscaledTime + 1;
        for (int i = 0; i < 4; i++) {
            var c = Body(i);
            if (c == Entity.Null) { if (User(i) == Entity.Null) { trail[i].Clear(); bring[i] = false; } continue; }
            if (Dead(c)) continue;
            if (bring[i]) {
                bring[i] = false;
                for (int k = 0; k < 4; k++) { var o = Body(k); if (k != i && o != Entity.Null && !Dead(o)) { Guests.Move(c, At(o)); break; } }
            }
            var t = trail[i];
            if (t.Count > 0 && math.distance(t[^1], At(c)) < 3) continue;
            t.Add(At(c));
            if (t.Count > 20) t.RemoveAt(0);
        }
    }

    public static void Do(int slot, Cheat what, int target) {
        if (slot > 3 || target > 3) return;
        var me = Body(slot); var other = Body(target);
        if (me == Entity.Null || other == Entity.Null) return;
        Plugin.Logger.LogInfo($"Player {slot + 1}: {what} {target + 1}");
        switch (what) {
            case Cheat.GoTo: if (!Dead(me) && !Dead(other)) Guests.Move(me, At(other)); break;
            case Cheat.BringAll:
                if (Dead(me)) break;
                for (int i = 0; i < 4; i++) { var c = Body(i); if (i != slot && c != Entity.Null && !Dead(c)) Guests.Move(c, At(me)); }
                break;
            case Cheat.Revive: Revive(target, other); break;
            case Cheat.Unstick: Unstick(slot, me); break;
        }
    }

    private static void Revive(int slot, Entity c) {
        var em = Guests.World.EntityManager;
        if (Dead(c)) {
            Events.Raise(User(slot), new CharacterRespawnEvent { SpawnLocationType = SpawnLocationType.Crypt });
            bring[slot] = true;
            return;
        }
        var buffs = em.GetBuffer<BuffBuffer>(c);
        var downs = new List<Entity>();
        for (int i = 0; i < buffs.Length; i++) if (em.Exists(buffs[i].Entity) && em.HasComponent(buffs[i].Entity, Ecs.Type<ReviveCancelBuff>())) downs.Add(buffs[i].Entity);
        // This is all that the game's own function for it does.
        foreach (var b in downs) em.Put(em.CreateEntity(), new DestroyTagEvent { Entity = b, DestroyReason = DestroyReason.Default, DestroyDebugReason = DestroyDebugReason.TryRemoveBuff });
        var h = em.GetComponentData<Health>(c);
        h.Value = math.max(h.Value, h.MaxHealth._Value / 2);
        em.SetComponentData(c, h);
    }

    private static void Unstick(int slot, Entity c) {
        if (Dead(c)) return;
        var t = trail[slot];
        for (int i = t.Count - 1; i >= 0; i--) if (math.distance(t[i], At(c)) > 4) { Guests.Move(c, t[i]); t.RemoveRange(i, t.Count - i); return; }
        for (int k = 0; k < 4; k++) { var o = Body(k); if (k != slot && o != Entity.Null && !Dead(o)) { Guests.Move(c, At(o)); return; } }
    }
}
