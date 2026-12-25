using System.Collections.Generic;
using ProjectM;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace SplitScreen.Client;

/// When a vampire goes through a gate, the game darkens the screen, moves them, and stays dark until the land there has loaded; they can't
/// move meanwhile. It works out how dark for everybody, but shows only its own player's. Here is that of the guests, each in their part.
public static class Blackout {
    private static readonly Dictionary<Player, CanvasGroup> covers = new();
    private static readonly Dictionary<Player, float> dark = new();
    private static EntityQuery fades;
    private static World of;

    /// How dark it is for them, 0 to 1. Player 1's is known too: in a shared view the other one goes on seeing.
    public static float Of(Player p) => dark.TryGetValue(p, out var d) ? d : 0;

    public static void Tick() {
        dark.Clear();
        if (!Session.InGame || Session.World == null || !Session.World.IsCreated) { Remove(); return; }
        var em = Session.World.EntityManager;
        if (of != Session.World) { of = Session.World; fades = em.Query(Ecs.Type<FadeToBlack>(), Ecs.Type<EntityOwner>()); }
        if (!fades.IsEmpty) foreach (var e in fades.ToEntityArray(Allocator.Temp)) {
            var whose = em.GetComponentData<EntityOwner>(e).Owner;
            foreach (var p in Session.Players)
                if (p != null && (whose == p.Character || whose == p.User)) dark[p] = Mathf.Max(Of(p), em.GetComponentData<FadeToBlack>(e).CurrentValue, 0.001f);
        }
        foreach (var p in Session.Players) {
            if (p == null || p.Slot == 0) continue;
            covers.TryGetValue(p, out var c);
            float d = Of(p);
            if (d == 0) { if (c != null) Object.Destroy(c.gameObject); covers.Remove(p); continue; }
            if (c == null) {
                var f = Hud.NewFrame(Look.Canvas);
                f.SetAsFirstSibling(); // below the mod's messages
                Look.Fill(f, null, Color.black);
                c = covers[p] = f.gameObject.AddComponent<CanvasGroup>();
            }
            Hud.Place(c.GetComponent<RectTransform>(), Hud.AreaOf(p));
            c.alpha = d;
        }
    }
    public static void Forget(Player p) { if (covers.Remove(p, out var c) && c != null) Object.Destroy(c.gameObject); }
    private static void Remove() { foreach (var c in covers.Values) if (c != null) Object.Destroy(c.gameObject); covers.Clear(); }
}
