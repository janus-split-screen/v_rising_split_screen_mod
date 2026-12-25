using HarmonyLib;
using ProjectM;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace SplitScreen.Server;

/// Quests such as "slay enemies with a bone sword" count for whoever strikes the last blow, and the first places don't have enough enemies
/// for four. What one slays counts for everybody who fights there with them; the game still looks at each one's own conditions.
public static class Kills {
    private const float Near = 60;
    private static World world;
    private static EntityQuery events;

    public static void Init() =>
        Plugin.Patches.Patch(AccessTools.Method(typeof(ProgressAchievementSystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Kills), nameof(Before)));

    private static void Before(ProgressAchievementSystem __instance) {
        if (Guests.World == null || !__instance.World.Equals(Guests.World)) return;
        Plugin.Try("kills", Share);
    }
    private static void Share() {
        var em = Guests.World.EntityManager;
        if (world != Guests.World) { world = Guests.World; events = em.Query(Ecs.Type<ProgressAchievementEventV2>()); }
        if (events.IsEmpty) return;
        foreach (var e in events.ToEntityArray(Allocator.Temp)) {
            var v = em.GetComponentData<ProgressAchievementEventV2>(e);
            if (v.ProgressType != AchievementProgressType.Kill) continue;
            int who = -1; bool body = false;
            for (int i = 0; i < 4; i++) { if (v.User != Entity.Null && v.User == Cheats.User(i)) who = i; else if (v.User != Entity.Null && v.User == Cheats.Body(i)) { who = i; body = true; } }
            if (who < 0) continue;
            var me = Cheats.Body(who);
            if (me == Entity.Null) continue;
            var at = em.GetComponentData<Translation>(me).Value;
            for (int i = 0; i < 4; i++) {
                var other = i == who ? Entity.Null : Cheats.Body(i);
                if (other == Entity.Null || Cheats.Dead(other) || math.distance(em.GetComponentData<Translation>(other).Value, at) > Near) continue;
                v.User = body ? other : Cheats.User(i);
                em.SetComponentData(em.Instantiate(e), v);
            }
        }
    }
}
