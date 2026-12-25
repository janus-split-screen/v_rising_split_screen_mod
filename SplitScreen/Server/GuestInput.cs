using System.IO;
using HarmonyLib;
using ProjectM;
using ProjectM.Network;
using ProjectM.Shared;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace SplitScreen.Server;

/// Gives the server the commands that a guest's own client would have sent: one for each tick.
public static class GuestInput {
    private static EntityQuery frame;
    private static World frameWorld;

    public static void Init() =>
        Plugin.Patches.Patch(AccessTools.Method(typeof(UpdateEntityInput_Server), "OnUpdate"), prefix: new HarmonyMethod(typeof(GuestInput), nameof(BeforeInput)));

    public static void Take(Guest g, BinaryReader r) {
        g.Move = new float2(r.ReadSingle(), r.ReadSingle());
        g.Aim = new float2(r.ReadSingle(), r.ReadSingle());
        g.AimLength = r.ReadSingle();
        g.Hovered = Ecs.FromRaw<NetworkId>(r.ReadBytes(System.Runtime.CompilerServices.Unsafe.SizeOf<NetworkId>()));
        var now = (SyncedButtonInputAction)r.ReadUInt16();
        g.Pressed |= now & ~g.Held; // also when it is let go again before the next tick
        g.Held = now;
        g.Target = Ecs.FromRaw<NetworkId>(r.ReadBytes(System.Runtime.CompilerServices.Unsafe.SizeOf<NetworkId>()));
        g.TargetAbility = r.ReadInt32();
    }

    private static void BeforeInput() {
        if (Guests.World == null) return;
        if (Time.unscaledTime < WakeUntil[0]) Plugin.Try("waking player 1", Wake); else waking = false;
        foreach (var g in Guests.All) if (g?.Connection != null) Plugin.Try("guest input", () => Feed(g));
    }

    /// Until when the button that gets somebody out of their coffin is held for them, as when all rise together.
    public static readonly float[] WakeUntil = new float[4];
    private const SyncedButtonInputAction wake = SyncedButtonInputAction.Respawn | SyncedButtonInputAction.Interact;
    private static bool waking;
    private static void Wake() {
        var em = Guests.World.EntityManager;
        var host = Guests.UserOf(Guests.Host);
        if (!em.Alive(host) || !em.HasBuffer<InputCommandBufferElement>(host)) return;
        var commands = em.GetBuffer<InputCommandBufferElement>(host);
        for (int i = 0; i < commands.Length; i++) {
            var c = commands[i];
            c.RawInput.State.InputsPressed |= wake;
            if (!waking) c.RawInput.State.InputsDown |= wake;
            waking = true;
            commands[i] = c;
        }
    }

    private static void Feed(Guest g) {
        var em = Guests.World.EntityManager;
        if (frameWorld != Guests.World) { frame = em.SystemQuery<WorldFrame>(); frameWorld = Guests.World; }
        var me = em.GetComponentData<User>(g.User).LocalCharacter._Entity;
        if (!em.Alive(me) || frame.IsEmpty) return;
        var at = em.GetComponentData<Translation>(me).Value;
        if (math.lengthsq(g.Aim) > 0.01f) g.Facing = math.normalize(new float3(g.Aim.x, 0, g.Aim.y));
        var now = g.Held | g.Pressed;
        if (Time.unscaledTime < WakeUntil[g.Slot]) now |= wake;
        var input = new EntityInput { Movement = g.Move, AimDirection = g.Facing, AimLength = g.AimLength };
        input.SetAllAimPositions(at + g.Facing * g.AimLength);
        input.HoveredEntityNetworkId = g.Hovered; input.HoveredEntity = Find(g.Hovered); // whom a spell for friends is for; it may be themselves
        input.State.InputsPressed = now;
        input.State.InputsDown = now & ~g.Before;
        input.State.InputsUp = g.Before & ~now;
        Aim(g, me);
        Cast(g, me, input.State.InputsDown, now);
        g.Before = now; g.Pressed = 0;
        // A player is taken to be at a keyboard until their client says otherwise. A horse is steered in another way then, and has its
        // abilities on other buttons.
        var controller = em.GetComponentData<Controller>(g.User);
        if (controller.InputType != ControllerType.Gamepad) { controller.InputType = ControllerType.Gamepad; em.SetComponentData(g.User, controller); }
        var c = new InputCommandBufferElement { ClientFrame = ++g.Frame, OriginalClientFrame = g.Frame, ServerFrame = em.GetComponentData<WorldFrame>(frame.GetSingletonEntity()).Frame - 1, // as player 1's: the current tick's state isn't recorded yet
             DeltaTime = Mathf.Min(Time.deltaTime, 0.1f), RawInput = input };
        // Which cast the command belongs to: an ability only moves or turns a character by commands that know of its cast.
        if (em.HasComponent<AbilityBar_Server>(me)) c.ClientCastStartedCounter = em.GetComponentData<AbilityBar_Server>(me).ClientCastStartedCounter;
        c.MovementInput.MoveDirection = g.Move;
        c.RotationInput.TargetDirection = g.Facing;
        em.GetBuffer<InputCommandBufferElement>(g.User).Add(c);
        em.SetComponentData(g.User, new ServerNetworkState { LastClientFrameReceived = g.Frame });
    }

