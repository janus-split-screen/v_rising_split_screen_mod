using System.Collections.Generic;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Network;
using ProjectM.UI;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using Context = ProjectM.InputActionSystem.InputContextState;

namespace SplitScreen.Client;

/// The game has one set of full menus, so one player at a time can have one open. While that is a guest, the game's UI takes the
/// guest for the local player, their controller works the menu, and what the menu tells the server counts as said by them.
/// Player 1 plays on meanwhile.
public static class Menus {
    public static Player Owner { get; private set; }
    private static OpenHUDMenuSystem opener;
    private static EntityQuery opening, interacting;
    private static int opened; // the frame in which the owner got it
    private static bool seen;

    public static HUDMenuType Type => opener == null ? HUDMenuType.None : opener.CurrentMenuType;
    /// The building mode isn't a menu for the game, but there is one of it too.
    public static bool Building => opener != null && !builds.IsEmpty;
    public static bool IsOpen => opener != null && opener.CurrentMenuType != HUDMenuType.None || Building;
    /// Whose view a menu belongs in.
    public static Player Viewer => Owner ?? Session.Players[0];

    public static void Init() {
        var h = Plugin.Patches;
        MenuSet.Patch(h);
        Loading.Patch(h);
        h.Patch(AccessTools.Method(typeof(InputActionSystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Menus), nameof(BeforeInput)), postfix: new HarmonyMethod(typeof(Menus), nameof(AfterInput)));
        h.Patch(AccessTools.Method(typeof(UnityEngine.InputSystem.LowLevel.NativeInputRuntime), "Update"), prefix: new HarmonyMethod(typeof(Menus), nameof(Fetch)));
        h.Patch(AccessTools.Method(typeof(SetHUDElementVisibilitySystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Menus), nameof(BeforeHiding)), postfix: new HarmonyMethod(typeof(Menus), nameof(AfterHiding)));
        h.Patch(AccessTools.Method(typeof(HUDElementComponent), "UpdateVisibility"), prefix: new HarmonyMethod(typeof(Hud), nameof(Hud.MayHide)));
        h.Patch(AccessTools.Method(typeof(InteractSystemHUD), "OnUpdate"), prefix: new HarmonyMethod(typeof(Menus), nameof(BeforeUses)));
        h.Patch(AccessTools.Method(typeof(UIDataSystem), "OnUpdate"), postfix: new HarmonyMethod(typeof(Menus), nameof(BeforeUi)));
        h.Patch(AccessTools.Method(typeof(ActionBarParentMapper), "TryStartBuildingFromInventoryItem"), prefix: new HarmonyMethod(typeof(Menus), nameof(MayBuild)));
        foreach (var t in building) h.Patch(AccessTools.Method(t, "OnUpdate"), prefix: new HarmonyMethod(typeof(Menus), nameof(BeforeBuilding)), finalizer: new HarmonyMethod(typeof(Menus), nameof(AfterBuilding)));
        h.Patch(AccessTools.Method(typeof(GamepadCursorSystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Menus), nameof(BeforeRing)), finalizer: new HarmonyMethod(typeof(Menus), nameof(AfterRing)));
        h.Patch(AccessTools.Method(typeof(SerializeAndSendClientEventsSystem), "OnUpdate"), prefix: new HarmonyMethod(typeof(Menus), nameof(BeforeEvents)));
        h.Patch(AccessTools.Method(typeof(CharacterCreationMenuMapper), nameof(CharacterCreationMenuMapper.DoneButton_OnClick)), prefix: new HarmonyMethod(typeof(Menus), nameof(LooksChosen)));
    }
    public static void Install(World w) {
        Owner = null; postponed.Clear(); lentBuilding = false;
        cameras = w.EntityManager.Query(Ecs.Type<HybridCameraData>());
        builds = w.EntityManager.Query(Ecs.Type<ProjectM.CastleBuilding.BuildModeState>());
        cursors = w.EntityManager.SystemQuery<CursorPosition>();
        picking = w.GetExistingSystemManaged<ProjectM.Physics.PickingSystem>();
        builder = w.GetExistingSystemManaged<ProjectM.CastleBuilding.Systems.BuildModeSystem>();
        opener = w.GetExistingSystemManaged<OpenHUDMenuSystem>();
        var em = w.EntityManager;
        opening = em.Query(Ecs.Type<OpenMenuEvent>());
        interacting = em.Query(Ecs.Type<GoToHUDMenu>(), Ecs.Type<EntityOwner>());
        foreach (var s in w.Systems) if (System.Array.IndexOf(hudOfPlayer1, s.GetIl2CppType().Name) >= 0) { var b = s.TryCast<ComponentSystemBase>(); if (b != null) postponed.Add(b); }
    }

