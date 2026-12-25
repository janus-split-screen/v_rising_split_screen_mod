using ProjectM;
using ProjectM.Network;
using Unity.Collections;
using Unity.Entities;

namespace SplitScreen.Server;

/// Players who aren't in the same clan are enemies in many worlds, and can't revive each other or share a castle.
public static class Clan {
    private static float asked;

    /// True once the guest is in a clan, or is to stay without one.
    public static bool Share(Guest g) {
        var em = Guests.World.EntityManager;
        var user = em.GetComponentData<User>(g.User);
        if (em.Alive(user.ClanEntity._Entity)) return true;
        var host = Guests.UserOf(Guests.Host);
        if (!em.Alive(host)) return false;
        var clan = em.GetComponentData<User>(host).ClanEntity._Entity;
        if (!em.Alive(clan)) {
            if (UnityEngine.Time.unscaledTime < asked + 3) return false;
            asked = UnityEngine.Time.unscaledTime;
            Events.Raise(host, new ClanEvents_Client.CreateClan_Request { ClanName = new FixedString64Bytes("Split Screen"), ClanMotto = new FixedString64Bytes("") });
            return false;
        }
        TeamUtility.AddUserToClan(em, clan, g.User, ref user, CastleHeartLimitType.User);
        em.SetComponentData(g.User, user);
        ClanUtility.SetCharacterClanName(em, g.User, em.GetComponentData<ClanTeam>(clan).Name);
        Plugin.Logger.LogInfo($"Player {g.Slot + 1} is in player 1's clan now");
        return true;
    }
}
