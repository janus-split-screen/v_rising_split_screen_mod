using System.Collections.Generic;
using System.Runtime.InteropServices;
using Buffer = System.Buffer;
using HarmonyLib;
using ProjectM;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Users;
using System.Linq;

namespace SplitScreen.Client;

/// Who holds which controller. The game reads all controllers as one, so its own actions are limited to what player 1 uses.
public static class Pads {
    public static InputActionSystem System;
    private static int known = -1;
    private static bool dirty = true;

    public static void Init() {
        Plugin.Patches.Patch(AccessTools.Method(typeof(InputActionSystem), "OnButtonPressed"), prefix: new HarmonyMethod(typeof(Pads), nameof(ButtonPressed)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(InputActionSystem), "IsGamepadPressed"), postfix: new HarmonyMethod(typeof(Pads), nameof(GamepadPressed)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(InputActionSystem), "LoadInputActions"), postfix: new HarmonyMethod(typeof(Pads), nameof(Assign)));
    }

    public static void Assign() => dirty = true;
    public static bool Greet; // player 1's controller was named by the launcher, and they haven't touched it yet

    // Which buttons the game's UI shows depends on the kind of controller, and which binding of an action it looks up on a filter in
    // the list of actions. That one is only put there for reading: set properly, it would change what player 1 can press.
    private static int shown;
    private static (ControllerType, ControllerType) heldTypes;
    private static System.IntPtr heldIn;
    private const int FilterAt = 0x30, FilterSize = 0x60;
    private static readonly byte[] heldFilter = new byte[FilterSize];
    private static InputBinding filter;
    private static Il2CppSystem.Collections.Generic.Dictionary<InputActionSystem.ButtonInputDisplayInfoCacheKey, BindingDisplayInfo> buttonMemory, heldButtons;
    private static Il2CppSystem.Collections.Generic.Dictionary<InputActionSystem.AnalogInputDisplayInfoCacheKey, BindingDisplayInfo> stickMemory, heldSticks;
    private static global::System.IntPtr memoryOf;
    private static int memoryVersion;
    /// While a guest's part of the UI is filled in, it shows a controller's buttons also if player 1 uses the keyboard.
    public static unsafe void ShowButtons(bool on) {
        if (!on) {
            if (shown == 0 || --shown > 0) return;
            (System._ControllerType, System._TrueControllerType) = heldTypes;
            if (heldIn != global::System.IntPtr.Zero && System._LoadedInputActions?.Pointer == heldIn) Marshal.Copy(heldFilter, 0, heldIn + FilterAt, FilterSize);
            heldIn = global::System.IntPtr.Zero;
            if (heldButtons != null) (System._ButtonBidingDisplayCache, System._AnalogBindingDisplayCache) = (heldButtons, heldSticks);
            heldButtons = null; heldSticks = null;
            return;
        }
        if (shown++ > 0) return;
        heldTypes = (System._ControllerType, System._TrueControllerType);
        if (heldTypes.Item1 == ControllerType.Gamepad) return;
        System._ControllerType = System._TrueControllerType = ControllerType.Gamepad;
        if (System._LoadedInputActions == null) return;
        filter = System.GetBindingMaskFromControllerType(ControllerType.Gamepad);
        // What has been looked up is remembered without the kind of controller, so there is a second memory for this.
        if (memoryOf != System.Pointer || memoryVersion != System.InputChangeVersion) {
            memoryOf = System.Pointer; memoryVersion = System.InputChangeVersion;
            buttonMemory = new(); stickMemory = new();
        }
        (heldButtons, heldSticks) = (System._ButtonBidingDisplayCache, System._AnalogBindingDisplayCache);
        (System._ButtonBidingDisplayCache, System._AnalogBindingDisplayCache) = (buttonMemory, stickMemory);
        heldIn = System._LoadedInputActions.Pointer;
        Marshal.Copy(heldIn + FilterAt, heldFilter, 0, FilterSize);
        *(long*)(heldIn + FilterAt) = 1;
        Buffer.MemoryCopy((void*)(filter.Pointer + 0x10), (void*)(heldIn + FilterAt + 8), FilterSize - 8, FilterSize - 8);
    }