    private static readonly ButtonInputAction[] openers = { ButtonInputAction.BuildMenu };
    private static bool entering;
    private static ButtonInputAction opening1; // it may have been let go by the time of their pass

    private static void BeforeUses() => Plugin.Try("uses", Bag.Meet);
    private static void Give(Player p) {
        Owner = p; opened = Time.frameCount; seen = false;
        p.Reach = p.Facing * 4;
    }
    public static bool OpenMap(Player p) {
        var set = MenuSet.Of(p);
        if (set == null && (IsOpen || Owner != null)) return false;
        if (set?.IsOpen == true) return true;
        if (set == null) { Give(p); last = null; }
        // As the game's death menu does it; the button for the map does nothing for the dead.
        var map = new MapMenu.InitData { MenuMode = MapMenuMode.SpawnSelection };
        var all = new FullscreenMenu.InitData { MenuState = FullscreenMenuState.Map };
        unsafe { // the interop layer has no way to fill this field: whether there is one, and the record itself
            byte* at = (byte*)&all + 4;
            at[0] = 1;
            *(MapMenu.InitData*)(at + 4) = map;
        }
        var data = all;
        void Go() => HUDMenuManager.GoToMenu(Session.World, HUDMenuType.FullscreenMenu, new Il2CppSystem.Nullable<FullscreenMenu.InitData>(data));
        if (set != null) set.Do(Go); else Go();
        return true;
    }
    /// The game's character screen as at a mirror: a guest's character is made for them with their name, and here they choose its looks.
    public static bool OpenLooks(Player p) {
        var set = MenuSet.Of(p);
        if (p.Slot > 0 ? set == null || set.IsOpen && set.Type != HUDMenuType.WakeUpMenu : IsOpen && Type != HUDMenuType.WakeUpMenu || Owner != null) return false; // the coffin's menu gives way
        var init = new CharacterCreationMenu.InitData { MenuMode = CharacterCreationMenuMode.Modify };
        void Go() => HUDMenuManager.GoToMenu(Session.World, HUDMenuType.CharacterCreationMenu, new Il2CppSystem.Nullable<CharacterCreationMenu.InitData>(init));
        if (set != null) set.Do(Go); else { Go(); opener.Update(); } // at once: what else asks for a menu in this frame would win
        return true;
    }
    private static void Release() {
        Owner.Controls?.Ignore();
        Owner = null;
    }

    /// Somebody new: their character has been made with their name, and now they choose how it looks, in their own view. One of them gets
    /// the game's own screen for it, and whoever comes at the same time the mod's.
    private static void NewOnes() {
        foreach (var p in Session.Players) {
            if (p != null && p.NewLooks && p.Asleep) p.Slept = true;
            if (p == null || !p.NewLooks || p.Slot == 0 || p.Controls == null || !p.HasPosition || p.Dead || Hud.Of(p) == null || Time.unscaledTime < p.LooksAfter) continue;
            if (Beginning.Waits(p)) continue;
            if (!Panel.IsOpen(p) && OpenLooks(p)) p.NewLooks = false;
        }
    }

    // The mod's list shows the character itself, so it waits until they have been in their coffin and are out of it.
    private static bool Up(Player p) {
        if (p.NewSince == 0) p.NewSince = Time.unscaledTime;
        return !p.Asleep && (p.Slept || Time.unscaledTime > p.NewSince + 45);
    }

    private static Player asking;
    /// From their wheel.
    public static void Build(Player p) {
        if (!CanBuild(p)) return;
        if (IsOpen) Notices.Say((Viewer?.Title ?? "Another player") + " is in a menu, and building has to wait for that", p, 3); else asking = p;
    }
    // At first there is no building, and the button does nothing.
    private static EntityQuery roots;
    private static World rootsOf;
    private static bool CanBuild(Player p) {
        var em = Session.World.EntityManager;
        if (rootsOf != Session.World) { roots = em.SystemQuery<RootPrefabCollection>(); rootsOf = Session.World; }
        return !roots.IsEmpty && BuildMenuAvailability.IsAvailable(em, p.Character, roots.GetSingleton<RootPrefabCollection>().BuildMenuProgressionRequirement);
    }

