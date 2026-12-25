using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Network;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace SplitScreen.Client;

/// Where a guest aims. The game works that out on the client: how far an ability reaches, what it leans towards on a controller, and
/// which friend a spell is for, without which the server refuses it. These are the game's own steps, run once more in the guest's turn
/// with their controller, their camera and their own copies of what the steps remember.
public static class Aiming {
    private sealed class Own {
        public byte[] Aim, Buttons, Ability;
        public AimAssistTargets Targets;
        public AimAssistState Assist;
        public readonly HashSet<ButtonInputAction> Before = new();
    }
    private static readonly Own[] own = new Own[4];
    private static World world;
    private static GameplayInputSystem aiming;
    private static AbilityInputSystem abilities;
    private static AimAssistSystem assist;
    private static ProjectM.Physics.PickingSystem picking;
    private static EntityQuery aims, buttons;

    private static ComponentType Aim => Ecs.Type<GameplayInputSystem.State>();
    private static ComponentType Buttons => Ecs.Type<AbilityInputState>();
    private static ComponentType Ability => Ecs.Type<EntityAbilityInput>();
    private static ComponentType Pick => Ecs.Type<Picker>();
    private static ComponentType Eye => Ecs.Type<CameraUser>();

    private static bool Ready() {
        if (world == null || !world.Equals(Session.World)) {
            world = Session.World;
            Array.Clear(own); // their lists went with the old world's memory or are too small to matter
            aiming = world.GetExistingSystemManaged<GameplayInputSystem>();
            abilities = world.GetExistingSystemManaged<AbilityInputSystem>();
            assist = world.GetExistingSystemManaged<AimAssistSystem>();
            picking = world.GetExistingSystemManaged<ProjectM.Physics.PickingSystem>();
            aims = world.EntityManager.SystemQuery<GameplayInputSystem.State>();
            buttons = world.EntityManager.SystemQuery<AbilityInputState>();
        }
        return aiming != null && abilities != null && assist != null && !aims.IsEmpty && !buttons.IsEmpty;
    }

    /// For the panels of their turn: what they look at, and not what player 1 does.
    public static void ShowPick(Player p) {
        var em = Session.World.EntityManager;
        if (!em.HasComponent(p.Character, Pick)) return;
        if (p.Pick != null) em.PutBytes(p.Character, Pick, p.Pick); else em.SetComponentData(p.Character, default(Picker));
    }

    /// False if the game's steps can't be used just now.
    public static bool Update(Player p, bool free, out EntityInput result) {
        result = default;
        var em = Session.World.EntityManager;
        var host = Session.Players[0];
        var camera = Views.Of(p)?.Camera;
        if (camera == null || host == null || !Ready() || !em.Alive(p.User) || !em.Alive(host.User) || !em.HasComponent(host.User, Eye)
            || !em.HasComponent(p.User, Ability) || !em.HasComponent(p.User, Ecs.Type<EntityInput>())) return false;
        Entity aimAt = aims.GetSingletonEntity(), buttonsAt = buttons.GetSingletonEntity();
        var mine = own[p.Slot] ??= new Own { Targets = new AimAssistTargets { Targets = new NativeList<AimAssistTarget>(16, Allocator.Persistent) } };

        // What is player 1's, or another guest's, comes back afterwards.
        var aim = em.Bytes(aimAt, Aim);
        var pressed = em.Bytes(buttonsAt, Buttons);
        var eye = em.Bytes(host.User, Eye);
        var others = Session.Players.Where(o => o != null && o != p && em.Alive(o.User) && em.HasComponent(o.User, Ability)).Select(o => (o.User, em.Bytes(o.User, Ability))).ToArray();
        var targets = assist._AimAssistTargets; var state = assist._AimAssistState; var stick = assist._AimInput;
        var held = free ? p.Controls.Held : none;
        using var input = new Wheel.Input(mine.Before.Where(b => !held.Contains(b)), held.Where(b => !mine.Before.Contains(b)), held, p.Controls);

        Turn.Begin(p, null);
        try {
            em.RemoveComponent(host.User, Eye);
            em.PutBytes(p.User, Eye, eye);
            Menus.LendEye(em, camera);
            em.PutBytes(aimAt, Aim, mine.Aim ?? aim);
            if (mine.Buttons != null) em.PutBytes(buttonsAt, Buttons, mine.Buttons);
            else em.SetComponentData(buttonsAt, new AbilityInputState { // lists of their own: a copy of player 1's record would share theirs
                AbilityInputDown = new NativeList<ButtonInputAction>(16, Allocator.Persistent), AbilityInputPressed = new NativeList<ButtonInputAction>(16, Allocator.Persistent),
                AbilityInputUp = new NativeList<ButtonInputAction>(16, Allocator.Persistent), IgnoredUntilReleasedInputs = new NativeHashSet<int>(16, Allocator.Persistent), _LastControllerType = ControllerType.Gamepad });
            if (mine.Ability != null) em.PutBytes(p.User, Ability, mine.Ability);
            assist._AimAssistTargets = mine.Targets; assist._AimAssistState = mine.Assist;
            input.Give(abilities, toAbilities); input.Give(aiming, toAiming); input.Give(assist, toAssist);
            // In the game's own order.
            abilities.Update(); aiming.Update(); assist.Update();
            result = em.GetComponentData<EntityInput>(p.User);
            // What they look at, for the panel with its name. The step gives everybody what it finds for one.
            if (picking != null && em.HasComponent(p.Character, Pick) && em.HasComponent(host.Character, Pick)) {
                var theirs = em.Bytes(host.Character, Pick);
                picking.Update();
                p.Pick = em.Bytes(p.Character, Pick);
                em.PutBytes(host.Character, Pick, theirs);
            }
            mine.Aim = em.Bytes(aimAt, Aim);
            mine.Buttons = em.Bytes(buttonsAt, Buttons);
            mine.Ability = em.Bytes(p.User, Ability);
            mine.Targets = assist._AimAssistTargets; mine.Assist = assist._AimAssistState;
        } finally {
            assist._AimAssistTargets = targets; assist._AimAssistState = state; assist._AimInput = stick;
            foreach (var (user, bytes) in others) em.PutBytes(user, Ability, bytes);
            em.PutBytes(buttonsAt, Buttons, pressed);
            em.PutBytes(aimAt, Aim, aim);
            Menus.ReturnEye(em);
            em.RemoveComponent(p.User, Eye);
            em.PutBytes(host.User, Eye, eye);
            Turn.End();
            mine.Before.Clear(); mine.Before.UnionWith(held);
        }
        return true;
    }
    private static readonly HashSet<ButtonInputAction> none = new();
    private static readonly IntPtr toAbilities = Wheel.Input.Listener(typeof(AbilityInputSystem)), toAiming = Wheel.Input.Listener(typeof(GameplayInputSystem)), toAssist = Wheel.Input.Listener(typeof(AimAssistSystem));
}
