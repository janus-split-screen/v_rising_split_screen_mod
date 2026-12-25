using System;
using System.Collections.Generic;
using ProjectM.Network;
using Unity.Collections;
using Unity.Entities;

namespace SplitScreen.Client;

/// What a client tells the server besides its input are events: "use this item", "I give up", and so on. A guest's go through
/// the mod's own connection, and arrive as coming from that guest.
public static class Events {
    private static EntityQuery outgoing;
    public static readonly List<string> Sent = new(); // for tests
    public static void Install(World w) => outgoing = w.EntityManager.Query(Ecs.Type<SendNetworkEventTag>(), Ecs.Type<NetworkEventType>());

    public static void Send<T>(Player p, T v) where T : unmanaged => Send(p, Ecs.Type<T>(), Ecs.Type<T>().IsZeroSized ? Array.Empty<byte>() : Ecs.Raw(v));

    public static void Send(Player p, ComponentType type, byte[] data) => Link.Send(Msg.Event, w => {
        w.Write((byte)p.Slot);
        w.Write(Ecs.Info(type).StableTypeHash);
        w.Write((ushort)data.Length);
        w.Write(data);
    });

    /// Does something with the game's own code, and what that would have told the server counts as said by the guest.
    public static void Catch(Player p, Action what) {
        var before = new HashSet<Entity>();
        foreach (var e in outgoing.ToEntityArray(Allocator.Temp)) before.Add(e);
        try { what(); } finally { Forward(p, before); }
    }

    /// Takes what is about to be sent to the server, and sends it as the guest's.
    public static void Forward(Player p, HashSet<Entity> except = null) {
        if (outgoing.IsEmpty) return;
        var em = Session.World.EntityManager;
        foreach (var e in outgoing.ToEntityArray(Allocator.Temp)) {
            if (except != null && except.Contains(e)) continue;
            var types = em.GetComponentTypes(e);
            bool sent = false;
            for (int i = 0; i < types.Length; i++) {
                var t = types[i];
                if (t.TypeIndex == Ecs.Type<SendNetworkEventTag>().TypeIndex || t.TypeIndex == Ecs.Type<NetworkEventType>().TypeIndex || t.TypeIndex == Ecs.Type<Simulate>().TypeIndex) continue;
                Send(p, t, em.Bytes(e, t));
                Sent.Add(t.ToString());
                sent = true;
            }
            if (sent) em.DestroyEntity(e);
        }
    }
}
