using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using ProjectM;
using ProjectM.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SplitScreen.Client;

/// What a launcher (or a shortcut) can set from outside: --ss-players, --ss-pads, --ss-load, --ss-names and --ss-option.
/// The same can be given as environment variables (SS_PLAYERS and so on) or in splitscreen-launch.txt beside the game, as players=3.
/// --ss-ids are Steam numbers: a person with one has the same character in a world whatever seat they take. For those who join later
/// the file may also have lines like name3=Bo and id3=76561190000000001; it is read again when somebody joins.
public static class Launch {
    private static readonly string[] known = { "players", "pads", "load", "names", "ids", "option" };
    private static int players;
    private static string[] pads = Array.Empty<string>(), names = Array.Empty<string>();
    private static ulong[] ids = Array.Empty<ulong>();
    private static string load;
    private static readonly bool[] gone = new bool[4]; // left by choice, so not brought back
    private static bool keyboard, wasInGame;
    private static float ready, waitingSince;
    /// The group is complete as the launcher set it up.
    public static bool Arranged => players > 0;
    /// How many the launcher announced.
    public static int Expected => players;

    public static void Init() {
        var found = new List<(string key, string value)>();
        foreach (var one in Read()) if (!one.key.StartsWith("name", StringComparison.OrdinalIgnoreCase) && !one.key.StartsWith("id", StringComparison.OrdinalIgnoreCase) || !char.IsDigit(one.key[^1])) found.Add(one);
        foreach (var k in known) if (Environment.GetEnvironmentVariable("SS_" + k.ToUpperInvariant()) is { Length: > 0 } v) found.Add((k, v));
        string[] args = Il2CppSystem.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++) {
            if (!args[i].StartsWith("--ss-")) continue;
            var t = args[i][5..]; int at = t.IndexOf('=');
            if (known.Contains(t) && i + 1 < args.Length) found.Add((t, args[++i]));
            else if (at > 0) found.Add((t[..at], t[(at + 1)..]));
            else Bad("--ss-" + t, "");
        }
        foreach (var (key, value) in found) Set(key.ToLowerInvariant(), value.Trim('"'));
        var popup = typeof(GenericTextInputPopup);
        Plugin.Patches.Patch(HarmonyLib.AccessTools.Method(popup, "Show"), postfix: new HarmonyLib.HarmonyMethod(typeof(Launch), nameof(PopupShown)));
        Plugin.Patches.Patch(HarmonyLib.AccessTools.Method(popup, "Update"), postfix: new HarmonyLib.HarmonyMethod(typeof(Launch), nameof(PopupUpdate)));
        Plugin.Patches.Patch(HarmonyLib.AccessTools.Method(typeof(MenuButton), "Update"), postfix: new HarmonyLib.HarmonyMethod(typeof(Launch), nameof(MenuLabel)));
    }

    // Character creation asks for the name in a popup of its own, which is filled in right after it shows: player 1's name goes in a
    // few frames later.
    private static int nameIn;
    // A new world is for the people in the room: LAN on by default, which still lets player 1 turn it off.
    private static ServerHostSettings lanSet;
    private static float nextLanLook;
    private static void Lan() {
        if (Time.unscaledTime < nextLanLook) return;
        nextLanLook = Time.unscaledTime + 0.5f;
        var settings = At<PlayHostMenuView>()?._ServerHostSettings;
        if (settings == null || settings == lanSet) return;
        lanSet = settings;
        settings.LanMode = true;
        // The Game Settings page keeps its own copy, which it would save back.
        foreach (var page in Resources.FindObjectsOfTypeAll<AdvancedServerSettingsPanel>()) {
            if (!page.gameObject.scene.IsValid()) continue;
            page.LanModeDefault = true;
            page.LanMode = true;
            if (page._LanModeCheckbox != null) page._LanModeCheckbox.Value = true;
        }
        Plugin.Logger.LogInfo("New world: LAN on");
    }

    private static void PopupShown() =>
        nameIn = names.Length > 0 && names[0] != "" && UnityEngine.Object.FindObjectOfType<CharacterCreationMenu>() != null ? 3 : 0;
    private static void PopupUpdate(GenericTextInputPopup __instance) {
        if (nameIn <= 0 || --nameIn > 0 || __instance.InputField == null) return;
        __instance.InputField.text = names[0];
    }
    private static List<(string key, string value)> Read() {
        var found = new List<(string, string)>();
        var file = Path.Combine(Paths.GameRootPath, "splitscreen-launch.txt");
        try { if (File.Exists(file)) foreach (var line in File.ReadAllLines(file)) { var t = line.Trim(); int at = t.IndexOf('='); if (at > 0 && t[0] != '#') found.Add((t[..at].Trim(), t[(at + 1)..].Trim())); } }
        catch (Exception e) { Plugin.Logger.LogWarning(file + ": " + e.Message); }
        return found;
    }
    private static string Later(string key, int slot) {
        foreach (var (k, v) in Read()) if (k.Equals(key + (slot + 1), StringComparison.OrdinalIgnoreCase) && v != "") return v;
        return null;
    }
    private static void Set(string key, string value) {
        switch (key) {
            case "players": if (int.TryParse(value, out int n) && n is >= 1 and <= 4) players = n; else { Bad(key, value); return; } break;
            case "pads": pads = value.Split(',', StringSplitOptions.TrimEntries); break;
            case "names": names = value.Split(',', StringSplitOptions.TrimEntries); break;
            case "ids": ids = value.Split(',', StringSplitOptions.TrimEntries).Select(s => ulong.TryParse(s, out var id) ? id : 0).ToArray(); break;
            case "load": load = value; break;
            case "option": foreach (var one in value.Split(';', StringSplitOptions.RemoveEmptyEntries)) {
                var part = one.Split('=', 2, StringSplitOptions.TrimEntries);
                var o = Options.All.FirstOrDefault(o => o.Name.Equals(part[0], StringComparison.OrdinalIgnoreCase));
                string v = part.Length < 2 ? "" : part[1].ToLowerInvariant();
                if (o != null && v is "1" or "true" or "yes" or "on") o.ForSession(true);
                else if (o != null && v is "0" or "false" or "no" or "off") o.ForSession(false);
                else Bad(key, one);
            } break;
            default: Bad(key, value); return;
        }
        Plugin.Logger.LogInfo($"Launch setting {key}: {value}");
    }
    private static void Bad(string key, string value) => Plugin.Logger.LogWarning($"Launch setting ignored: {key} {value}");

    public static string NameOf(int slot) => slot < names.Length && names[slot] != "" ? names[slot] : Later("name", slot) ?? "Player" + (slot + 1);
    /// 0 when nobody said.
    public static ulong IdOf(int slot) => slot < ids.Length && ids[slot] != 0 ? ids[slot] : ulong.TryParse(Later("id", slot), out var id) ? id : 0;
    public static void Left(int slot) => gone[slot] = true;

    /// Whose controller this is according to the launcher, as the number of their place; -1 when it didn't say.
    private static int SeatOf(Gamepad pad) {
        if (pads.Length == 0) return -1;
        int at = 0;
        foreach (var one in Pads.Real()) { if (one.deviceId == pad.deviceId) break; at++; }
        for (int i = 0; i < pads.Length; i++) if (int.TryParse(pads[i], out int which) && which == at) return i;
        return at >= players && at < 4 ? at : -1; // a spare one: whoever comes later gets it, in the same order
    }
    /// Player 1's place isn't for whoever happens to press a button first, as long as the controller that the launcher gave them is there.
    public static bool MayHost(Gamepad pad) {
        int seat = SeatOf(pad);
        if (seat == 0 || pads.Length == 0) return true;
        if (!int.TryParse(pads[0], out int which)) return false; // the keyboard
        int n = 0; foreach (var _ in Pads.Real()) n++;
        return which >= n;
    }
    /// The place that somebody who presses Start gets; 0 for the next free one.
    public static int SeatFor(Gamepad pad) {
        int seat = SeatOf(pad);
        return seat > 0 && (Session.Players[seat] == null || Session.Players[seat].State == State.Away) ? seat : 0;
    }

    public static void Tick() {
        if (load != null) Plugin.Try("load", Load);
        if (!Session.InGame) { Plugin.Try("menu button", MenuButton); Plugin.Try("lan", Lan); }
        if (Session.InGame != wasInGame) { wasInGame = Session.InGame; Array.Clear(gone, 0, 4); waitingSince = Time.unscaledTime; }
        if (players > 0 && Session.InGame) Arrange();
    }

    // Everybody whom the launcher announced joins as if they had pressed Start.
    private static void Arrange() {
        var all = Pads.Real().ToList();
        // One controller too few: then player 1 has the keyboard.
        if (pads.Length > 0) keyboard = pads[0].Equals("keyboard", StringComparison.OrdinalIgnoreCase);
        else keyboard = all.Count == players - 1 && Session.Players[0].Pad == null && (keyboard || Time.unscaledTime > waitingSince + 3);
        if (pads.Length == 0 && all.Count < players - 1 && Time.unscaledTime < waitingSince + 3) return;
        for (int i = 0; i < players; i++) {
            var p = Session.Players[i];
            if (gone[i] || (i == 0 ? keyboard || p.Pad != null || Options.KeyboardOnly : p != null)) continue;
            int which = i - (keyboard && pads.Length == 0 ? 1 : 0);
            if (i < pads.Length && !int.TryParse(pads[i], out which)) continue;
            if (which < 0 || which >= all.Count || Session.OfPad(all[which]) != null) continue;
            if (i == 0) { p.Pad = all[which]; Pads.Assign(); Pads.Greet = true; } else Session.Join(all[which], i);
        }
    }

    // A private game on this computer, never an online server. "last" counts down first, so player 1 can still pick another world;
    // "menu" (or "pick") opens the list of saved worlds (the page for a new one when there is none); "new" makes one.
    private const float CountDown = 4;
    private static float nextLook, shownFrom;
    private static bool picking;
    private static void Load() {
        if (Time.unscaledTime < nextLook && !Back()) return; // looking for the menus goes through everything there is
        nextLook = Time.unscaledTime + 0.25f;
        if (load == "") { load = null; return; }
        bool fresh = load.Equals("new", StringComparison.OrdinalIgnoreCase);
        picking |= load.Equals("menu", StringComparison.OrdinalIgnoreCase) || load.Equals("pick", StringComparison.OrdinalIgnoreCase);
        if (At<MainMenuNewView>() is { } menu) {
            if (ready == 0) ready = Time.unscaledTime + 1;
            if (Time.unscaledTime < ready) return;
            var saves = new List<SaveFileData>();
            var list = ServerRuntimeSettings.GetServersWithSaves(menu._SteamPlatformSystem.UserID, default);
            for (int i = 0; i < list.Count; i++) if (!list[i].Corrupt) saves.Add(list[i]);
            // Choosing: the list of saved worlds, or the page for a new one when there are none yet.
            if (picking && saves.Count > 0) { ready = 0; load = null; picking = false; Notices.Drop("Continuing"); menu.LoadGameButton_OnClick(); return; }
            if (fresh || picking) { ready = 0; menu.PlayButton_OnClick(); return; }
            saves = saves.OrderByDescending(s => s.Time.Ticks).ToList();
            bool last = load.Equals("last", StringComparison.OrdinalIgnoreCase);
            if (saves.Count == 0 && last) { load = "new"; return; }
            var save = last ? saves[0] : saves.FirstOrDefault(s => Same(s.HostSettings?.Name) || Same(s.Name)) ?? (int.TryParse(load, out int n) && n >= 1 && n <= saves.Count ? saves[n - 1] : null);
            if (save == null) { Notices.Say("There is no save called " + load); picking = true; return; }
            string name = string.IsNullOrEmpty(save.HostSettings?.Name) ? save.Name : save.HostSettings.Name;
            if (shownFrom == 0) shownFrom = Time.unscaledTime;
            float left = CountDown - (Time.unscaledTime - shownFrom);
            Notices.Drop("Continuing");
            if (Back()) { picking = true; ready = 0; return; }
            if (left > 0) { Notices.Say($"Continuing \"{name}\" in {Mathf.CeilToInt(left)}.   {Look.Sign(null, "B")}: choose another world", null, 1.2f); return; }
            ready = 0; load = null;
            Plugin.Logger.LogInfo("Loading " + name);
            menu.HostGame(save);
        } else if ((fresh || picking) && At<PlaySelectMenuView>() is { } select) select.PrivateGameButton_OnClick();
        else if (At<PlayHostMenuView>() is { } host) {
            if (picking) { load = null; picking = false; Notices.Drop("Continuing"); return; } // the page for a new world is up: player 1 sets it up
            if (!fresh) return;
            if (ready == 0) ready = Time.unscaledTime + 1;
            if (Time.unscaledTime < ready) return;
            load = null;
            host.OnButtonClick_HostNewServer();
        }
    }
    // A button under Play that goes straight to the list of private worlds, where everybody joins with Start.
    private static SimpleStunButton coop;
    private static MenuButton coopEntry;
    // The menu writes each label from its translation every frame.
    private static void MenuLabel(MenuButton __instance) {
        if (coopEntry != null && __instance == coopEntry && __instance.ButtonText != null && __instance.ButtonText.text != "Split Screen") __instance.ButtonText.text = "Split Screen";
    }
    private static float nextMenuLook;
    private static void MenuButton() {
        if (coop != null || Time.unscaledTime < nextMenuLook) return;
        nextMenuLook = Time.unscaledTime + 1;
        var menu = At<MainMenuNewView>();
        var list = menu?.transform.Find("Content/SideBar/HomeViewInteractables");
        if (list == null) return;
        Transform play = null;
        for (int i = 0; i < list.childCount; i++) {
            var c = list.GetChild(i);
            if (!c.gameObject.activeSelf || c.GetComponent<SimpleStunButton>() == null) continue;
            var extra = c.Find("AdditionalText");
            if (extra != null && extra.gameObject.activeSelf) continue; // Continue, which names the world
            play = c; break;
        }
        if (play == null) return;
        var copy = UnityEngine.Object.Instantiate(play.gameObject, list);
        copy.name = "SplitScreenButton";
        copy.transform.SetSiblingIndex(play.GetSiblingIndex() + 1);
        var label = copy.transform.Find("Text (TMP)");
        if (label?.GetComponent<LocalizedText>() is { } loc) UnityEngine.Object.DestroyImmediate(loc); // or it puts "Play" back
        copy.transform.Find("AdditionalText")?.gameObject.SetActive(false);
        coopEntry = copy.GetComponent<MenuButton>();
        coopEntry.LocalizationKey = default;
        coopEntry.Interactable = true;
        var like = play.GetComponent<MenuButton>();
        coopEntry._FontStandard = like._FontStandard;
        coopEntry._FontHover = like._FontHover;
        // Styled like the entries under it rather than as big as Play.
        for (int i = play.GetSiblingIndex() + 1; i < list.childCount; i++)
            if (list.GetChild(i).GetComponent<MenuButton>() is { } next && next != coopEntry && next.ButtonText != null) {
                coopEntry.EntryType = next.EntryType;
                coopEntry.ButtonText.fontSize = next.ButtonText.fontSize;
                break;
            }
        // In the menu's own list, so the d-pad goes through it.
        var entries = list.GetComponent<MenuCollection>();
        int at0 = entries._InstancedButtons.IndexOf(play.GetComponent<MenuButton>());
        if (at0 >= 0) entries._InstancedButtons.Insert(at0 + 1, coopEntry);
        int at1 = entries._InstancedButtonsNoDivider.IndexOf(play.GetComponent<MenuButton>());
        if (at1 >= 0) entries._InstancedButtonsNoDivider.Insert(at1 + 1, coopEntry);
        // Room for one more: the gap above Exit gets smaller and the list moves up into the space under the logo.
        float room = copy.GetComponent<RectTransform>().rect.height;
        for (int i = 0; i < list.childCount; i++) {
            var gap = list.GetChild(i).GetComponent<RectTransform>();
            var gapText = gap?.Find("Text (TMP)");
            if (gap == null || gap == copy.transform || !gap.gameObject.activeSelf || gapText == null || gapText.gameObject.activeSelf) continue;
            float h = gap.sizeDelta.y;
            gap.sizeDelta = new Vector2(gap.sizeDelta.x, h / 2);
            room -= h / 2;
            break;
        }
        var at = list.GetComponent<RectTransform>();
        at.anchoredPosition += new Vector2(0, room);
        coop = copy.GetComponent<SimpleStunButton>();
        coop.interactable = true;
        coop.onClick = new SimpleStunButton.ButtonClickedEvent();
        coop.onClick.AddListener((UnityEngine.Events.UnityAction)(Action)(() => { load = "pick"; picking = true; ready = 0; nextLook = 0; }));
    }

    // B on any controller, or Escape.
    private static bool Back() {
        foreach (var g in Gamepad.all) if (g.buttonEast.wasPressedThisFrame) return true;
        return Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
    }
    private static bool Same(string name) => name != null && name.Equals(load, StringComparison.OrdinalIgnoreCase);

    private static T At<T>() where T : MonoBehaviour {
        var v = UnityEngine.Object.FindObjectOfType<T>();
        return v != null && v.gameObject.activeInHierarchy ? v : null;
    }
}