    public static void Tick() {
        foreach (var p in Session.Players) if (p?.Controls != null && p.Slot > 0 && p.HasPosition && p.Controls.Down.Contains(ButtonInputAction.BuildMenu) && (MenuSet.Open(p) || !CanBuild(p))) p.Controls.Down.Remove(ButtonInputAction.BuildMenu);
        NewOnes();
        foreach (var p in Session.Players) {
            if (p == null || !p.HasPosition || p.Dead || p.Down || Bag.IsOpen(p) || Panel.IsOpen(p)) continue;
            bool asked = p.Slot > 0 ? p.Controls != null && p.Controls.Down.Contains(ButtonInputAction.MapMenu) : p.Pad != null && p.Pad.selectButton.wasReleasedThisFrame && !p.Pad.startButton.isPressed;
            if (p.Slot == 0 && asked && (p.BigMap || IsOpen && p != Viewer)) { BigMap.Toggle(p); if (p.Slot > 0) p.Controls.Down.Remove(ButtonInputAction.MapMenu); }
        }
        if (IsOpen) foreach (var p in Session.Players) if (p != null && p != Viewer && !Bag.IsOpen(p) && (p.Slot == 0 ? Owner != null && p.Pad != null && p.Pad.startButton.wasPressedThisFrame : p.Controls != null && p.Controls.Down.Overlaps(openers)))
            Notices.Say((Viewer?.Title ?? "Another player") + " is in a menu, and building has to wait for that", p, 3);
        // Guests have a panel of their own for this, so the game's is always about player 1, and it has closed what was open.
        if (Owner != null && Type == HUDMenuType.DeathMenu) { Release(); return; }
        if (Owner != null) {
            if (IsOpen) seen = true;
            bool gone = Session.Players[Owner.Slot] != Owner || !Owner.HasPosition || Owner.State != State.Playing;
            if (gone && Building) { var em1 = Session.World.EntityManager; em1.AddComponent(em1.CreateEntity(), Ecs.Type<ProjectM.CastleBuilding.ExitBuildModeEvent>()); }
            if (gone && Type != HUDMenuType.None) HUDMenuManager.CloseMenu(Session.World);
            if (gone || !IsOpen && opening.IsEmpty && (seen || Time.frameCount > opened + 15)) Release();
            return;
        }
        if (IsOpen) { asking = null; return; }
        foreach (var p in Session.Players) {
            if (p?.Controls == null || !p.HasPosition || p.Down || p.Dead || Bag.IsOpen(p)) continue;
            if (asking != p && !p.Controls.Down.Overlaps(openers)) continue;
            if (asking == p) opening1 = ButtonInputAction.BuildMenu;
            asking = null;
            foreach (var b in openers) if (p.Controls.Down.Contains(b)) opening1 = b;
            Give(p);
            last = null; entering = true; // the game's own listener for these buttons does the rest in their pass
            return;
        }
    }
    /// Using a workbench, a chest and so on opens its menu, whatever the others have open.
    public static void WakeUsers() {
        if (interacting.IsEmpty) return;
        // Using a workbench, a chest and so on opens its menu.
        var em = Session.World.EntityManager;
        foreach (var e in interacting.ToEntityArray(Allocator.Temp)) {
            if (Bag.Took(e)) continue;
            var by = em.GetComponentData<EntityOwner>(e).Owner;
            foreach (var p in Session.Players) {
                if (p == null || p.Slot == 0 || !p.HasPosition || p.Character != by) continue;
                MenuSet.Of(p)?.Wake();
                break;
            }
        }
    }

    // ---- input: the game's own input step runs once more, with the guest's buttons and only for the menus ----

    private static bool second;
    private static Player last;

    // The listeners of menus are between these numbers in the game's order; these few are there without being a menu.
    private static bool IsMenu(Context c) {
        string n = NameOf(c);
        if (n == "BuildModeInputSystem") return true;
        if (c.Order < 496 || c.Order > 600) return false;
        return n != "ReviveCancelSystem" && n != "ClientChatSystem" && n != "RotateCameraBlocker";
    }
    private static string NameOf(Context c) => c.InputContext.Cast<Il2CppSystem.Object>().GetIl2CppType().Name;

