using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.UI;
using UnityEngine;
using Unity.Mathematics;

namespace SplitScreen.Client;

/// A guest's own wheel of powers and emotes: one more instance of the game's, handed the guest's buttons in the game's own form.
public class Wheel {
    private readonly Player player;
    private readonly ActionWheelSystem system;
    private readonly RectTransform frame;
    private bool placed;
    /// While it is open the right stick chooses on it, and nothing else is done in the game.
    public bool Open { get; private set; }
    /// What the game would note for them in ActionWheelSystem.IsWheelActive.
    public bool Flag { get; private set; }

    public Wheel(Player p, ActionWheelSystem s, RectTransform on) { player = p; system = s; frame = on; }

    private static readonly IntPtr method = Input.Listener(typeof(ActionWheelSystem));
    private readonly HashSet<ButtonInputAction> before = new();

    /// In the player's turn, after the system has run.
    public void Update() {
        if (!placed) {
            if (system._PowerWheel == null || system._EmotesWheel == null || system._SocialWheel == null) return;
            foreach (var w in new[] { system._PowerWheel, system._EmotesWheel, system._SocialWheel }) w.transform.SetParent(frame, false);
            placed = true;
        }
        if (player.Controls == null) return;
        bool free = !player.Down && !player.Dead && Menus.Owner != player && !MenuSet.Open(player) && !Bag.IsOpen(player) && !Panel.IsOpen(player);
        if (!free) { before.Clear(); if (Open) { system.HideCurrentWheel(); Open = Flag = false; } return; }
        bool build = Open && player.Controls.Down.Contains(ButtonInputAction.Menu_Left) && system._CurrentActiveWheel == system._PowerWheel;
        if (build) { // the wheel's way to build; that mode is there once, and has to be lent to them
            system.HideCurrentWheel(); Open = Flag = ActionWheelSystem.IsWheelActive = false;
            before.Clear(); before.UnionWith(player.Controls.Held);
            Menus.Build(player);
            return;
        }
        Events.Catch(player, Hand);
        Flag = ActionWheelSystem.IsWheelActive;
        Open = system._CurrentActiveWheel != null;
        Centre(system, frame);
        if (MenuSet.Of(player)?.Banner is { } b) system._InputReminderBanner = b;
    }

    // The game puts it in the middle of the screen.
    public static void Centre(ActionWheelSystem system, RectTransform frame) {
        var w = system._CurrentActiveWheel;
        if (w == null || w.Center == null) return;
        // Its name is below it, and below that the line with the buttons: smaller where a view is too low for all of it.
        float fit = Mathf.Min(1, frame.sizeDelta.y / 2 / 534);
        if (!Mathf.Approximately(w.transform.localScale.x, fit)) w.transform.localScale = new Vector3(fit, fit, 1);
        var want = frame.TransformPoint(frame.rect.center);
        var off = want - w.Center.transform.position;
        if (off.sqrMagnitude > 0.25f) w.transform.position += off;
    }

    private void Hand() {
        var held = player.Controls.Held;
        using var state = new Input(before.Where(b => !held.Contains(b)), held.Where(b => !before.Contains(b)), held, player.Controls);
        before.Clear(); before.UnionWith(held);
        state.Give(system, method);
    }

    /// The buttons of one frame as the game hands them to whoever listens. Its record ends in a row of numbers for the sticks that the
    /// interop layer leaves out, so this is made by hand.
    internal sealed unsafe class Input : IDisposable {
        /// The method that a system of the game listens with, and a way to call it.
        public static IntPtr Listener(Type system) => (IntPtr)system.GetFields(BindingFlags.NonPublic | BindingFlags.Static).First(f => f.Name.StartsWith("NativeMethodInfoPtr_HandleInput")).GetValue(null);
        public void Give(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase system, IntPtr listener) {
            void* argument = (void*)Memory;
            IntPtr error = IntPtr.Zero;
            IL2CPP.il2cpp_runtime_invoke(listener, system.Pointer, &argument, ref error);
            if (error != IntPtr.Zero) Il2CppException.RaiseExceptionIfNecessary(error);
        }

        public readonly IntPtr Memory;
        private readonly IntPtr[] lists = new IntPtr[3];
        public static readonly int Size = SizeOf();
        private static int SizeOf() { uint align = 0; return IL2CPP.il2cpp_class_value_size(Il2CppClassPointerStore<InputState>.NativeClassPtr, ref align); }

        public Input(IEnumerable<ButtonInputAction> up, IEnumerable<ButtonInputAction> down, IEnumerable<ButtonInputAction> held, Controls from) {
            Memory = Marshal.AllocHGlobal(Size + 16);
            for (int i = 0; i < Size + 16; i++) ((byte*)Memory)[i] = 0;
            *(int*)Memory = (int)ControllerType.Gamepad;
            var all = new[] { up.ToArray(), down.ToArray(), held.ToArray() };
            for (int i = 0; i < 3; i++) {
                // A pointer to the contents, how many there are and how many fit; the allocator after that isn't asked.
                lists[i] = Marshal.AllocHGlobal(64 + all[i].Length * 4);
                for (int k = 0; k < 64; k++) ((byte*)lists[i])[k] = 0;
                *(IntPtr*)lists[i] = lists[i] + 64;
                ((int*)lists[i])[2] = ((int*)lists[i])[3] = all[i].Length;
                for (int k = 0; k < all[i].Length; k++) ((int*)(lists[i] + 64))[k] = (int)all[i][k];
                *(IntPtr*)(Memory + 8 + 8 * i) = lists[i];
            }
            foreach (AnalogInputAction a in Enum.GetValues(typeof(AnalogInputAction))) {
                int bit = (int)a, at = math.tzcnt(bit);
                if (bit == 0 || (bit & bit - 1) != 0 || 32 + 4 * at + 4 > Size) continue; // some stand for two
                ((float*)(Memory + 32))[at] = a switch { AnalogInputAction.MoveX => from.Move.x, AnalogInputAction.MoveY => from.Move.y, AnalogInputAction.AimX => from.Aim.x, AnalogInputAction.AimY => from.Aim.y, _ => from.Axis(a) };
            }
        }
        public void Dispose() { foreach (var l in lists) Marshal.FreeHGlobal(l); Marshal.FreeHGlobal(Memory); }
    }
}