    /// What the guest would use: their client has found it, and the server checks it before anything happens.
    private static void Aim(Guest g, Entity me) {
        var em = Guests.World.EntityManager;
        if (!em.HasComponent<Interactor>(me)) return;
        var i = em.GetComponentData<Interactor>(me);
        var target = Find(g.Target);
        if (i.Target == target && i.InteractAbilityGuid._Value == g.TargetAbility) return;
        i.PreviousTarget = i.Target; i.Target = target; i.TargetNetworkId = g.Target; i.InteractAbilityGuid = new Stunlock.Core.PrefabGUID(g.TargetAbility);
        em.SetComponentData(me, i);
    }
    private static Entity Find(NetworkId id) {
        var em = Guests.World.EntityManager;
        if (idWorld != Guests.World) { ids = em.SystemQuery<NetworkIdSystem.Singleton>(); idWorld = Guests.World; }
        var found = Entity.Null;
        if (id.IsValid && !ids.IsEmpty) em.GetComponentData<NetworkIdSystem.Singleton>(ids.GetSingletonEntity())._NetworkIdLookupMap.TryGetValue(id, out found);
        return found;
    }
    private static EntityQuery ids;
    private static World idWorld;

    private static readonly (SyncedButtonInputAction button, AbilityTypeEnum slot)[] abilities = {
        (SyncedButtonInputAction.TravelSkill, AbilityTypeEnum.Travel), (SyncedButtonInputAction.UltimateSpell, AbilityTypeEnum.Ultimate),
        (SyncedButtonInputAction.DefensiveSpell, AbilityTypeEnum.Defensive), (SyncedButtonInputAction.OffensiveSpell, AbilityTypeEnum.Offensive),
        (SyncedButtonInputAction.WeaponSkill2, AbilityTypeEnum.Power), (SyncedButtonInputAction.WeaponSkill1, AbilityTypeEnum.Secondary),
        (SyncedButtonInputAction.Primary, AbilityTypeEnum.Primary),
    };

    /// Which ability a button starts, and when, is decided by the client in this game; the server only checks it. A guest has
    /// no client of their own, so this does that part: one ability after the other, and a press during a cast is kept for a moment.
    private static void Cast(Guest g, Entity me, SyncedButtonInputAction down, SyncedButtonInputAction held) {
        var em = Guests.World.EntityManager;
        if (!em.HasComponent<AbilityBar_Server>(me) || !em.HasComponent<AbilityGroupSlotBuffer>(me)) return;
        var shared = em.GetComponentData<AbilityBar_Shared>(me);
        var bar = em.GetComponentData<AbilityBar_Server>(me);
        float now = Time.unscaledTime;
        bool casting = shared.IsCasting(), change = false;
        foreach (var (button, slot) in abilities) if ((down & button) != 0) { g.Queued = slot; g.QueuedUntil = now + 0.4f; Cooling(g, em, Slot(em, me, slot)); break; }
        if (now > g.QueuedUntil) g.Queued = AbilityTypeEnum.None;

        if (casting) {
            // Getting away comes first, as does calling it off.
            bool away = g.Queued == AbilityTypeEnum.Travel && Slot(em, me, AbilityTypeEnum.Travel) is var t && t != Entity.Null && t != shared.CastGroup._Entity;
            if (((down & SyncedButtonInputAction.Interrupt) != 0 || away) && now > g.NextInterrupt) { bar.ClientInterruptCounter++; g.NextInterrupt = now + 0.3f; change = true; }
        } else if (now >= g.NextCast) {
            var want = g.Queued;
            if (want == AbilityTypeEnum.None) foreach (var (button, slot) in abilities) if ((held & button) != 0) { want = slot; break; }
            var group = want == AbilityTypeEnum.None ? Entity.Null : Slot(em, me, want);
            if (group != Entity.Null) {
                bar.ClientCastGroup = group;
                bar.ClientCastStartedCounter++;
                g.Queued = AbilityTypeEnum.None;
                g.NextCast = now + 0.07f; // the server needs a tick or two to start it, or to refuse
                change = true;
            } else if (bar.ClientCastGroup != Entity.Null && now > g.NextCast + 0.2f) { bar.ClientCastGroup = Entity.Null; change = true; }
        }
        if (change) em.SetComponentData(me, bar);
    }

    /// Pressing what isn't ready yet shows how long that takes: see Numbers.
    private static void Cooling(Guest g, EntityManager em, Entity group) {
        if (group == Entity.Null || !em.HasBuffer<AbilityStateBuffer>(group)) return;
        if (em.HasComponent<AbilityChargesState>(group) && em.GetComponentData<AbilityChargesState>(group).CurrentCharges > 0) return;
        var states = em.GetBuffer<AbilityStateBuffer>(group);
        if (states.Length == 0) return;
        var first = states[0].StateEntity._Entity;
        if (!em.Alive(first) || !em.HasComponent<AbilityCooldownState>(first)) return;
        clock ??= Guests.World.GetExistingSystemManaged<ProjectM.Scripting.ServerScriptMapper>();
        float left = (float)(em.GetComponentData<AbilityCooldownState>(first).CooldownEndTime - clock.GetServerGameManager().ServerTime);
        if (left > 0.1f) Link.Send(Msg.Cooling, w => { w.Write((byte)g.Slot); w.Write(left); });
    }
    private static ProjectM.Scripting.ServerScriptMapper clock;

    private static Entity Slot(EntityManager em, Entity me, AbilityTypeEnum type) {
        var slots = em.GetBuffer<AbilityGroupSlotBuffer>(me);
        if ((int)type >= slots.Length) return Entity.Null;
        var slot = slots[(int)type].GroupSlotEntity._Entity;
        return em.Alive(slot) ? em.GetComponentData<AbilityGroupSlot>(slot).StateEntity._Entity : Entity.Null;
    }
}
