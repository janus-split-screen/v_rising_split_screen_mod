using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using ProjectM.Network;
using Unity.Collections;
using Unity.Entities;

namespace SplitScreen;

public static class Ecs {
    public static World Find(string name) {
        foreach (var w in World.s_AllWorlds) if (w.IsCreated && w.Name == name) return w;
        return null;
    }
    public static ComponentType Type<T>() => new(Il2CppType.Of<T>());

    /// Adds or sets a component by its raw bytes, so it works for types the game never uses in a generic call.
    public static unsafe void Put<T>(this EntityManager em, Entity e, T v) where T : unmanaged {
        var t = Type<T>();
        em.AddComponent(e, t);
        if (!t.IsZeroSized) *(T*)em.GetComponentDataRawRW(e, t.TypeIndex) = v;
    }
    public static EntityQuery Query(this EntityManager em, params ComponentType[] types) => em.CreateEntityQuery(types);
    /// Includes the components that systems keep on themselves.
    public static EntityQuery SystemQuery<T>(this EntityManager em) {
        var b = new EntityQueryBuilder(Allocator.Temp);
        b.AddAll(Type<T>());
        b.WithOptions(EntityQueryOptions.IncludeSystems);
        return em.CreateEntityQuery(ref b);
    }
    /// The raw bytes of a component; empty for a tag.
    // Beware of every method that returns a reference: the interop layer gives one to a copy, which is wrong to read and lost to write.
    public static unsafe TypeManager.TypeInfo Info(ComponentType t) => TypeManager.GetTypeInfoPointer()[t.TypeIndex.Index];
    public static unsafe byte[] Bytes(this EntityManager em, Entity e, ComponentType t) {
        if (t.IsZeroSized) return Array.Empty<byte>();
        var b = new byte[Info(t).TypeSize];
        System.Runtime.InteropServices.Marshal.Copy((IntPtr)em.GetComponentDataRawRO(e, t.TypeIndex), b, 0, b.Length);
        return b;
    }
    public static unsafe void PutBytes(this EntityManager em, Entity e, ComponentType t, byte[] b) {
        em.AddComponent(e, t);
        if (t.IsZeroSized) return;
        int size = Info(t).TypeSize;
        if (b.Length > size || b.Length + 8 <= size) throw new ArgumentException("size of " + t); // ours may lack the padding at the end
        System.Runtime.InteropServices.Marshal.Copy(b, 0, (IntPtr)em.GetComponentDataRawRW(e, t.TypeIndex), b.Length);
    }
    public static unsafe byte[] Raw<T>(T v) where T : unmanaged { var b = new byte[sizeof(T)]; fixed (byte* p = b) *(T*)p = v; return b; }
    public static unsafe T FromRaw<T>(byte[] b) where T : unmanaged { fixed (byte* p = b) return *(T*)p; }
    public static SystemHandle FindUnmanaged(World w, string name) {
        var all = w.Unmanaged.GetAllSystems(Allocator.Temp);
        for (int i = 0; i < all.Length; i++) if (w.Unmanaged.GetTypeOfSystem(all[i])?.Name == name) return all[i];
        return default;
    }
    public static bool Alive(this EntityManager em, Entity e) => e != Entity.Null && em.Exists(e);
}

/// Runs code of ours at an exact place in the order of the game's systems. Most systems are Burst code, which can't be patched,
/// and a group refuses to grow, so a system that is only for debugging gives its place in the group to ours. Ours is a class of
/// the game that the game never uses.
public static class Carrier {
    private static readonly Dictionary<IntPtr, Action> actions = new();
    private static bool patched;

    public static unsafe bool Install(World w, string group, string victim, string after, Action run) {
        if (!patched) {
            Plugin.Patches.Patch(AccessTools.Method(typeof(ShowNetworkInterpolationSystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Carrier), nameof(Run)));
            patched = true;
        }
        foreach (var s in w.Systems) {
            var g = s.TryCast<ComponentSystemGroup>();
            if (g == null || g.GetIl2CppType().Name != group) continue;
            var managed = g.m_managedSystemsToUpdate;
            var unmanaged = g.m_UnmanagedSystemsToUpdate;
            var order = g.m_MasterUpdateList;
            int from = -1, to = -1, slot = -1;
            for (int i = 0; i < order.Length; i++) {
                var u = order[i];
                string n = u.IsManaged ? managed[u.Index].GetIl2CppType().Name : w.Unmanaged.GetTypeOfSystem(unmanaged[u.Index])?.Name;
                if (n == victim && u.IsManaged) { from = i; slot = u.Index; }
                if (n == after) to = i;
            }
            if (from < 0 || to < 0) { Plugin.Logger.LogError($"No place in {group}: {victim} {from}, {after} {to}"); return false; }
            var sys = w.CreateSystemManaged<ShowNetworkInterpolationSystem>();
            var state = sys.m_StatePtr;
            // The game remembers for each system whether it has anything to do, in a list parallel to the order. Ours takes over
            // the note of the system it replaces, or it would be skipped for as long as that one had nothing to do.
            var notes = g.m_SystemToWorldSystemState;
            state->WorldSystemStateIndex = managed[slot].m_StatePtr->WorldSystemStateIndex;
            var note = w.Unmanaged.GetWorldSystemState(state->WorldSystemStateIndex);
            note->Enabled = true;
            note->ShouldRunSystemState = ShouldRunSystemState.Yes;
            ((int*)&state->m_RequiredEntityQueries)[2] = 0; // it would only run when its debug setting exists
            state->RequireMatchingQueriesForUpdate = false;
            actions[sys.Pointer] = run;
            managed[slot] = sys;
            var moved = order[from];
            int movedNote = notes[from], at = from > to ? to + 1 : to;
            for (int i = from; i > at; i--) { order[i] = order[i - 1]; notes[i] = notes[i - 1]; }
            for (int i = from; i < at; i++) { order[i] = order[i + 1]; notes[i] = notes[i + 1]; }
            order[at] = moved; notes[at] = movedNote;
            return true;
        }
        Plugin.Logger.LogError("No system group " + group);
        return false;
    }
    private static bool Run(ShowNetworkInterpolationSystem __instance) {
        if (!actions.TryGetValue(__instance.Pointer, out var a)) return true;
        Plugin.Try("carrier", a);
        return false;
    }
}