    public static IEnumerable<Gamepad> Real() {
        var all = Gamepad.all;
        for (int i = 0; i < all.Count; i++) if (System?._FakeGamepad == null || all[i].deviceId != System._FakeGamepad.deviceId) yield return all[i];
    }

    public static void Tick() {
        if (System == null || System.World == null || !System.World.IsCreated) {
            System = null;
            foreach (var w in World.s_AllWorlds) if (w.IsCreated && System == null) System = w.GetExistingSystemManaged<InputActionSystem>();
            if (System == null) return;
            dirty = true;
        }
        int n = 0;
        foreach (var pad in Real()) {
            n++;
            var owner = Session.OfPad(pad);
            if (owner != null || !pad.added) continue;
            var host = Session.Players[0];
            if (Session.InGame && pad.startButton.wasPressedThisFrame) Session.Join(pad, Launch.SeatFor(pad));
            else if (host != null && host.Pad == null && !Options.KeyboardOnly && AnyButton(pad) && Launch.MayHost(pad)) host.Pad = pad;
            else continue;
            dirty = true;
        }
        foreach (var p in Session.Players) if (p?.Pad != null && !p.Pad.added) {
            p.Pad = null; dirty = true;
            if (p.Slot > 0) { p.Controls?.Dispose(); p.Controls = null; p.State = State.Away; }
            if (Session.InGame) Notices.Say($"{p.Title}'s controller is gone. Press {Look.Sign(null, p.Slot == 0 ? "A" : "Start")} on any free one", null, 15);
        }
        if (n != known) { known = n; dirty = true; }
        if (dirty && System._LoadedInputActions != null) { dirty = false; Limit(); }
    }

    public static bool AnyButton(Gamepad p) => p.buttonSouth.wasPressedThisFrame || p.buttonEast.wasPressedThisFrame || p.buttonWest.wasPressedThisFrame || p.buttonNorth.wasPressedThisFrame
        || p.leftShoulder.wasPressedThisFrame || p.rightShoulder.wasPressedThisFrame || p.leftTrigger.wasPressedThisFrame || p.rightTrigger.wasPressedThisFrame;

    /// Until player 1 has taken a controller, they may use any that no guest holds.
    private static bool IsHosts(InputDevice d) {
        var pad = d.TryCast<Gamepad>();
        if (pad == null) return true;
        var host = Session.Players[0];
        return host?.Pad != null ? host.Pad.deviceId == pad.deviceId : !Options.KeyboardOnly && Session.OfPad(pad) == null && Launch.MayHost(pad);
    }

    /// Player 1 chose between having a controller or not.
    public static void Forget() { if (Options.KeyboardOnly && Session.Players[0] != null) Session.Players[0].Pad = null; dirty = true; }

    // While player 1 is in the help menu the game hears nothing from them.
    private static List<InputAction> blocked;
    public static bool Blocked => blocked != null;
    public static void Block(bool on) {
        if (on == Blocked) return;
        if (on) {
            blocked = new();
            foreach (var map in System._LoadedInputActions.actionMaps) foreach (var a in map.actions) if (a.enabled) { blocked.Add(a); a.Disable(); }
        } else { foreach (var a in blocked) a.Enable(); blocked = null; }
    }

    // Setting the asset's device list directly crashes the game (the interop layer garbles a Nullable struct); going through
    // an InputUser does the same thing without one.
    private static InputUser host;
    private static InputActionAsset limited;
    private static void Limit() {
        var asset = System._LoadedInputActions;
        if (!host.valid) host = InputUser.CreateUserWithoutPairedDevices();
        if (limited == null || limited.Pointer != asset.Pointer) { host.AssociateActionsWithUser(asset.Cast<IInputActionCollection>()); limited = asset; }
        var all = InputSystem.devices;
        var paired = new HashSet<int>();
        var now = host.pairedDevices;
        for (int i = now.Count - 1; i >= 0; i--) { var d = now[i]; if (IsHosts(d)) paired.Add(d.deviceId); else host.UnpairDevice(d); }
        for (int i = 0; i < all.Count; i++) if (IsHosts(all[i]) && !paired.Contains(all[i].deviceId)) InputUser.PerformPairingWithDevice(all[i], host);
    }

