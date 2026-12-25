using ProjectM;
using ProjectM.Network;
using ProjectM.Scripting;
using Stunlock.Core;
using Unity.Entities;
using UnityEngine;

namespace SplitScreen.Server;

/// The first quest wants thirty bones from each player, and the nearest skeletons don't have that many for everybody at once. What one
/// finds counts for all who are still at it.
public static class Bones {
    private static readonly PrefabGUID bone = new(1821405450), quest = new(-1770927128), task = new(-1643854004);
    private const int Enough = 30;
    private static readonly int[] had = { -1, -1, -1, -1 };
    private static World world;
    private static ServerScriptMapper scripts;
    private static float next;

    public static void Tick() {
        if (Time.unscaledTime < next) return;
        next = Time.unscaledTime + 0.5f;
        if (world != Guests.World) { world = Guests.World; scripts = world.GetExistingSystemManaged<ServerScriptMapper>(); System.Array.Fill(had, -1); }
        var em = world.EntityManager;
        var bodies = new Entity[4]; var wants = new bool[4]; bool any = false;
        for (int i = 0; i < 4; i++) {
            bodies[i] = Cheats.Body(i);
            wants[i] = bodies[i] != Entity.Null && !Cheats.Dead(bodies[i]) && Wants(em, em.GetComponentData<PlayerCharacter>(bodies[i]).UserEntity);
            any |= wants[i];
        }
        if (!any) { System.Array.Fill(had, -1); return; }
        var game = scripts.GetServerGameManager();
        var found = new int[4]; var has = new int[4];
        for (int i = 0; i < 4; i++) {
            if (bodies[i] == Entity.Null || Cheats.Dead(bodies[i])) { had[i] = -1; continue; }
            has[i] = game.GetInventoryItemCount(bodies[i], bone);
            if (had[i] >= 0 && has[i] > had[i]) found[i] = has[i] - had[i];
            had[i] = has[i];
        }
        for (int i = 0; i < 4; i++) {
            if (!wants[i]) continue;
            int more = 0;
            for (int k = 0; k < 4; k++) if (k != i) more += found[k];
            more = Mathf.Min(more, Enough - has[i]);
            if (more <= 0) continue;
            game.TryAddInventoryItem(bodies[i], bone, more);
            had[i] = game.GetInventoryItemCount(bodies[i], bone); // not a find of theirs
        }
    }

    private static bool Wants(EntityManager em, Entity user) {
        if (!em.Alive(user) || !em.HasComponent<AchievementOwner>(user)) return false;
        var book = em.GetComponentData<AchievementOwner>(user).Entity._Entity;
        if (!em.Alive(book) || !em.HasBuffer<AchievementInProgressElement>(book)) return false;
        if (em.HasBuffer<AchievementClaimedElement>(book)) { var done = em.GetBuffer<AchievementClaimedElement>(book); for (int i = 0; i < done.Length; i++) if (done[i].AchievementPrefabGuid == quest) return false; }
        var tasks = em.GetBuffer<AchievementInProgressElement>(book);
        for (int i = 0; i < tasks.Length; i++) if (tasks[i].AchievementPrefabGuid == task && tasks[i].CompletedAmount >= Enough) return false;
        return true;
    }
}