    private static void BeforeInput(InputActionSystem __instance) {
        if (second || MenuSet.Passing || !Session.InGame) return;
        Plugin.Try("menu input", () => {
            // The step begins by fetching what has been pressed, and that goes to whoever has the step at that moment. So it is
            // fetched once, for player 1, before the guest's pass.
            InputActionSystem._WasGamepadButtonPressedThisFrame = false;
            InputSystem.Update();
            fetched = true;
            // The game goes from keyboard to controller at a button only. A stick will do as well, and so will a launcher's word.
            var pad = Session.Players[0]?.Pad;
            if (pad != null && !__instance.UsingGamepad && (Pads.Greet || pad.leftStick.ReadValue().sqrMagnitude > 0.25f)) InputActionSystem._WasGamepadButtonPressedThisFrame = true;
            if (__instance.UsingGamepad) Pads.Greet = false;
            touched = InputActionSystem._WasGamepadButtonPressedThisFrame;
            Panel.BeforeInput(__instance);
            MenuSet.Listen(__instance);
            if (Owner != null) {
                Limit(__instance, IsMenu);
                try { Pass(__instance, Owner); } finally { Unlimit(__instance); }
                Limit(__instance, c => !IsMenu(c) && NameOf(c) != "RotateCameraBlocker"); // until AfterInput
                MenuSet.Veil(Session.World.EntityManager, true);
            }
        });
    }
    private static void AfterInput(InputActionSystem __instance) { if (second || MenuSet.Passing) return; fetched = false; if (Session.World != null && Session.World.IsCreated) MenuSet.Veil(Session.World.EntityManager, false); Unlimit(__instance); }
    private static bool fetched;
    private static bool Fetch() {
        if (fetched) InputActionSystem._WasGamepadButtonPressedThisFrame |= touched; // the step has just forgotten it
        return !fetched;
    }
    private static bool touched;

    // The list of listeners holds structs that the interop layer can't put into a list, so the ones that take part are moved to the
    // front of its memory and the list is made shorter; afterwards everything is put back.
    private static byte[] listeners;
    private static int count;
    private static unsafe (System.IntPtr items, int size) Memory(InputActionSystem s) {
        var list = s._InputContexts.Pointer;
        var array = *(System.IntPtr*)(list + 0x10);
        return (array + 0x20, IL2CPP.il2cpp_array_element_size(IL2CPP.il2cpp_object_get_class(array)));
    }
    private static unsafe void Limit(InputActionSystem s, System.Func<Context, bool> takesPart) {
        var list = s._InputContexts;
        count = list.Count;
        var which = new List<int>();
        for (int i = 0; i < count; i++) if (takesPart(list[i])) which.Add(i);
        var (items, size) = Memory(s);
        listeners = new byte[count * size];
        Marshal.Copy(items, listeners, 0, listeners.Length);
        for (int i = 0; i < which.Count; i++) Marshal.Copy(listeners, which[i] * size, items + i * size, size);
        *(int*)(list.Pointer + 0x18) = which.Count;
    }
    private static unsafe void Unlimit(InputActionSystem s) {
        if (listeners == null) return;
        Marshal.Copy(listeners, 0, Memory(s).items, listeners.Length);
        *(int*)(s._InputContexts.Pointer + 0x18) = count;
        listeners = null;
    }

    // Menus keep the three button lists they are handed and read them later in the frame, so a guest's are separate ones.
    // A NativeList is a pointer to a buffer, a length and a capacity; these are swapped in by that pointer.
    private static readonly string[] listFields = { "_InputsUp", "_InputsDown", "_InputsPressed" };
    private static System.IntPtr[] lists, offsets;
    private const int Room = 256;