    // A guest's button must not switch player 1 between keyboard and controller.
    private static bool ButtonPressed(InputControl button) => button == null || IsHosts(button.device);
    private static void GamepadPressed(ref bool __result) {
        if (!__result) return;
        __result = false;
        foreach (var p in Real()) if (IsHosts(p) && (AnyButton(p) || p.leftStick.ReadValue().sqrMagnitude > 0.1f || p.rightStick.ReadValue().sqrMagnitude > 0.1f || p.startButton.isPressed || p.selectButton.isPressed)) __result = true;
    }
}

/// A guest's own copy of the game's actions, with the bindings that the user has set, listening to one controller.
public class Controls {
    private readonly InputActionAsset asset;
    private readonly InputUser user;
    private readonly List<(InputAction action, ButtonInputAction what)> buttons = new();
    // Actions that wait for a tap or a hold, as the game's own reading of player 1's controller does: Y and holding Y are two things.
    private readonly HashSet<ButtonInputAction> timed = new();
    private readonly List<(InputAction action, AnalogInputAction what)> sticks = new();
    public readonly HashSet<ButtonInputAction> Down = new(), Held = new();
    private readonly HashSet<ButtonInputAction> ignored = new();
    public float2 Move, Aim;
    public SyncedButtonInputAction Buttons;

    private static readonly (ButtonInputAction, SyncedButtonInputAction)[] synced = {
        (ButtonInputAction.Interact, SyncedButtonInputAction.Interact), (ButtonInputAction.Primary, SyncedButtonInputAction.Primary),
        (ButtonInputAction.WeaponSkill1, SyncedButtonInputAction.WeaponSkill1), (ButtonInputAction.WeaponSkill2, SyncedButtonInputAction.WeaponSkill2),
        (ButtonInputAction.TravelSkill, SyncedButtonInputAction.TravelSkill), (ButtonInputAction.CliffJump, SyncedButtonInputAction.CliffJump),
        (ButtonInputAction.OffensiveSpell, SyncedButtonInputAction.OffensiveSpell), (ButtonInputAction.DefensiveSpell, SyncedButtonInputAction.DefensiveSpell),
        (ButtonInputAction.UltimateSpell, SyncedButtonInputAction.UltimateSpell), (ButtonInputAction.Ability4, SyncedButtonInputAction.Ability4),
        (ButtonInputAction.Respawn, SyncedButtonInputAction.Respawn), (ButtonInputAction.AutoMove, SyncedButtonInputAction.AutoMove),
        (ButtonInputAction.Interrupt, SyncedButtonInputAction.Interrupt),
    };

    private readonly Gamepad pad;
    private float mapSince; // Select waits a moment: with Start it opens the help menu

    public Controls(Gamepad pad) {
        this.pad = pad;
        var source = Pads.System._LoadedInputActions;
        asset = UnityEngine.Object.Instantiate(source);
        user = InputUser.PerformPairingWithDevice(pad);
        user.AssociateActionsWithUser(asset.Cast<IInputActionCollection>());
        // Only the bindings of the controller layout that is chosen in the game's options.
        var groups = Pads.System.GetBindingMaskFromControllerType(ControllerType.Gamepad).groups.Split(';');
        foreach (var map in asset.actionMaps) foreach (var a in map.actions) for (int i = 0; i < a.bindings.Count; i++) {
            var b = a.bindings[i];
            if (!b.isComposite && !(b.groups ?? "").Split(';').Any(groups.Contains)) InputActionRebindingExtensions.ApplyBindingOverride(a, i, "");
        }
        foreach (var kv in Pads.System._ButtonInputActions) { var a = asset.FindAction(kv.Key.id.ToString()); if (a != null) buttons.Add((a, kv.Value)); }
        foreach (var (a, w) in buttons) {
            bool waits = !string.IsNullOrEmpty(a.interactions);
            for (int i = 0; i < a.bindings.Count && !waits; i++) { var b = a.bindings[i]; waits = !string.IsNullOrEmpty(b.effectivePath) && !string.IsNullOrEmpty(b.effectiveInteractions); }
            if (waits) timed.Add(w);
        }
        foreach (var kv in Pads.System._AnalogInputActions) { var a = asset.FindAction(kv.Key.id.ToString()); if (a != null) sticks.Add((a, kv.Value)); }
        asset.Enable();
    }

