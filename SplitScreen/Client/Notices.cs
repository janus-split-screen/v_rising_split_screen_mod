using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace SplitScreen.Client;

/// Short messages at the top of the screen, or of the part of one player.
public static class Notices {
    private class Notice { public Player To; public string Text; public float Until; public RectTransform Frame; public TextMeshProUGUI Shown; }
    private static readonly List<Notice> all = new();
    private static float inGameSince;
    private static bool told;
    private static int pads;

    public static void Say(string text, Player to = null, float seconds = 5) {
        foreach (var n in all) if (n.Text == text && n.To == to) { n.Until = Time.unscaledTime + seconds; return; }
        all.Add(new Notice { To = to, Text = text, Until = Time.unscaledTime + seconds });
        Plugin.Logger.LogInfo("Notice" + (to == null ? "" : " for player " + (to.Slot + 1)) + ": " + text);
    }

    public static void Drop(string start) { foreach (var n in all) if (n.Text.StartsWith(start)) n.Until = 0; }

    public static void Tick() {
        if (Session.InGame) { if (inGameSince == 0) inGameSince = Time.unscaledTime; } else { inGameSince = 0; told = false; }
        int n = 0;
        foreach (var pad in Pads.Real()) n++;
        if (n > pads) told = false; // another controller
        pads = n;
        if (!told && inGameSince > 0 && Time.unscaledTime > inGameSince + 6) {
            told = true;
            bool awaited = false;
            foreach (var p in Session.Players) if (p?.State == State.Away) awaited = true;
            if (Options.Notices && !Launch.Arranged && !awaited && Session.Count < 4 && !(Session.Players[0]?.Pad == null && n < 1)) Say($"Press {Look.Sign(null, "Start")} on another controller to join", null, 9);
        }

        var lines = new Dictionary<object, int>();
        for (int i = all.Count - 1; i >= 0; i--) {
            var m = all[i];
            if (Time.unscaledTime < m.Until && (m.To == null || m.To == Session.Players[m.To.Slot])) continue;
            if (m.Frame != null) Object.Destroy(m.Frame.gameObject);
            all.RemoveAt(i);
        }
        foreach (var m in all) {
            if (m.Frame == null) {
                m.Frame = Hud.NewFrame(Look.Canvas);
                var back = Look.Box(m.Frame, "HUD_SmallVerticalGradient", default, new Vector2(100, 46), new Color(0, 0, 0, 0.75f));
                back.anchorMin = back.anchorMax = new Vector2(0.5f, 1);
                m.Shown = Look.Write(back, m.Text, default, new Vector2(1000, 40), 24, Look.Text, TextAlignmentOptions.Center);
                back.sizeDelta = new Vector2(Mathf.Min(m.Shown.preferredWidth, 1000) + 70, 46);
            }
            var area = m.To == null ? new Rect(0, 0, 1, 1) : Hud.AreaOf(m.To);
            Hud.Place(m.Frame, area);
            object key = (object)m.To ?? "all";
            lines.TryGetValue(key, out int line); lines[key] = line + 1;
            m.Shown.transform.parent.Cast<RectTransform>().anchoredPosition = new Vector2(0, (area.width < 0.75f ? -270 : -150) - 54 * line); // in a narrow part below the quests and the map
        }
    }
}
