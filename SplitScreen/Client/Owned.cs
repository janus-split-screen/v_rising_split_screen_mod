using ProjectM;
using ProjectM.Sequencer;
using Stunlock.Sequencer;
using Unity.Collections;
using Unity.Entities;

namespace SplitScreen.Client;

/// Nearly a third of the game's effects look and sound different, or only show at all, for the player at this screen. Each of them
/// finds out once, as it starts, with a small program of its own: "is the character I belong to the local player's?" For a guest's
/// character the program is changed so that it compares the local player with themselves.
/// 2133 effects ask, all in the same way (game 1.1.13): copy the owner, compare it, get the local player, are they allies?
public static unsafe class Owned {
    private const int Copy = 53, IsLocal = 40, Local = 6, Entity8 = 10;
    public static int Changed;
    private static EntityQuery fresh;
    private static ComponentType program;

    public static void Install(World w) {
        program = Ecs.Type<GraphProgramElement>();
        fresh = w.EntityManager.Query(program, Ecs.Type<RunSetupGraphTag>());
    }

    /// Before the programs of this frame's new effects run.
    public static void Tick() {
        if (!Session.InGame || fresh.IsEmpty) return;
        bool guests = false;
        foreach (var p in Session.Players) if (p != null && p.Slot > 0) guests = true;
        if (!guests) return;
        var em = Session.World.EntityManager;
        fresh.CompleteDependency();
        var all = fresh.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < all.Length; i++) {
            var at = Data(em, all[i], program, out int length);
            if (length < 36) continue;
            var code = (int*)at; // copy type from to | isLocal of result | local to
            if (code[0] != Copy || code[1] != Entity8 || code[4] != IsLocal || code[5] != code[3] || code[7] != Local) continue;
            // The program copies its owner from what the effect hangs on (0), or from whom a buff is on (8). Neither has been filled in yet.
            if (!em.HasComponent<Attach>(all[i])) continue;
            var owner = em.GetComponentData<Attach>(all[i]).Parent;
            if (code[2] != 0) owner = em.Exists(owner) && em.HasComponent<Buff>(owner) ? em.GetComponentData<Buff>(owner).Target : Entity.Null;
            bool theirs = false;
            foreach (var p in Session.Players) if (p != null && p.Slot > 0 && p.Character == owner) theirs = true;
            if (!theirs) continue;
            Changed++;
            int result = code[6], local = code[8];
            code[4] = Local; code[5] = local;
            code[6] = IsLocal; code[7] = local; code[8] = result;
        }
        all.Dispose();
    }

    /// The contents of a dynamic buffer: a pointer, a length and a capacity, with the first elements right behind when there is no pointer.
    private static byte* Data(EntityManager em, Entity e, ComponentType t, out int length) {
        var head = (byte*)em.GetComponentDataRawRW(e, t.TypeIndex);
        length = *(int*)(head + 8);
        var far = *(byte**)head;
        return far != null ? far : head + 16;
    }
}
