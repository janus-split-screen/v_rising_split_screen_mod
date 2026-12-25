using System.Collections.Generic;
using HarmonyLib;
using ProjectM;
using ProjectM.Network;
using Unity.Collections;
using Unity.Entities;

namespace SplitScreen.Server;

/// What the server tells one player: "you can't do that", "you have found this place", "you have unlocked this". It would go over
/// a connection that a guest doesn't have, so it takes the mod's own to the client, which shows it as the guest's.
public static class Told {
    private static EntityQuery one, many;
    private static World world;

    public static void Init() =>
        Plugin.Patches.Patch(AccessTools.Method(typeof(SerializeAndSendServerEventsSystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Told), nameof(BeforeSend)));

    private static void BeforeSend(SerializeAndSendServerEventsSystem __instance) {
        if (Guests.World == null || !Guests.World.IsCreated || __instance.World == null || !__instance.World.Equals(Guests.World)) return;
        Plugin.Try("told", Pass);
    }

    private static void Pass() {
        var em = Guests.World.EntityManager;
        if (world != Guests.World) { one = em.Query(Ecs.Type<SendEventToUser>()); many = em.Query(Ecs.Type<SendEventToUsers>()); world = Guests.World; }
        if (!one.IsEmpty)
            foreach (var e in one.ToEntityArray(Allocator.Temp)) {
                int to = em.GetComponentData<SendEventToUser>(e).UserIndex;
                foreach (var g in Guests.All) if (g?.Connection != null && g.UserIndex == to) Pass(em, g, e);
            }
        if (!many.IsEmpty)
            foreach (var e in many.ToEntityArray(Allocator.Temp)) {
                var to = em.Bytes(e, Ecs.Type<SendEventToUsers>()); // one bit for each user
                foreach (var g in Guests.All) if (g?.Connection != null && g.UserIndex / 8 < to.Length && (to[g.UserIndex / 8] >> g.UserIndex % 8 & 1) != 0) Pass(em, g, e);
            }
    }

    private static void Pass(EntityManager em, Guest g, Entity e) {
        var types = em.GetComponentTypes(e);
        for (int i = 0; i < types.Length; i++) {
            var t = types[i];
            if (t.IsBuffer || t.IsManagedComponent || t.IsSharedComponent || not.Contains(t.ToString().Replace(" [ReadOnly]", ""))) continue;
            if (t.TypeIndex == Ecs.Type<RevealedMapEvent>().TypeIndex) { Map(em, g, e, t); continue; }
            var data = em.Bytes(e, t);
            if (data.Length > 8000) continue;
            Link.Send(Msg.Told, w => { w.Write((byte)g.Slot); w.Write(Ecs.Info(t).StableTypeHash); w.Write((ushort)data.Length); w.Write(data); });
        }
    }
    /// This one only points at what it says: which map, and one bit for each part of it that the player has seen.
    private static unsafe void Map(EntityManager em, Guest g, Entity e, ComponentType t) {
        var m = (RevealedMapEvent*)em.GetComponentDataRawRO(e, t.TypeIndex);
        int n = m->RevealedElementList.Length;
        if (n <= 0 || n > 40000) return;
        var zone = Ecs.Raw(m->WorldZoneId);
        var seen = new byte[n];
        System.Runtime.InteropServices.Marshal.Copy((System.IntPtr)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(m->RevealedElementList), seen, 0, n);
        Link.Send(Msg.Told, w => { w.Write((byte)g.Slot); w.Write(Ecs.Info(t).StableTypeHash); w.Write((ushort)(zone.Length + n)); w.Write(zone); w.Write(seen); });
    }
    private static readonly HashSet<string> not = new() {
        "ProjectM.Network.SendEventToUser", "ProjectM.Network.SendEventToUsers", "ProjectM.Network.SendNetworkEventTag", "ProjectM.Network.NetworkEventType", "Unity.Entities.Simulate",
        "ProjectM.Network.SetLocalUserIndexEvent", "ProjectM.Network.StatusChangedEvent", "ProjectM.Network.ServerDebugErrorEvent", "ProjectM.Network.UserInfoSyncEvent",
    };
}