    private static unsafe void MakeLists(InputActionSystem s) {
        offsets = new System.IntPtr[3]; lists = new System.IntPtr[3];
        for (int i = 0; i < 3; i++) {
            offsets[i] = s.Pointer + (int)IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(Il2CppClassPointerStore<InputActionSystem>.NativeClassPtr, listFields[i]));
            var like = *(System.IntPtr*)offsets[i];
            lists[i] = Marshal.AllocHGlobal(64);
            System.Buffer.MemoryCopy((void*)like, (void*)lists[i], 64, 24);
            *(System.IntPtr*)lists[i] = Marshal.AllocHGlobal(Room * sizeof(ButtonInputAction));
            *(int*)(lists[i] + 8) = 0;
            *(int*)(lists[i] + 12) = Room;
        }
        madeFor = s.Pointer;
    }
    private static System.IntPtr madeFor;

    // The step leaves its result where parts of the menus read it. The one of player 1's own step is there last, so during the
    // owner's turn it changes places with the one of their pass.
    private static int SizeOfState() { uint align = 0; return IL2CPP.il2cpp_class_value_size(Il2CppClassPointerStore<InputState>.NativeClassPtr, ref align); } // the interop layer leaves out the sticks at its end
    private static readonly int StateSize = SizeOfState();
    private static readonly System.IntPtr state = Marshal.AllocHGlobal(StateSize);
    private static System.IntPtr TopMost(InputActionSystem s) => s.Pointer + (int)IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(Il2CppClassPointerStore<InputActionSystem>.NativeClassPtr, "<TopMostInputState>k__BackingField"));
    private static unsafe void SwapState() {
        if (last != Owner || madeFor == System.IntPtr.Zero) return;
        byte* a = (byte*)TopMost(Pads.System), b = (byte*)state;
        for (int i = 0; i < StateSize; i++) (a[i], b[i]) = (b[i], a[i]);
    }
    private static readonly HashSet<ButtonInputAction> before = new();

    // The step takes what was pressed and released since the last time, and keeps what is held by itself: an action only counts as
    // newly pressed if it isn't among the held ones yet, and a listener only hears of a held one if it heard it being pressed.
    private static Il2CppSystem.Collections.Generic.HashSet<ButtonInputAction> active;

    private static bool tapped;
    private static unsafe void Pass(InputActionSystem s, Player p) {
        if (p.Controls == null) return;
        if (madeFor != s.Pointer) { MakeLists(s); last = null; }
        p.Controls.Read();
        if (last != p) { // what opened the menu is no press in the menu, unless the menu is still to be opened by it
            last = p;
            before.Clear(); if (!entering) before.UnionWith(p.Controls.Held); else tapped = true;
            entering = false;
            active = new Il2CppSystem.Collections.Generic.HashSet<ButtonInputAction>();
            foreach (var b in before) active.Add(b);
            foreach (var l in lists) *(int*)(l + 8) = 0;
        }
        var (begun, ended, later) = (new Il2CppSystem.Collections.Generic.HashSet<ButtonInputAction>(), new Il2CppSystem.Collections.Generic.HashSet<ButtonInputAction>(), new Il2CppSystem.Collections.Generic.HashSet<ButtonInputAction>());
        foreach (var b in p.Controls.Held) if (!before.Contains(b)) begun.Add(b);
        foreach (var b in before) if (!p.Controls.Held.Contains(b)) ended.Add(b);
        before.Clear(); before.UnionWith(p.Controls.Held);
        if (tapped) { begun.Add(opening1); before.Add(opening1); tapped = false; }
        var (oActive, oBegun, oEnded, oLater) = (s._ActiveInputActions, s._PerformedInputActions, s._CancelledInputActions, s._CancelledNextFrameInputActions);
        var (oAnalog, oValues, oType, oTrue) = (s._AnalogInputActions, s._AnalogValues, s._ControllerType, s._TrueControllerType);
        // It also looks whether player 1 has changed between keyboard and controller; that is for their own step to find out.
        var (oBlocked, oUnblocked, oChanged, oTouched) = (s._ControllerTypeSwitchingBlocked, s._ControllerTypeSwitchingUnblockedSinceLastUpdate, s.OnChangeTrueControllerType, InputActionSystem._WasGamepadButtonPressedThisFrame);
        var own = stackalloc System.IntPtr[3];
        second = true;
        try {
            for (int i = 0; i < 3; i++) { own[i] = *(System.IntPtr*)offsets[i]; *(System.IntPtr*)offsets[i] = lists[i]; }
            s._ActiveInputActions = active; s._PerformedInputActions = begun; s._CancelledInputActions = ended; s._CancelledNextFrameInputActions = later;
            s._AnalogInputActions = p.Controls.Analog;
            s._AnalogValues = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float>(oValues.Length);
            s._ControllerType = s._TrueControllerType = ControllerType.Gamepad;
            s._ControllerTypeSwitchingBlocked = true; s.OnChangeTrueControllerType = null;
            Turn.Take(p, null, () => {
                var camera = Views.Of(p)?.Camera;
                var em = Session.World.EntityManager;
                if (Building && camera != null && !cameras.IsEmpty && p.HasPosition) LendSight(em, camera);
                try { s.OnUpdate(); } finally { ReturnSight(em); }
            });
            System.Buffer.MemoryCopy((void*)TopMost(s), (void*)state, StateSize, StateSize);
        } finally {
            second = false;
            for (int i = 0; i < 3; i++) *(System.IntPtr*)offsets[i] = own[i];
            s._ActiveInputActions = oActive; s._PerformedInputActions = oBegun; s._CancelledInputActions = oEnded; s._CancelledNextFrameInputActions = oLater;
            s._AnalogInputActions = oAnalog; s._AnalogValues = oValues; s._ControllerType = oType; s._TrueControllerType = oTrue;
            s._ControllerTypeSwitchingBlocked = oBlocked; s._ControllerTypeSwitchingUnblockedSinceLastUpdate = oUnblocked; s.OnChangeTrueControllerType = oChanged;
            InputActionSystem._WasGamepadButtonPressedThisFrame = oTouched;
        }
    }

    // ---- the UI systems ----

    // Player 1's HUD is filled by these. While a guest is the local player for the UI they wait, and run when that is over.
    private static readonly string[] hudOfPlayer1 = { "AbilityBarParentBinderSystem", "AbilityBarParentMapper", "ActionBarParentMapper", "BloodOrbMapper", "BuffBarParentSystem", "MiniMapHUDSystem",
        "ClockHUDSystem", "AchievementsSystem", "CharacterHUDGroup", "AlertsUISystem", "DangerTextParentSystem", "UpdateBottomBarTooltipSystem", "BiteHUDSystem", "ActionWheelSystem" };
    private static readonly List<ComponentSystemBase> postponed = new();
    // Some menus hide the HUD behind them, and it would be player 1's; the owner's own is hidden by Hud.
    private static HUDElementType hidden;
    private static void BeforeHiding() { if (MenuSet.InTurn) return; hidden = HUDElementController.HiddenElementTypes; if (Owner != null) HUDElementController.Clear(); }
    private static void AfterHiding() { if (!MenuSet.InTurn) Hud.Hide(Owner, hidden); }

    // The first of the UI systems also chooses which bar player 1 has, one for the keyboard or one for controllers, so this comes after it.
    private static void BeforeUi() {
        if (Owner == null || Turn.Now != null || !Session.InGame || !Owner.HasPosition) return;
        Plugin.Try("menu turn", () => {
            Turn.Begin(Owner, Hud.Of(Owner)?.Components);
            Skip(true);
            SwapState();
            if (!labels) { labels = true; Pads.ShowButtons(true); }
        });
    }
    private static bool labels;
    /// After the game's UI systems have run.
    public static void AfterUi() {
        if (Turn.Now == null) return;
        if (labels) { labels = false; Pads.ShowButtons(false); }
        Turn.End();
        SwapState();
        Skip(false);
        foreach (var s in postponed) Plugin.Try(s.GetIl2CppType().Name, s.Update);
    }
    // The game notes for each system whether it has something to do; without it, it is passed over without being told to stop.
    private static unsafe void Skip(bool skip) {
        for (int i = 0; i < postponed.Count; i++) {
            var note = Session.World.Unmanaged.GetWorldSystemState(postponed[i].m_StatePtr->WorldSystemStateIndex);
            if (skip) { notes[i] = note->ShouldRunSystemState; note->ShouldRunSystemState = ShouldRunSystemState.No; }
            else note->ShouldRunSystemState = notes[i];
        }
    }
    private static readonly ShouldRunSystemState[] notes = new ShouldRunSystemState[32];

    // ---- what the menu tells the server ----

    // ---- building ----

    // The game has one building mode, and it belongs to whoever has the menu. Its systems run in another part of the frame than
    // the menus, so they get a turn of their own, with the camera and the cursor of that player as well.
    private static readonly System.Type[] building = { typeof(BuildInventoryItemMenuMapper), typeof(BuildMenuMapper), typeof(ProjectM.CastleBuilding.Systems.BuildModeInputSystem),
        typeof(ProjectM.CastleBuilding.Systems.BuildModeSystem), typeof(ProjectM.CastleBuilding.BuildModeCloseSystem) };
    private static EntityQuery cameras, cursors, builds;
    private static byte[] ownCamera, ownCursor, ownPlace, ownTurn;
    // Where a guest points while building, seen from where they stand. The build mode reads it from the character, and on the client
    // only player 1's is kept up to date.
    private static void Point(EntityManager em, Player p, Camera camera) {
        // It stays in their view, above the menu.
        var seen = camera.WorldToViewportPoint((Vector3)(p.Position + p.Reach));
        var inside = new Vector3(Mathf.Clamp(seen.x, 0.04f, 0.96f), Mathf.Clamp(seen.y, 0.26f, 0.95f), 0);
        if (inside.x != seen.x || inside.y != seen.y) {
            var ray = camera.ViewportPointToRay(inside);
            if (new Plane(Vector3.up, (Vector3)p.Position).Raycast(ray, out float far)) p.Reach = (Unity.Mathematics.float3)ray.GetPoint(far) - p.Position;
        }
        var t = Ecs.Type<EntityInput>();
        if (!em.HasComponent(p.Character, t)) return;
        var i = em.GetComponentData<EntityInput>(p.Character);
        i.AimLength = Unity.Mathematics.math.length(p.Reach);
        i.AimDirection = i.AimLength > 0.01f ? p.Reach / i.AimLength : p.Facing;
        i.SetAllAimPositions(p.Position + p.Reach);
        em.SetComponentData(p.Character, i);
    }
    private static byte[] Pointed(Camera camera, byte[] cursor) {
        var c = Ecs.FromRaw<CursorPosition>(cursor);
        var at = Owner.Position + Owner.Reach;
        var seen = camera.WorldToViewportPoint((Vector3)at);
        c.ViewPosition = new Unity.Mathematics.float2(seen.x, seen.y);
        c.ScreenPosition = new Unity.Mathematics.float2(seen.x * camera.pixelWidth, seen.y * camera.pixelHeight);
        c.WorldPosition = c.WorldPositionPlayerPlane = c.WorldPositionPlayerPlaneProjection = c.WorldPositionPlayerPlaneTerrainProjection = c.WorldPositionFilterByHeightLevel = at;
        var bytes = Ecs.Raw(c);
        System.Array.Resize(ref bytes, cursor.Length);
        return bytes;
    }
    private static bool lentBuilding;
    // The client only keeps these for player 1, and the check whether something can be placed reads them from whoever places it.
    private static unsafe void Same<T>(EntityManager em, Entity from, Entity to) where T : unmanaged {
        if (!em.HasBuffer<T>(from) || em.HasBuffer<T>(to)) return;
        em.AddComponent(to, Ecs.Type<T>());
        var ours = em.GetBuffer<T>(to);
        ours.ResizeUninitialized(em.GetBuffer<T>(from).Length);
        var theirs = em.GetBuffer<T>(from);
        long size = (long)theirs.Length * sizeof(T);
        System.Buffer.MemoryCopy(theirs.GetUnsafePtr(), ours.GetUnsafePtr(), size, size);
    }
    private static void Complete(EntityManager em, Player p) {
        Entity from = Session.Players[0].User, to = p.User;
        Same<TileCollisionHistoryElement>(em, from, to); Same<TileGameplayHeightsHistoryElement>(em, from, to);
        Same<TileCollisionHistoryMetadataElement>(em, from, to); Same<TileDisabledCollisionHistoryElement>(em, from, to);
        if (!em.HasComponent(to, Ecs.Type<IsConnected>())) em.AddComponent(to, Ecs.Type<IsConnected>()); // so that the game keeps them up to date
        if (!em.HasComponent(p.Character, Ecs.Type<ControlledBy>())) em.PutBytes(p.Character, Ecs.Type<ControlledBy>(), Ecs.Raw(p.User));
    }

    private static ProjectM.Physics.PickingSystem picking;
    private static ProjectM.CastleBuilding.Systems.BuildModeSystem builder;
    private static void BeforeBuilding(ComponentSystemBase __instance) {
        if (Owner == null || Turn.Now != null || !Session.InGame || !Owner.HasPosition) return;
        Plugin.Try("building", () => {
            var camera = Views.Of(Owner)?.Camera;
            if (camera == null || cameras.IsEmpty) return;
            var em = Session.World.EntityManager;
            Complete(em, Owner);
            Turn.Begin(Owner, Hud.Of(Owner)?.Components);
            SwapState();
            Pads.ShowButtons(true);
            lentBuilding = true;
            LendSight(em, camera);
            if (builder != null && __instance.Pointer == builder.Pointer) { picking?.Update(); picked = true; } // what they point at
        });
    }
    private static bool picked;
    // The one camera and the one cursor the game knows of.
    private static bool lentSight;
    private static void LendSight(EntityManager em, Camera camera) {
            lentSight = true;
            Point(em, Owner, camera);
            LendEye(em, camera);
            ownCursor = null;
            if (cursors.IsEmpty) return;
            var at = cursors.GetSingletonEntity();
            ownCursor = em.Bytes(at, Ecs.Type<CursorPosition>());
            em.PutBytes(at, Ecs.Type<CursorPosition>(), Pointed(camera, ownCursor));
    }
    internal static void LendEye(EntityManager em, Camera camera) {
            ownCamera = null;
            if (cameras.IsEmpty) return;
            var eye = cameras.GetSingletonEntity();
            ownCamera = em.Bytes(eye, Ecs.Type<HybridCameraData>());
            var now = new byte[ownCamera.Length];
            unsafe { fixed (byte* b = now) Bars.Fill(b, camera); }
            em.PutBytes(eye, Ecs.Type<HybridCameraData>(), now);
            var place = Ecs.Type<Unity.Transforms.Translation>();
            ownPlace = em.HasComponent(eye, place) ? em.Bytes(eye, place) : null;
            if (ownPlace != null) em.SetComponentData(eye, new Unity.Transforms.Translation { Value = camera.transform.position });
            var turn = Ecs.Type<Unity.Transforms.Rotation>();
            ownTurn = em.HasComponent(eye, turn) ? em.Bytes(eye, turn) : null;
            if (ownTurn != null) em.SetComponentData(eye, new Unity.Transforms.Rotation { Value = camera.transform.rotation });
    }
    private static void ReturnSight(EntityManager em) {
            if (!lentSight) return;
            lentSight = false;
            if (ownCursor != null && !cursors.IsEmpty) em.PutBytes(cursors.GetSingletonEntity(), Ecs.Type<CursorPosition>(), ownCursor);
            ReturnEye(em);
    }
    internal static void ReturnEye(EntityManager em) {
            if (cameras.IsEmpty || ownCamera == null) return;
            var eye = cameras.GetSingletonEntity();
            em.PutBytes(eye, Ecs.Type<HybridCameraData>(), ownCamera);
            if (ownPlace != null) em.PutBytes(eye, Ecs.Type<Unity.Transforms.Translation>(), ownPlace);
            if (ownTurn != null) em.PutBytes(eye, Ecs.Type<Unity.Transforms.Rotation>(), ownTurn);
    }
    private static void AfterBuilding() {
        if (!lentBuilding) return;
        lentBuilding = false;
        Plugin.Try("building", () => ReturnSight(Session.World.EntityManager));
        Pads.ShowButtons(false);
        Turn.End();
        SwapState();
        if (picked) { picked = false; Plugin.Try("picking", () => picking.Update()); } // and player 1 again
    }

    // The ring of the cursor mode: this step keeps its place in the cursor, which is player 1's, and moves it with what it last heard.
    private static byte[] beforeRing;
    private static void BeforeRing() {
        beforeRing = null;
        if (Owner == null || !Building || cursors.IsEmpty) return;
        beforeRing = Session.World.EntityManager.Bytes(cursors.GetSingletonEntity(), Ecs.Type<CursorPosition>());
    }
    private static void AfterRing(GamepadCursorSystem __instance) {
        if (beforeRing == null) return;
        Plugin.Try("cursor", () => {
            Session.World.EntityManager.PutBytes(cursors.GetSingletonEntity(), Ecs.Type<CursorPosition>(), beforeRing);
            var ring = __instance._CursorParent?.ReticleImage;
            var camera = Views.Of(Owner)?.Camera;
            if (ring == null || camera == null) return;
            var at = camera.WorldToViewportPoint((Vector3)(Owner.Position + Owner.Reach));
            var area = camera.pixelRect;
            ring.rectTransform.position = new Vector3(area.x + at.x * area.width, area.y + at.y * area.height, 0);
        });
    }

    private static bool MayBuild() => Turn.Now == null || Turn.Now == Owner;
    /// A guest's character screen has no mirror to send its choice through, so the server half takes it and sets it.
    private static bool LooksChosen(CharacterCreationMenuMapper __instance) {
        var p = MenuSet.OwnerOf(__instance) ?? Session.Players[0];
        Plugin.Logger.LogInfo($"Looks chosen by {(p == null ? "player 1" : "player " + (p.Slot + 1))}");
        if (p == null || !Session.InGame || p.Slot == 0 && !Beginning.Choosing(p)) return true; // player 1 at a mirror: the game's own way
        var m = __instance;
        Plugin.Try("looks", () => Link.Send(Msg.Looks, w => {
            w.Write((byte)p.Slot);
            foreach (var i in new[] { m._SelectedBodyTypeIndex, m._SkinToneColorIndex, m._FaceIndex, m._EyeColorIndex, m._HairIndex, m._HairColorIndex, m._FeaturesIndex, m._AccessoriesIndex })
                w.Write((byte)i);
        }));
        void Close() => HUDMenuManager.CloseMenu(Session.World);
        if (MenuSet.Of(p) is { } set) set.Do(Close); else Close();
        Beginning.Chosen(p);
        return false;
    }

    private static void BeforeEvents() {
        if (Owner != null && Session.InGame) Plugin.Try("menu events", () => Events.Forward(Owner));
    }
}
