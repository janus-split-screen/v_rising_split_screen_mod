using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.Network;
using ProjectM.UI;
using TMPro;
using Unity.Collections;
using UnityEngine;

namespace SplitScreen.Client;

/// A new world for a group that a launcher has set up. The game lets nobody else in before player 1 has a character. So everybody gets one
/// at once, behind a curtain, still in its coffin; then all of them have the game's own character screen at the same time, each in their
/// part of the screen, and when the last one has finished they rise together.
public static class Beginning {
    private enum Stage { None, Making, Gathering, Choosing, Settling, Rising }
    private static Stage stage;
    private static object world;
    private static float since, asked, opened, ready;
    private static int tries;
    private static readonly Dictionary<Player, float> choosing = new(); // and since when
    private static readonly HashSet<Player> done = new(), seen = new();
    private static RectTransform curtain;
    private static TextMeshProUGUI words;
    private static readonly Dictionary<Player, RectTransform> waiting = new();

    /// They get the character screen from here, not on their own.
    public static bool Waits(Player p) => stage is Stage.Making or Stage.Gathering or Stage.Choosing or Stage.Settling;
    public static bool Choosing(Player p) => choosing.ContainsKey(p);
    public static bool Rising => stage == Stage.Rising;
    /// Player 1's camera isn't back from the first character screen for certain.
    public static bool Early => stage is Stage.Making or Stage.Gathering or Stage.Choosing;
    /// The game opens the coffin's own menu again and again while player 1 lies there, over their character screen.
    public static void Init() {
        foreach (var t in new[] { typeof(SpawnMenuMapper), typeof(DeathMenuSystem) })
            Plugin.Patches.Patch(HarmonyLib.AccessTools.Method(t, "OnUpdate"), prefix: new HarmonyLib.HarmonyMethod(typeof(Beginning), nameof(CoffinMenu)));
    }
    private static bool CoffinMenu() => stage is not (Stage.Choosing or Stage.Settling or Stage.Rising);
    /// This world was begun together, so nobody has to be told how to catch up.
    public static bool Together { get; private set; }

    public static void Tick() {
        if (!ReferenceEquals(world, Session.World)) { world = Session.World; End(); Together = false; }
        var one = Session.Players[0];
        float now = Time.unscaledTime;
        switch (stage) {
            case Stage.None:
                if (Session.InGame || Launch.Expected < 2 || Together || one == null || !Link.Connected || Menus.Type != HUDMenuType.CharacterCreationMenu) { since = now; return; }
                Curtain("Everybody's vampire is being made");
                if (now < since + 1) return;
                Together = true; tries = 0; asked = 0; Go(Stage.Making);
                break;
            case Stage.Making:
                if (Session.InGame) { one.NewLooks = true; Go(Stage.Gathering); break; }
                if (now < asked + 6) return;
                if (tries > 4) { Plugin.Logger.LogWarning("No character for player 1: back to the game's own way"); End(); return; }
                asked = now;
                var name = new string(Launch.NameOf(0).Where(char.IsLetterOrDigit).Take(16).ToArray());
                if (name.Length < 2) name = "Player1";
                if (tries++ > 0) name += (char)('A' + tries - 2);
                Events.Send(one, new CreateCharacterEvent { Name = new FixedString64Bytes(name) });
                break;
            case Stage.Gathering:
                Curtain("Everybody's vampire is being made");
                int here = Session.Players.Count(p => p != null && p.HasPosition && p.State == State.Playing && (p.Slot == 0 || MenuSet.Of(p) != null));
                if (now < since + 3 || here < Launch.Expected && now < since + 60) return;
                // The coffin's own menu comes a moment after them, and would take the place of the character screen.
                if (Menus.Type != HUDMenuType.WakeUpMenu && now < since + 30) { ready = now; return; }
                if (now < ready + 0.5f) return;
                foreach (var p in Session.Players) if (p != null && p.HasPosition && p.NewLooks && Menus.OpenLooks(p)) { p.NewLooks = false; choosing[p] = now; }
                opened = now; Go(Stage.Choosing);
                break;
            case Stage.Choosing:
                if (now > opened + 1.5f && choosing.Keys.All(p => done.Contains(p) || MenuSet.TypeOf(p) == HUDMenuType.CharacterCreationMenu)) Lift();
                // Whoever comes only now gets the screen at once, not when the others have finished.
                foreach (var p in Session.Players)
                    if (p != null && p.Slot > 0 && p.NewLooks && p.HasPosition && p.State == State.Playing && !choosing.ContainsKey(p) && MenuSet.Of(p) != null && now > p.LooksAsked + 0.5f) {
                        p.LooksAsked = now;
                        if (Menus.OpenLooks(p)) { p.NewLooks = false; choosing[p] = opened = now; }
                    }
                foreach (var p in choosing.Keys.ToList()) {
                    if (Session.Players[p.Slot] != p) { choosing.Remove(p); continue; }
                    if (done.Contains(p)) continue;
                    var type = MenuSet.TypeOf(p);
                    if (type == HUDMenuType.CharacterCreationMenu) { seen.Add(p); continue; }
                    // The game's request for the coffin's menu can still come after ours.
                    if (type == HUDMenuType.WakeUpMenu) seen.Remove(p);
                    if (now < choosing[p] + 0.5f) continue;
                    // Left without choosing: then they stay as they are.
                    if (seen.Contains(p) || now > opened + 20) { Plugin.Logger.LogInfo($"Player {p.Slot + 1} keeps the looks they have"); Chosen(p); }
                    else { choosing[p] = now; Menus.OpenLooks(p); }
                }
                var last = choosing.Keys.Where(p => !done.Contains(p)).ToList();
                foreach (var p in done) Wait(p, last);
                if (last.Count > 0) return;
                foreach (var p in choosing.Keys) {
                    Cover(p, "");
                    if (p.Slot > 0 && MenuSet.TypeOf(p) != HUDMenuType.None) MenuSet.Of(p)?.Do(() => HUDMenuManager.CloseMenu(Session.World));
                }
                choosing.Clear();
                Go(Stage.Settling);
                break;
            case Stage.Settling:
                // A guest's character is put in its coffin some time after it was made; a quick group is ready before that.
                foreach (var p in waiting.Keys.ToList()) Cover(p, now < since + 1 ? "" : "Night falls");
                if (now < since + 0.3f || now < since + 20 && Session.Players.Any(p => p != null && p.HasPosition && !p.Asleep)) return;
                asked = now + 0.4f; Go(Stage.Rising);
                break;
            case Stage.Rising:
                // Out of the dark, in which the eye gets used to the crypt, and all of them at the same moment.
                foreach (var (p, f) in waiting) {
                    if (f == null) continue;
                    Hud.Place(f, Hud.AreaOf(p));
                    var g = f.GetComponent<CanvasGroup>(); if (g == null) g = f.gameObject.AddComponent<CanvasGroup>();
                    g.alpha = 1 - Mathf.Clamp01((now - since - 0.7f) / 1.2f);
                }
                if (now < since + 0.7f) Views.Align();
                if (now > asked) { asked = now + 0.7f; foreach (var p in Session.Players) if (p != null && p.Asleep) Link.Send(Msg.Wake, w => w.Write((byte)p.Slot)); }
                if (now > since + 2.5f && !Session.Players.Any(p => p != null && p.Asleep) || now > since + 15) End();
                break;
        }
    }
    public static void Chosen(Player p) { if (choosing.ContainsKey(p) && done.Add(p)) p.Controls?.Ignore(); }

