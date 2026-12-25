using System;
using System.Collections.Generic;
using ProjectM;
using ProjectM.UI;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SplitScreen.Client;

/// The help menu of the split screen: Select and Start together, or F7. Everybody opens their own, in their own part of the screen.
public class Panel {
    private static readonly Dictionary<Player, Panel> open = new();
    public static bool IsOpen(Player p) => p != null && (open.ContainsKey(p) || Mirror.IsOpen(p));

    private readonly Player player;
    private readonly RectTransform frame;
    private RectTransform window, focus;
    private readonly List<(string text, Action act)> rows = new();
    private readonly List<TextMeshProUGUI> lines = new();
    private int at;
    private bool options;
    private float nextMove;
    private const float Row = 57;

    private Panel(Player p) { player = p; frame = Hud.NewFrame(Look.Canvas); Put(); Build(); }
    private void Put() => Hud.Place(frame, Hud.AreaOf(player), 1440); // as large as the game's menus

    public static void Toggle(Player p) {
        if (Mirror.IsOpen(p)) { Mirror.Close(p); return; }
        if (IsOpen(p)) { Close(p); return; }
        if (Menus.IsOpen && !p.Dead && (Menus.Owner ?? Session.Players[0]) == p) HUDMenuManager.CloseMenu(Session.World);
        open[p] = new Panel(p);
        if (p.Slot == 0) Pads.Block(true);
        p.Controls?.Ignore();
    }
    public static void Close(Player p) {
        if (!open.Remove(p, out var panel)) return;
        UnityEngine.Object.Destroy(panel.frame.gameObject);
        p.Controls?.Ignore();
    }

    public static void Tick() {
        foreach (var p in new List<Player>(open.Keys)) if (Session.Players[p.Slot] != p) Close(p);
        foreach (var p in Session.Players) {
            if (p == null) continue;
            if (p.Slot > 0 && p.Pad != null && p.Pad.selectButton.isPressed && p.Pad.startButton.wasPressedThisFrame) Toggle(p);
            else if (p.Slot == 0 && Keyboard.current != null && Keyboard.current.f7Key.wasPressedThisFrame) Toggle(p);
            else if (open.TryGetValue(p, out var panel)) panel.Read();
            if (IsOpen(p)) p.Controls?.Ignore();
        }
        foreach (var p in open.Values) { p.Put(); if (p.frame.sizeDelta != p.size) p.Build(); }
        PressAsked();
        // The button that closed it does nothing in the game.
        var one = Session.Players[0];
        if (Pads.Blocked && !IsOpen(one) && !Bag.IsOpen(one) && !Held(one)) Pads.Block(false);
    }

    private static bool Held(Player p) {
        var g = p?.Pad; var k = p?.Slot == 0 ? Keyboard.current : null;
        return g != null && (g.buttonSouth.isPressed || g.buttonEast.isPressed || g.startButton.isPressed || g.selectButton.isPressed) ||
            k != null && (k.enterKey.isPressed || k.escapeKey.isPressed || k.f7Key.isPressed);
    }

    private void Read() {
        var g = player.Pad; var k = player.Slot == 0 ? Keyboard.current : null;
        float y = 0;
        if (g != null) { y = g.leftStick.ReadValue().y; if (g.dpad.up.isPressed) y = 1; if (g.dpad.down.isPressed) y = -1; }
        if (k != null) { if (k.upArrowKey.isPressed || k.wKey.isPressed) y = 1; if (k.downArrowKey.isPressed || k.sKey.isPressed) y = -1; }
        if (Mathf.Abs(y) < 0.5f) nextMove = 0;
        else if (Time.unscaledTime >= nextMove) {
            nextMove = Time.unscaledTime + (nextMove == 0 ? 0.35f : 0.12f);
            at = (at + (y > 0 ? -1 : 1) + rows.Count) % rows.Count;
            Mark();
        }
        if (g != null && g.buttonSouth.wasPressedThisFrame || k != null && k.enterKey.wasPressedThisFrame) rows[at].act();
        else if (g != null && g.buttonEast.wasPressedThisFrame || k != null && k.escapeKey.wasPressedThisFrame) { if (options) Show(false); else Close(player); }
    }

    private void Show(bool which) { options = which; at = 0; Build(); }

    private void Ask(Cheat what, Player target = null) {
        Link.Send(Msg.Cheat, w => { w.Write((byte)player.Slot); w.Write((byte)what); w.Write((byte)(target ?? player).Slot); });
        Close(player);
    }

