using ProjectM;
using ProjectM.Network;
using ProjectM.Shared;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace SplitScreen.Client;

/// Which thing a player would use is found by the client, for the character that carries the mark LocalControlled.
/// A few times a second the mark is lent to a guest's character and the game's own system runs once more.
public static class Interact {
    private static SystemHandle system;
    private static float next;
    private static int turn;

    public static void Install(World w) { system = Ecs.FindUnmanaged(w, "InteractSystemClient"); if (system == default) Plugin.Logger.LogError("no InteractSystemClient"); }

    public static void Tick() {
        if (Time.unscaledTime < next || system == default) return;
        var em = Session.World.EntityManager;
        var host = Session.Players[0].Character;
        var mark = Ecs.Type<LocalControlled>();
        if (!em.HasComponent(host, mark)) return; // player 1 controls something else now
        Player p = null;
        for (int i = 0; i < 4 && p == null; i++) { turn = turn % 3 + 1; var q = Session.Players[turn]; if (q != null && q.HasPosition && q.State == State.Playing) p = q; }
        if (p == null) return;
        next = Time.unscaledTime + 0.1f / (Session.Count - 1);
        var at = p.Position + p.Facing * 0.7f;
        em.SetComponentData(p.Character, new EntityAimData { AimPosition = at, AimPositionPlane = at, ProjectileAimPosition = at });
        em.RemoveComponent(host, mark);
        em.AddComponent(p.Character, mark);
        try {
            system.Update(Session.World.Unmanaged);
            var found = em.GetComponentData<Interactor>(p.Character);
            p.Target = found.Target; p.TargetId = found.TargetNetworkId; p.TargetAbility = found.InteractAbilityGuid;
        } finally {
            em.RemoveComponent(p.Character, mark);
            em.AddComponent(host, mark);
        }
    }
}