    private static void Go(Stage next) { stage = next; since = Time.unscaledTime; Plugin.Logger.LogInfo("Beginning: " + next); }
    private static void End() {
        Lift(); stage = Stage.None; choosing.Clear(); done.Clear(); seen.Clear();
        foreach (var f in waiting.Values) if (f != null) UnityEngine.Object.Destroy(f.gameObject);
        waiting.Clear();
    }

    private static RectTransform Dark(string text, out TextMeshProUGUI shown) {
        var f = Hud.NewFrame(Look.Canvas);
        var back = Look.Box(f, null, default, default, new Color(0.01f, 0.012f, 0.018f, 1));
        back.anchorMin = Vector2.zero; back.anchorMax = Vector2.one; back.offsetMin = back.offsetMax = Vector2.zero;
        Look.Box(f, "Divider_Big_02", new Vector2(0, -34), new Vector2(520, 10), Color.white);
        shown = Look.Write(f, text, default, new Vector2(1100, 50), 30, Look.Head, TextAlignmentOptions.Center);
        return f;
    }
    private static void Curtain(string text) {
        if (curtain == null) curtain = Dark(text, out words);
        Hud.Place(curtain, new Rect(0, 0, 1, 1));
        words.text = text + new string('.', (int)(Time.unscaledTime * 2) % 4);
    }
    private static void Lift() { if (curtain != null) UnityEngine.Object.Destroy(curtain.gameObject); curtain = null; }
    private static void Wait(Player p, List<Player> whom) {
        if (whom.Count == 0) return;
        Cover(p, "Waiting for " + string.Join(" and ", whom.Select(w => w.Title)));
    }
    private static void Cover(Player p, string text) {
        if (!waiting.TryGetValue(p, out var f) || f == null) f = waiting[p] = Dark(text, out _);
        Hud.Place(f, Hud.AreaOf(p));
        var t = f.GetComponentInChildren<TextMeshProUGUI>();
        if (t.text != text) t.text = text;
        if (text == "") foreach (var i in f.GetComponentsInChildren<UnityEngine.UI.Image>()) if (i.rectTransform.sizeDelta.x > 1) i.enabled = false; // the line under it
    }
}
