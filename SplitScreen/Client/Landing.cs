using HarmonyLib;
using ProjectM;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace SplitScreen.Client;

/// A client finds out by itself how high a character stands, from the ground below. When a guest gets to a far place alone, that ground
/// is still being loaded: they would sink into it, out of sight, for some seconds. So they stay at the height the server has for them
/// until they walk away from where they arrived, or some seconds have passed.
public static class Landing {
    private const float Far = 25, Around = 2, Seconds = 8;

    public static void Init() =>
        Plugin.Patches.Patch(AccessTools.Method(typeof(HeightCorrectionSystem), "OnUpdate"), postfix: new HarmonyMethod(typeof(Landing), nameof(After)));

    public static void Take(Player p, Vector3 at) {
        if (Apart(at, p.Told) > Far) p.LandedAt = Time.unscaledTime;
        p.Told = at;
        if (Time.unscaledTime < p.LandedAt + Seconds && (Apart(at, p.Landed) > Far || Apart(at, p.Landed) < 0.1f)) p.Landed = at;
    }
    private static float Apart(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

    private static EntityQuery tiles;
    private static World of;
    private static bool Solid(EntityManager em, float3 at) {
        if (of != Session.World) { of = Session.World; tiles = em.SystemQuery<ProjectM.Tiles.TileWorldSingleton>(); }
        if (tiles.IsEmpty) return true;
        return tiles.GetSingleton<ProjectM.Tiles.TileWorldSingleton>().GetTileWorld().TryGetGameplayHeight(ref at, out _, false);
    }

    private static void After(HeightCorrectionSystem __instance) {
        if (!Session.InGame || !__instance.World.Equals(Session.World)) return;
        foreach (var p in Session.Players) {
            if (p == null || p.Slot == 0) continue;
            var em = Session.World.EntityManager;
            if (!em.Alive(p.Character) || !em.HasComponent<Height>(p.Character)) continue;
            var at = em.GetComponentData<Translation>(p.Character).Value;
            // As long as there is no ground here yet they stay at the server's height, however far they walk.
            float y = p.Told.y;
            if (Apart(at, p.Told) > Far || Solid(em, at)) {
                if (Time.unscaledTime > p.LandedAt + Seconds || Apart(at, p.Landed) > Around) continue;
                y = p.Landed.y;
            } else p.Afloat = Time.unscaledTime;
            // The height the game found before there was ground stays until they walk, and they fall towards it.
            var h = em.GetComponentData<Height>(p.Character);
            if (math.abs(at.y - y) < 0.05f && math.abs(h.Value - y) < 0.05f) continue;
            at.y = y;
            em.SetComponentData(p.Character, new Translation { Value = at });
            h.Value = at.y; h.LastPosition = at;
            em.SetComponentData(p.Character, h);
        }
    }
}
