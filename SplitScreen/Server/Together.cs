using ProjectM;
using ProjectM.Network;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace SplitScreen.Server;

/// Whoever dies before they have a coffin of their own wakes up in any of the starting crypts, far from the others. Friends on one
/// couch go on together: they are brought to somebody who is on their feet and not in a fight.
public static class Together {
    private class Fate { public bool Died, Crypt; public float Up; public float3 At; public int Moves; }
    private static readonly Fate[] fates = { new(), new(), new(), new() };
    private static float next;

    public static void Tick() {
        if (Time.unscaledTime < next) return;
        next = Time.unscaledTime + 0.25f;
        var em = Guests.World.EntityManager;
        for (int i = 0; i < 4; i++) {
            var f = fates[i];
            var me = Cheats.Body(i);
            if (me == Entity.Null) { fates[i] = new Fate(); continue; }
            if (Cheats.Dead(me)) { if (!f.Died) fates[i] = new Fate { Died = true }; continue; }
            if (!f.Died) continue;
            if (Guests.ClimbingOut(me)) f.Crypt = true;
            if (!Standing(me)) { f.Up = 0; continue; }
            var at = em.GetComponentData<Translation>(me).Value;
            if (f.Up == 0) { f.Up = Time.unscaledTime; f.At = at; }
            float up = Time.unscaledTime - f.Up;
            // They have a place of their own, or have set out by themselves, or it has been long enough.
            if (!f.Crypt && up > 2 || f.Moves == 0 && math.distance(at, f.At) > 15 || up > 60 || f.Moves > 0 && up > 5) { f.Died = false; continue; }
            if (!f.Crypt || up < 0.7f || f.Moves > 0 && math.distance(at, f.At) > 15) continue; // the end of the rising can put them back once
            for (int k = 0; k < 4; k++) {
                var other = k == i ? Entity.Null : Cheats.Body(k);
                if (other == Entity.Null || Cheats.Dead(other) || !Standing(other) || Guests.HasBuff(other, "Buff_InCombat")) continue;
                var there = em.GetComponentData<Translation>(other).Value;
                if (math.distance(there, at) < 30) { f.Died = false; break; }
                Guests.Move(me, there + new float3(1.5f, 0, -1.5f));
                if (f.Moves++ == 0) { f.Up = Time.unscaledTime; Plugin.Logger.LogInfo($"Player {i + 1} is back, beside player {k + 1}"); }
                break;
            }
        }
    }
    private static bool Standing(Entity e) => !Guests.Asleep(e) && !Guests.Hidden(e) && !Guests.ClimbingOut(e);
}
