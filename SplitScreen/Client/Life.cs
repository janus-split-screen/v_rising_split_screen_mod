using ProjectM;
using ProjectM.Network;
using Unity.Collections;
using Unity.Entities;

namespace SplitScreen.Client;

/// A guest who is down can give up, and one who is dead can come back, with the buttons that the game uses for player 1.
public static class Life {
    private static EntityQuery downs, sleeps;
    private static Stunlock.Core.PrefabGUID coffin;
    private static World world;

    public static void Tick() {
        var em = Session.World.EntityManager;
        if (world != Session.World) { downs = em.Query(Ecs.Type<ReviveCancelBuff>(), Ecs.Type<Buff>()); sleeps = em.Query(Ecs.Type<SpawnSleepingBuff>(), Ecs.Type<Buff>()); world = Session.World; coffin = default; }
        foreach (var p in Session.Players) if (p != null) { p.Down = p.Asleep = false; p.Dead = p.HasPosition && em.HasComponent(p.Character, Ecs.Type<Dead>()); }
        foreach (var e in sleeps.ToEntityArray(Allocator.Temp)) {
            var on = em.GetComponentData<Buff>(e).Target;
            foreach (var p in Session.Players) if (p != null && p.HasPosition && p.Character == on) p.Asleep = true;
        }
        // A new vampire's coffin: the buff for it doesn't carry the mark here.
        if (coffin._Value == 0) {
            var pc = world.GetExistingSystemManaged<PrefabCollectionSystem>();
            foreach (var id in pc._PrefabGuidToEntityMap.GetKeyArray(Allocator.Temp)) if (pc._PrefabLookupMap.GetName(id) == "AB_Interact_CoffinSleeping") { coffin = id; break; }
            if (coffin._Value == 0) coffin._Value = 1; // not found: don't look again
        }
        foreach (var p in Session.Players) {
            if (p == null || !p.HasPosition || p.Asleep || !em.HasComponent<BuffBuffer>(p.Character)) continue;
            var buffs = em.GetBuffer<BuffBuffer>(p.Character);
            for (int i = 0; i < buffs.Length; i++) if (buffs[i].PrefabGuid == coffin) p.Asleep = true;
        }
        // Until player 1 is up there is no HUD for a guest yet, and so no line about waking up.
        foreach (var p in Session.Players)
            if (p != null && p.Slot > 0 && p.Asleep && !Beginning.Waits(p) && !Beginning.Rising && Hud.Of(p) == null) {
                Notices.Say("Press " + Look.Sign(p.Pad, "A") + " to wake up", p, 0.5f);
            }
        foreach (var p in Session.Players) {
            if (p == null || !p.Newcomer || p.NewLooks || !p.HasPosition || p.Asleep || Menus.Owner == p || Mirror.IsOpen(p)) continue;
            // Those who start together are brought together a moment after they rise.
            if (p.UpSince == 0) p.UpSince = UnityEngine.Time.unscaledTime;
            if (UnityEngine.Time.unscaledTime < p.UpSince + 5) continue;
            p.Newcomer = false;
            if (Beginning.Together) continue;
            if (Options.Helper && p.Pad != null && Unity.Mathematics.math.distance(p.Position, Session.Players[0].Position) > 60)
                Notices.Say($"To skip the start of the game: {Look.Sign(p.Pad, "Select")} + {Look.Sign(p.Pad, "Start")}, Go to {Session.Players[0].Title}", p, 20);
        }
        foreach (var e in downs.ToEntityArray(Allocator.Temp)) {
            var on = em.GetComponentData<Buff>(e).Target;
            foreach (var p in Session.Players) if (p != null && p.HasPosition && p.Character == on) { p.Down = !p.Dead; p.DownBy = e; }
        }
        foreach (var p in Session.Players) {
            if (p?.Controls == null || !p.HasPosition) continue;
            // The server doesn't answer when it is asked too early, so it is asked until it does.
            if (!p.Dead) p.Rising = false;
            else if (p.Rising && UnityEngine.Time.unscaledTime > p.NextAsk) { p.NextAsk = UnityEngine.Time.unscaledTime + 1; Events.Send(p, new CharacterRespawnEvent { SpawnLocationType = SpawnLocationType.Crypt }); }
            if (p.Down && p.Controls.Down.Contains(ButtonInputAction.ToggleActionWheel)) Events.Send(p, new GiveUpReviveEvent());
            if (p.Dead && Menus.Owner != p && p.Controls.Down.Contains(ButtonInputAction.Interact)) {
                // The map offers the places to come back to when it is opened by someone who is dead. There is only one, so it may be taken.
                bool places = true;
                var menu = world.GetExistingSystemManaged<ProjectM.UI.DeathMenuMapper>();
                Turn.Take(p, null, () => places = menu.HasSpawnPoints());
                if (places && Menus.OpenMap(p)) continue;
                if (!places || UnityEngine.Time.unscaledTime < p.AskedUntil) { p.AskedUntil = 0; p.Rising = true; }
                else { p.AskedUntil = UnityEngine.Time.unscaledTime + 8; Notices.Say((Menus.Viewer?.Title ?? "Another player") + " is in a menu. Press again to wake up in the crypt", p, 8); }
            }
        }
    }
}
