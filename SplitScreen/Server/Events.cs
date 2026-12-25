using System.Collections.Generic;
using HarmonyLib;
using ProjectM;
using ProjectM.Network;
using Unity.Entities;

namespace SplitScreen.Server;

/// Events that come from a guest, made here instead of by the network. An event that no system takes would stay in the world, and
/// a save that has one in it can't be loaded again. So ours carry the game's mark for received ones, which it cleans up, and
/// whatever is left is removed soon after, and always before a save.
public static class Events {
    private static readonly List<(Entity entity, int frame)> raised = new();

    public static void Init() =>
        Plugin.Patches.Patch(AccessTools.Method(typeof(TriggerPersistenceSaveSystem), "TriggerSave"), prefix: new HarmonyMethod(typeof(Events), nameof(BeforeSave)));

    public static void Raise(Entity user, ComponentType type, byte[] data) => Raise(user, (em, e) => em.PutBytes(e, type, data));
    public static void Raise<T>(Entity user, T v) where T : unmanaged =>
        Raise(user, (em, e) => { if (Ecs.Type<T>().IsZeroSized) em.AddComponent(e, Ecs.Type<T>()); else em.Put(e, v); });

    private static void Raise(Entity user, System.Action<EntityManager, Entity> put) {
        var em = Guests.World.EntityManager;
        var e = em.CreateEntity();
        raised.Add((e, UnityEngine.Time.frameCount));
        put(em, e);
        em.Put(e, new FromCharacter { User = user, Character = em.GetComponentData<User>(user).LocalCharacter._Entity });
        em.AddComponent(e, Ecs.Type<ReceiveNetworkEventTag>());
    }

    public static void Tick() => Clean(10);
    private static void BeforeSave() => Plugin.Try("before save", () => Clean(0));
    private static void Clean(int age) {
        if (raised.Count == 0) return;
        bool here = Guests.World != null && Guests.World.IsCreated;
        for (int i = raised.Count - 1; i >= 0; i--) {
            if (here && UnityEngine.Time.frameCount < raised[i].frame + age) continue;
            if (here && Guests.World.EntityManager.Exists(raised[i].entity)) Guests.World.EntityManager.DestroyEntity(raised[i].entity);
            raised.RemoveAt(i);
        }
    }
}