    public float Axis(AnalogInputAction what) {
        foreach (var (a, w) in sticks) if (w == what) return a.ReadValue<float>();
        return 0;
    }

    // MoveX, AimX and so on always read 0 on a controller; the game uses these instead.
    private float2 Stick(AnalogInputAction what) {
        foreach (var (a, w) in sticks) if (w == what) { var v = a.ReadValue<UnityEngine.Vector2>(); return new float2(v.x, v.y); }
        return default;
    }

    private Il2CppSystem.Collections.Generic.Dictionary<InputAction, AnalogInputAction> analog;
    /// In the form in which the game keeps its own.
    public Il2CppSystem.Collections.Generic.Dictionary<InputAction, AnalogInputAction> Analog {
        get {
            if (analog == null) { analog = new(); foreach (var (a, w) in sticks) analog.Add(a, w); }
            return analog;
        }
    }

    /// What is held now doesn't count until it is let go: the button that closed a menu is no move in the game.
    public void Ignore() {
        foreach (var (a, w) in buttons) if (a.IsPressed()) ignored.Add(w);
        Held.ExceptWith(ignored); Down.Clear();
        Buttons = 0; Move = Aim = default; mapSince = 0;
    }

    public void Read() {
        Down.Clear();
        foreach (var (a, w) in buttons) {
            if (timed.Contains(w)) { Wait(a, w); continue; }
            if (!a.IsPressed()) {
                if (w == ButtonInputAction.MapMenu) { if (mapSince > 0 && !Held.Contains(w) && !ignored.Contains(w)) Down.Add(w); mapSince = 0; }
                Held.Remove(w); ignored.Remove(w);
            }
            else if (ignored.Contains(w)) continue;
            else if (w == ButtonInputAction.MapMenu && !Held.Contains(w) && pad.selectButton.isPressed && Menus.Owner?.Controls != this && Waits()) continue;
            else if (Held.Add(w)) Down.Add(w);
        }
        Move = Stick(AnalogInputAction.MoveVector2);
        if (math.lengthsq(Move) > 1) Move = math.normalize(Move);
        Aim = Stick(AnalogInputAction.AimVector2);
        Buttons = 0;
        foreach (var (from, to) in synced) if (Held.Contains(from)) Buttons |= to;
    }

    // A hold counts from when it is long enough until it is let go; a tap counts for the moment it is let go.
    private void Wait(InputAction a, ButtonInputAction w) {
        bool touched = a.IsPressed(), done = a.WasPerformedThisFrame();
        if (ignored.Contains(w)) { if (!touched) ignored.Remove(w); Held.Remove(w); return; }
        if (done || touched && a.phase == InputActionPhase.Performed) { if (Held.Add(w)) Down.Add(w); }
        else Held.Remove(w);
    }

    private bool Waits() {
        if (mapSince == 0) mapSince = UnityEngine.Time.unscaledTime;
        return UnityEngine.Time.unscaledTime < mapSince + Panel.Wait;
    }

    public void Dispose() {
        if (asset != null) { asset.Disable(); UnityEngine.Object.Destroy(asset); }
        if (user.valid) user.UnpairDevicesAndRemoveUser();
    }
}
