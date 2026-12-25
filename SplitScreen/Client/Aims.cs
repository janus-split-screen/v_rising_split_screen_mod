using System.Collections.Generic;
using ProjectM;
using ProjectM.Network;
using ProjectM.Shared;
using Unity.Collections;
using Unity.Entities;

namespace SplitScreen.Client;

/// While a button is held the game shows on the ground where an ability will go, and lets go of it with the button. It does both only
/// for the player at this screen (AbilityStartCastingSystem_Client). A guest's own aiming step (see Aiming) already knows what they
/// are preparing; this shows it, and keeps the button from the server until it is let go.
public static class Aims {
    private sealed class Shown { public Entity Preview, Ability; }
    private static readonly Dictionary<Player, Shown> shown = new();
    private static readonly SyncedButtonInputAction[] preparing = new SyncedButtonInputAction[4];

    /// The buttons as the server should hear of them.
    public static SyncedButtonInputAction Step(Player p, SyncedButtonInputAction pressed, bool busy) {
        var em = Session.World.EntityManager;
        var input = Ecs.Type<EntityAbilityInput>();
        if (!em.Alive(p.User) || !em.HasComponent(p.User, input)) return pressed;
        var a = em.GetComponentData<EntityAbilityInput>(p.User);
        ref var was = ref preparing[p.Slot];
        var group = busy || p.Dead || p.Down || p.Asleep ? Entity.Null : a.PrepareCastGroup;
        if (group != Entity.Null) {
            was = a.CastInput.ToSyncedButtonInputAction();
            pressed &= ~was;
        } else if (was != 0) {
            // Called off by something else, there is nothing to cast.
            if (!busy && a.QueuedCastGroup != Entity.Null) pressed |= was;
            was = 0;
        }
        Plugin.Try("aim preview", () => Show(em, p, group));
        return pressed;
    }

    private static void Show(EntityManager em, Player p, Entity group) {
        if (!shown.TryGetValue(p, out var s)) s = shown[p] = new Shown();
        var ability = Entity.Null; bool casting = false;
        if (group != Entity.Null) ability = First(em, group);
        else if (em.Alive(p.Character) && em.HasComponent<AbilityBar_Shared>(p.Character)) {
            var bar = em.GetComponentData<AbilityBar_Shared>(p.Character);
            casting = bar.IsCasting();
            if (casting) ability = bar.CastAbility._Entity;
        }
        AbilityCastAimPreview how = default;
        if (!em.Alive(ability) || !em.HasComponent<AbilityCastAimPreview>(ability)) ability = Entity.Null;
        else {
            how = em.GetComponentData<AbilityCastAimPreview>(ability);
            if (casting && (how.KillOnCast || how.ShowForNonLocal)) ability = Entity.Null; // the game shows the latter to everybody
        }
        if (ability == s.Ability) return;
        if (em.Alive(s.Preview)) DestroyUtility.Destroy(em, s.Preview);
        s.Ability = ability; s.Preview = Entity.Null;
        if (ability == Entity.Null) return;

        var prefabs = Session.World.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabLookupMap;
        if (!prefabs.TryGetValueWithoutLogging(how.AimPreviewPrefab, out var prefab) || !em.Alive(prefab)) return;
        var target = how.SpecificAimPreviewTarget;
        if (target.GuidHash == 0 && em.HasBuffer<AbilitySpawnPrefabOnCast>(ability)) {
            var spawns = em.GetBuffer<AbilitySpawnPrefabOnCast>(ability);
            if (spawns.Length > 0) target = spawns[0].SpawnPrefab;
        }
        var of = Entity.Null;
        if (target.GuidHash != 0) prefabs.TryGetValueWithoutLogging(target, out of);
        var e = s.Preview = em.Instantiate(prefab);
        em.SetComponentData(e, new AimPreview { Ability = ability, Target = of });
        em.Put(e, new EntityOwner { Owner = p.Character });
        if (how.KillOnCast) em.AddComponent(e, Ecs.Type<AimPreviewKillOnCast>());
        if (how.Radius != -1) em.Put(e, new AimPreviewOverrideRadius { Radius = how.Radius });
        if (how.Length != -1) em.Put(e, new AimPreviewOverrideLength { Length = how.Length });
        if (how.ConeAngle != -1) em.Put(e, new AimPreviewOverrideConeAngle { ConeAngle = how.ConeAngle });
        if (how.QuadSize.x != -1) em.Put(e, new AimPreviewOverrideQuadSize { QuadSize = how.QuadSize });
    }

    /// What a group of abilities, such as the strokes of a sword, would do next.
    private static Entity First(EntityManager em, Entity group) =>
        AbilityStartCastingSystem_Client.TryGetCurrentAbilityEntities(ref em, ref group, out var ability) ? ability : Entity.Null;

    public static void Forget(Player p) {
        preparing[p.Slot] = 0;
        if (shown.Remove(p, out var s) && Session.World is { IsCreated: true } w && w.EntityManager.Alive(s.Preview)) DestroyUtility.Destroy(w.EntityManager, s.Preview);
    }
    public static void Install() { shown.Clear(); System.Array.Clear(preparing); }
}
