using System;
using System.IO;
using System.Linq;
using BepInEx;
using ProjectM;
using TMPro;
using UnityEngine;

namespace SplitScreen.Client;

/// Starting a world takes minutes, most of which the game's bar stands still: its server is getting ready, in a program of its own. That
/// writes down what it does, and this shows it: which part, how much of it, and for how long already.
public static class Loading {
    private static GameBootstrap game;
    private static float since, next, started;
    private static string log, stage = "";
    private static long read;
    private static DateTime begun;
    private static int scenes, asked, loaded, bridge;
    private static bool running, engine, header;
    private static RectTransform frame, fill;
    private static TextMeshProUGUI words, detail;
    private static float part, shownPart;

    // "To access the game's communication features, you must meet the minimum age": nobody here needs the chat. Only the box goes, the setting stays.
    public static void Patch(HarmonyLib.Harmony h) => h.Patch(HarmonyLib.AccessTools.Method(typeof(ProjectM.UI.ConnectingView), "Update"), postfix: new HarmonyLib.HarmonyMethod(typeof(Loading), nameof(HideAge)));
    private static void HideAge(ProjectM.UI.ConnectingView __instance) { if (__instance.AgeGatedRect is { } box && box != null && box.gameObject.activeSelf) box.gameObject.SetActive(false); }

    public static void Tick() {
        bool wanted = !Session.InGame && !Beginning.Together && !Link.ServerReady && Running(); // from then on the game's own bar moves, or its film runs
        if (!wanted) { if (frame != null) UnityEngine.Object.Destroy(frame.gameObject); frame = null; running = false; return; }
        if (!running) Reset();
        if (Time.unscaledTime > next) { next = Time.unscaledTime + 0.5f; Read(); Judge(); }
        Show();
    }

    private static float nextLook;
    private static bool server;
    private static bool Running() {
        if (Time.unscaledTime < nextLook) return server;
        nextLook = Time.unscaledTime + 1;
        if (game == null) game = UnityEngine.Object.FindObjectOfType<GameBootstrap>();
        return server = game != null && game.IsDedicatedServerRunning && Menus.Type != ProjectM.UI.HUDMenuType.CharacterCreationMenu;
    }

    private static void Reset() {
        running = true; engine = header = false; since = started = Time.unscaledTime; begun = DateTime.UtcNow.AddSeconds(-5);
        read = 0; scenes = asked = loaded = bridge = 0; part = shownPart = 0; stage = "";
        log = Path.Combine(Application.persistentDataPath, "Player-server.log");
    }

    private static void Read() {
        try {
            var f = new FileInfo(log);
            if (!f.Exists || f.LastWriteTimeUtc < begun) return; // still the one of the last time
            if (f.Length < read) { read = 0; scenes = asked = loaded = 0; }
            using var s = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            s.Position = read;
            using var r = new StreamReader(s);
            string text = r.ReadToEnd();
            int end = text.LastIndexOf('\n');
            if (end < 0) return;
            read += System.Text.Encoding.UTF8.GetByteCount(text[..(end + 1)]);
            foreach (var line in text[..end].Split('\n')) {
                if (line.Contains("Initialize engine version")) engine = true;
                else if (line.Contains("WaitForTargetSceneLoad") && line.Contains("done!")) scenes++;
                else if (line.Contains("Request Load Chunk")) asked++;
                else if (line.Contains("Loaded Chunk")) loaded++;
                else if (line.Contains("Persistence Header")) header = true;
            }
        } catch (IOException) { }
    }

    private const int Scenes = 11, Files = 171;
    private static void Judge() {
        var was = stage;
        if (asked > 0) {
            bool all = loaded >= asked;
            stage = all ? "Waking up everything that lives there" : $"Loading the land: {loaded} of {asked}";
            part = all ? 0.85f : 0.45f + 0.4f * loaded / asked;
        } else if (header) { stage = "Building the world"; part = 0.42f; }
        else if (scenes > 0) { stage = $"Loading creatures, items and buildings: {Math.Min(scenes, Scenes)} of {Scenes}"; part = 0.2f + 0.2f * Math.Min(1, scenes / (float)Scenes); }
        else {
            // Nothing from the server yet. After an installation or an update it first has to be made ready for mods.
            var made = Path.Combine(Paths.GameRootPath, "VRising_Server", "BepInEx", "interop");
            int now = Directory.Exists(made) ? Directory.EnumerateFiles(made, "*.dll").Count() : 0;
            if (now < Files - 10) bridge = Math.Max(bridge, 1);
            if (bridge > 0 && now < Files - 10) { stage = now == 0 ? "First start: preparing the game for the mod. This happens once and takes a few minutes" : $"First start: preparing the game for the mod: {now} of {Files}"; part = 0.02f + 0.13f * now / Files; }
            else { stage = engine ? "Starting the world's server" : "Waiting for the world's server"; part = engine ? 0.18f : 0.03f; }
        }
        if (stage != was) { since = Time.unscaledTime; Plugin.Logger.LogInfo("Loading: " + stage); }
    }

    private static void Show() {
        if (frame == null) {
            frame = Hud.NewFrame(Look.Canvas);
            var box = Look.Box(frame, "HUD_SmallVerticalGradient", default, new Vector2(900, 110), new Color(0, 0, 0, 0.8f));
            box.anchorMin = box.anchorMax = new Vector2(0.5f, 1); box.anchoredPosition = new Vector2(0, -90);
            words = Look.Write(box, "", new Vector2(0, 26), new Vector2(880, 40), 24, Look.Text, TextAlignmentOptions.Center);
            Look.Box(box, null, new Vector2(0, -6), new Vector2(700, 6), new Color(1, 1, 1, 0.12f));
            fill = Look.Box(box, null, new Vector2(-350, -6), new Vector2(0, 6), new Color(0.62f, 0.1f, 0.1f, 1));
            fill.pivot = new Vector2(0, 0.5f); fill.anchoredPosition = new Vector2(-350, -6);
            detail = Look.Write(box, "", new Vector2(0, -32), new Vector2(880, 30), 17, Look.Quiet, TextAlignmentOptions.Center);
        }
        Hud.Place(frame, new Rect(0, 0, 1, 1));
        // Within a part that says nothing about itself it creeps on, ever more slowly.
        float creep = 0.04f * (1 - Mathf.Exp(-(Time.unscaledTime - since) / 25));
        shownPart = Mathf.Max(shownPart, Mathf.MoveTowards(shownPart, part + creep, Time.unscaledDeltaTime * 0.15f));
        fill.sizeDelta = new Vector2(700 * Mathf.Clamp01(shownPart), 6);
        var text = stage + new string('.', (int)(Time.unscaledTime * 2) % 4).PadRight(3);
        if (words.text != text) words.text = text;
        int s = (int)(Time.unscaledTime - started);
        var time = $"{s / 60}:{s % 60:00}   This can take a few minutes, a new world the longest";
        if (detail.text != time) detail.text = time;
    }
}
