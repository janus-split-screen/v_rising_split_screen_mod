using System;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Network;
using ProjectM.UI;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace SplitScreen.Client;

/// Nearly everything on the client asks one place who the local player is, and the rest looks for three marks on the player's user,
/// character and whatever they control. For the length of a guest's turn both lead to that guest.
public static class Turn {
    public static Player Now { get; private set; }
    private static MenuSet set;
    private static bool ownWheel;
    private static CommonClientDataSystem common;
    private static UIDataSystem ui;
    private static CommonClientData.LocalUserData own;
    private static UIDataSystem.LocalUserData ownUi;
    private static UIDataSystem.UIComponents ownComponents;

    private static readonly (ComponentType mark, Entity from, Entity to)[] lent = new (ComponentType, Entity, Entity)[3];
    public static double Cost; // of moving the marks, in ms, for tests

    private static void Lend(EntityManager em, int i, ComponentType mark, Entity from, Entity to) {
        lent[i] = default;
        if (from == to || !em.Alive(from) || !em.Alive(to) || !em.HasComponent(from, mark) || em.HasComponent(to, mark)) return;
        em.RemoveComponent(from, mark);
        em.AddComponent(to, mark);
        lent[i] = (mark, from, to);
    }
    private static void TakeBack(EntityManager em) {
        for (int i = 0; i < 3; i++) {
            var (mark, from, to) = lent[i];
            lent[i] = default;
            if (from == Entity.Null) continue;
            if (em.Alive(to)) em.RemoveComponent(to, mark);
            if (em.Alive(from)) em.AddComponent(from, mark);
        }
    }

    public static CommonClientDataSystem Common {
        get {
            if (common == null || common.World == null || !common.World.Equals(Session.World)) common = Session.World.GetExistingSystemManaged<CommonClientDataSystem>();
            return common;
        }
    }
    // The property for it gives a reference to a copy, so this goes to the record itself, which comes first in the system's data.
    private static unsafe ref CommonClientData.LocalUserData Local =>
        ref *(CommonClientData.LocalUserData*)(Common.Pointer + (int)IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(Il2CppClassPointerStore<CommonClientDataSystem>.NativeClassPtr, "_SingletonData")));
    /// For systems that only want to know how far something is from player 1, and take everything when there is no player 1.
    public static (Entity, Entity) HideCharacter() { var e = (Local.CharacterEntity, Local.ControlledEntity); Local.CharacterEntity = Local.ControlledEntity = Entity.Null; return e; }
    public static void ShowCharacter((Entity character, Entity controlled) e) { Local.CharacterEntity = e.character; Local.ControlledEntity = e.controlled; }
    // Some systems ask the record that it puts into the world instead, which begins with the same.
    private static EntityQuery records;
    private static World recordsWorld;
    private static unsafe void Publish(EntityManager em, CommonClientData.LocalUserData who) {
        if (recordsWorld != Session.World) { records = em.SystemQuery<CommonClientData>(); recordsWorld = Session.World; }
        if (!records.IsEmpty) *(CommonClientData.LocalUserData*)em.GetComponentDataRawRW(records.GetSingletonEntity(), Ecs.Type<CommonClientData>().TypeIndex) = who;
    }
    public static UIDataSystem Ui {
        get {
            if (ui == null || ui.World == null || !ui.World.Equals(Session.World)) ui = Session.World.GetExistingSystemManaged<UIDataSystem>();
            return ui;
        }
    }

    public static void Begin(Player p, UIDataSystem.UIComponents components) {
        if (Now != null) throw new InvalidOperationException("turns don't nest");
        var em = Session.World.EntityManager;
        ref var local = ref Local;
        own = local;
        ownUi = Ui.LocalUser;
        ownComponents = components == null ? null : Ui.UI;
        Now = p;
        local.ControllerType = ControllerType.Gamepad;
        local.UserEntity = p.User;
        local.CharacterEntity = p.Character;
        local.ControlledEntity = em.HasComponent<Controller>(p.User) && em.Alive(em.GetComponentData<Controller>(p.User).Controlled._Entity) ? em.GetComponentData<Controller>(p.User).Controlled._Entity : p.Character;
        local.CharacterPosition = local.ControlledPosition = p.Position;
        local.CharacterRotation = local.ControlledRotation = em.GetComponentData<Rotation>(p.Character).Value;
        local.User = em.GetComponentData<User>(p.User);
        local.ClanEntity = local.User.ClanEntity._Entity;
        if (em.HasComponent<Team>(p.User)) local.UserTeam = em.GetComponentData<Team>(p.User);
        if (em.HasComponent<Team>(p.Character)) local.CharacterTeam = em.GetComponentData<Team>(p.Character);
        var clock = System.Diagnostics.Stopwatch.GetTimestamp();
        Lend(em, 0, Ecs.Type<LocalUser>(), own.UserEntity, local.UserEntity);
        Lend(em, 1, Ecs.Type<LocalCharacter>(), own.CharacterEntity, local.CharacterEntity);
        Lend(em, 2, Ecs.Type<LocalControlled>(), own.ControlledEntity, local.ControlledEntity);
        Publish(em, local);
        Cost = (System.Diagnostics.Stopwatch.GetTimestamp() - clock) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        Ui.UpdateLocalUserData();
        if (components != null) Ui.UI = components;
        Seen.Lend(p);
        // Whether a wheel is open is noted once for the whole game. A guest's systems would close player 1's.
        ownWheel = ActionWheelSystem.IsWheelActive; ActionWheelSystem.IsWheelActive = Hud.Of(p)?.Wheel.Flag == true;
        if (Menus.Owner != p) { set = MenuSet.Of(p); set?.Lend(em); }
    }
    public static void End() {
        if (Now == null) return;
        Seen.TakeBack(Now);
        ActionWheelSystem.IsWheelActive = ownWheel;
        Now = null;
        if (Session.World == null || !Session.World.IsCreated) { set = null; return; }
        set?.TakeBack(Session.World.EntityManager); set = null;
        TakeBack(Session.World.EntityManager);
        Local = own;
        Publish(Session.World.EntityManager, own);
        Ui.LocalUser = ownUi;
        if (ownComponents != null) Ui.UI = ownComponents;
        ownComponents = null;
    }
    /// The game only keeps track of which map player 1 is on, and which part of it; a guest's map and minimap need theirs.
    public static void Tick() {
        if (Time.unscaledTime < nextZones) return;
        nextZones = Time.unscaledTime + 0.5f;
        var world = Session.World.Unmanaged;
        var zones = world.GetExistingUnmanagedSystem(Il2CppType.Of<SetCurrentMapZoneSystem_Client>());
        if (zones == SystemHandle.Null) return;
        foreach (var p in Session.Players) if (p != null && p.Slot > 0 && p.HasPosition) Take(p, null, () => zones.Update(world));
    }
    private static float nextZones;

    public static void Take(Player p, UIDataSystem.UIComponents components, Action act) {
        if (Now == p) { act(); return; } // it is their turn already
        Begin(p, components);
        try { act(); } finally { End(); }
    }
}