    private Vector2 size;
    private void Build() {
        if (window != null) UnityEngine.Object.Destroy(window.gameObject);
        rows.Clear(); lines.Clear();
        if (options) {
            foreach (var o in Options.All) rows.Add((o.Label + ": " + (o.Value ? "Yes" : "No"), () => { o.Choose(!o.Value); if (o == Options.KeyboardOnly) Pads.Forget(); Build(); }));
            rows.Add(("Back", () => Show(false)));
        } else {
            rows.Add(("Resume Game", () => Close(player)));
            if (Options.Helper) {
                bool others = false;
                foreach (var p in Session.Players) if (p != null && p != player) {
                    others = true;
                    if (!player.Dead) rows.Add(("Go to " + p.Title, () => Ask(Cheat.GoTo, p)));
                }
                if (others && !player.Dead) rows.Add(("Bring everybody here", () => Ask(Cheat.BringAll)));
                foreach (var p in Session.Players) if (p != null && (p.Down || p.Dead)) rows.Add((p == player ? "Get back up" : "Help up " + p.Title, () => Ask(Cheat.Revive, p)));
                if (!player.Dead) rows.Add(("Back to where I was", () => Ask(Cheat.Unstick)));
            }
            if (!player.Dead && !player.Down) rows.Add(("Change how I look", () => { Close(player); if (!Menus.OpenLooks(player)) Mirror.Open(player); }));
            rows.Add(("Split screen options", () => Show(true)));
            foreach (var p in Session.Players) if (p != null && p.Slot > 0 && (p == player || player.Slot == 0 || p.State == State.Away))
                rows.Add((p == player ? "Leave the split screen" : "Remove " + p.Title, () => { Close(player); Session.Leave(p.Slot); }));
            if (Game is { } game) rows.Add(("Toggle Pause", () => { Close(player); game.OnButtonClick_Pause(); }));
            rows.Add(("Change Difficulty", () => Press(v => v.OnButtonClick_ChangeDifficulty())));
            rows.Add(("Save & Exit", () => Press(v => v.OnButtonClick_LeaveGame())));
            rows.Add(("Exit to Desktop", () => Press(v => v.OnButtonClick_ExitToDesktop())));
        }
        if (at >= rows.Count) at = 0;
        size = frame.sizeDelta;
        // A page like the game's System page.
        window = Look.Fill(frame, null, new Color(0, 0, 0, 0.706f));
        Look.Fill(window, "VBloodTracking_BG", Color.white);
        bool tall = size.y > 1000; // everything where the game has it, if there is room
        float top = size.y / 2, room = size.y - 70, logo = tall ? 152 : 90;
        Look.Box(window, "Logo02", new Vector2(0, top - (tall ? 158 : 28) - logo / 2), new Vector2(logo * 142 / 176, logo), Color.white);
        Look.Entry(window, options ? "Split screen options" : player.Title, top - (tall ? 335 : 138), 22).color = Look.Head;
        float y = top - (tall ? 383 : 182);
        float row = Mathf.Min(Row, (room - (top - y)) / rows.Count);
        focus = Look.Glow(window, row * 0.97f);
        for (int i = 0; i < rows.Count; i++) lines.Add(Look.Entry(window, rows[i].text, y - i * row, Mathf.Min(27.7f, row * 0.64f)));
        string choose = player.Pad != null ? Look.Sign(player.Pad, "A") : "Enter", leave = player.Pad != null ? Look.Sign(player.Pad, "B") : "Esc";
        var bar = Look.Box(window, null, new Vector2(0, -top + 24), new Vector2(size.x, 48), Color.black);
        Look.Write(bar, $"{choose} Select     {leave} {(options ? "Back" : "Close")}", default, new Vector2(size.x - 40, 40), 18, Look.Text, TextAlignmentOptions.Center);
        Mark();
    }
    private void Mark() {
        focus.anchoredPosition = lines[at].rectTransform.anchoredPosition;
        for (int i = 0; i < lines.Count; i++) lines[i].color = i == at ? Color.white : new Color(0.62f, 0.72f, 0.75f);
    }

    // ---- what the game's System page does ----

    private static EscapeMenuView Game { get { foreach (var v in Resources.FindObjectsOfTypeAll<EscapeMenuView>()) if (!v.gameObject.scene.IsValid()) return v; return null; } }
    private static readonly Dictionary<Player, (Action<EscapeMenuView> act, float until, float seen)> asked = new();
    /// Their own System page opens, and its button is pressed there: the game asks its own question, in their part of the screen.
    private void Press(Action<EscapeMenuView> act) {
        Close(player);
        void Open() => HUDMenuManager.GoToMenu(Session.World, HUDMenuType.FullscreenMenu, new Il2CppSystem.Nullable<FullscreenMenu.InitData>(new FullscreenMenu.InitData { MenuState = FullscreenMenuState.System }));
        if (MenuSet.Of(player) is { } set) set.Do(Open); else if (player.Slot == 0) Open(); else return;
        asked[player] = (act, Time.unscaledTime + 5, 0);
    }
    private static void PressAsked() {
        if (asked.Count == 0) return;
        foreach (var p in new List<Player>(asked.Keys)) {
            var (act, until, seen) = asked[p];
            if (Session.Players[p.Slot] != p || Time.unscaledTime > until) { asked.Remove(p); continue; }
            foreach (var v in UnityEngine.Object.FindObjectsOfType<EscapeMenuView>()) {
                if (v._PopupSystem == null || MenuSet.Around(v) != MenuSet.Of(p)) continue;
                if (seen == 0) { asked[p] = (act, until, Time.unscaledTime); break; } // the page itself takes a moment as well
                if (Time.unscaledTime < seen + 0.3f) break;
                asked.Remove(p);
                if (MenuSet.Of(p) is { } set) set.Do(() => act(v)); else act(v);
                break;
            }
        }
    }

    // ---- player 1's buttons go through the game, which would open a menu for each of the two ----

    private static float held; // since when the game's action for Select is kept back
    public static void BeforeInput(InputActionSystem s) {
        var pad = Session.Players[0]?.Pad;
        if (pad == null) { held = 0; return; }
        var begun = s._PerformedInputActions;
        bool select = pad.selectButton.isPressed, start = pad.startButton.wasPressedThisFrame;
        if (select && start) { held = 0; begun.Remove(ButtonInputAction.CharacterMenu); begun.Remove(ButtonInputAction.MapMenu); Toggle(Session.Players[0]); return; }
        if (select && pad.selectButton.wasPressedThisFrame && begun.Remove(ButtonInputAction.MapMenu)) held = Time.unscaledTime;
        else if (held > 0 && (!select || Time.unscaledTime > held + Wait)) { held = 0; begun.Add(ButtonInputAction.MapMenu); }
    }
    /// How long Select waits for Start, in seconds.
    public const float Wait = 0.2f;
}
