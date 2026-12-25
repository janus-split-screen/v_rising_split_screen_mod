using HarmonyLib;
using ProjectM;
using ProjectM.Network;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace SplitScreen.Server;

/// Makes the server send player 1's client everything that the guests are to see, as well as what player 1 sees.
public static class Reach {
    private static EntityQuery owned;
    private static TypeIndex mask;

    public static void Init() =>
        Plugin.Patches.Patch(AccessTools.Method(typeof(UserActivityGridSystem), "OnUpdate"), postfix: new HarmonyMethod(typeof(Reach), nameof(AfterGrid)));

    public static bool Install(World w) {
        owned = w.EntityManager.Query(Ecs.Type<SyncToUserBitMask>());
        mask = Ecs.Type<SyncToUserBitMask>().TypeIndex;
        // After all systems that decide who gets what, before the one that picks what to send.
        return Carrier.Install(w, "SerializeGroup", "NetworkProfilerSystem", "SyncMapIconsSystem", ShareOwned);
    }

    private static int GuestBits() {
        int bits = 0;
        foreach (var g in Guests.All) if (g != null && g.ConnectedIndex >= 0) bits |= 1 << g.ConnectedIndex;
        return bits;
    }

    /// What is around a place: each cell of the grid knows which users are near it.
    private static unsafe void AfterGrid(UserActivityGridSystem __instance) {
        int guests = GuestBits();
        if (guests == 0) return;
        __instance.Dependency.Complete();
        var cells = __instance._CellsSetLastFrame;
        var grid = (int4*)__instance.GetUserActivityGrid().BitMaskGrid.m_Buffer;
        int host = 1 << Guests.HostConnected;
        for (int i = 0; i < cells.Length; i++) { int c = cells[i]; if ((grid[c].x & guests) != 0) grid[c].x |= host; }
    }

    /// What belongs to somebody: inventories, abilities, quests, hidden characters.
    private static unsafe void ShareOwned() {
        int guests = GuestBits();
        if (guests == 0) return;
        var em = Guests.World.EntityManager;
        owned.CompleteDependency();
        int host = 1 << Guests.HostConnected;
        var all = owned.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < all.Length; i++) {
            int users = *(int*)em.GetComponentDataRawRO(all[i], mask);
            if ((users & guests) != 0 && (users & host) == 0) *(int*)em.GetComponentDataRawRW(all[i], mask) = users | host;
        }
    }
}
