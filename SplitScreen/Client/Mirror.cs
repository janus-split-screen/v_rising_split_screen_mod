using System.Collections.Generic;
using ProjectM;
using ProjectM.UI;
using ProjectM.Shared;
using TMPro;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SplitScreen.Client;

/// Choosing how your vampire looks, made by the mod: the game's character screen exists once, and with this several new players do
/// it at the same time. What is chosen shows at once on the character in the world, which their view looks at from nearby.
public class Mirror {
    private static readonly Dictionary<Player, Mirror> open = new();
    public static bool IsOpen(Player p) => p != null && open.ContainsKey(p);
    public static bool Any => open.Count > 0;
    private static CharacterCustomizationSettings settings;

    private readonly Player player;
    private readonly RectTransform frame;
    private readonly RectTransform window, focus;
    private readonly List<TextMeshProUGUI> names = new(), values = new();
    private readonly UnityEngine.UI.Image[] colors = new UnityEngine.UI.Image[8];
    private readonly int[] looks = new int[8]; // in the order of CustomizationFeatures
    private float yaw;
    private int at;
    private float nextUp, nextSide;
    private int steps;
    private static readonly (string name, int field)[] rows = { ("Body", 0), ("Skin", 1), ("Face", 2), ("Eyes", 3), ("Hair", 4), ("Hair colour", 5), ("Features", 6), ("Accessories", 7) };
    private const float Width = 520, Row = 46;
    private static int Rows => rows.Length + 2;

    private Mirror(Player p, CustomizationFeatures now) {
        player = p;
        (looks[0], looks[1], looks[2], looks[3], looks[4], looks[5], looks[6], looks[7]) =
            (now.GenderIndex, now.SkintoneIndex, now.FaceIndex, now.EyeColorIndex, now.HairStyleIndex, now.HairColorIndex, now.FeaturesIndex, now.AccessoriesIndex);
        var ahead = math.mul(Session.World.EntityManager.GetComponentData<Rotation>(p.Character).Value, new float3(0, 0, 1));
        yaw = Mathf.Atan2(ahead.x, ahead.z) * Mathf.Rad2Deg + 180; // in front of them
        frame = Hud.NewFrame(Look.Canvas);
        float height = 132 + Rows * Row;
        window = Look.Box(frame, "Window_Box", default, new Vector2(Width, height), Color.white);
        Look.Box(window, null, default, new Vector2(Width - 12, height - 12), new Color(0.012f, 0.02f, 0.03f, 0.94f));
        Look.Write(window, "Your vampire", new Vector2(0, height / 2 - 36), new Vector2(Width - 40, 40), 28, Look.Head, TextAlignmentOptions.Center);
        Look.Box(window, "Divider_Big_02", new Vector2(0, height / 2 - 64), new Vector2(Width - 60, 10), Color.white);
        focus = Look.Box(window, "StandardButton_Hover", default, new Vector2(Width - 50, Row - 2), Color.white);
        for (int i = 0; i < Rows; i++) {
            float y = height / 2 - 94 - i * Row;
            bool choice = i < rows.Length;
            names.Add(Look.Write(window, choice ? rows[i].name : i == rows.Length ? "Surprise me" : "Done", new Vector2(0, y), new Vector2(Width - 100, Row), 22, Look.Text, choice ? TextAlignmentOptions.Left : TextAlignmentOptions.Center));
            if (!choice) continue;
            values.Add(Look.Write(window, "", new Vector2(0, y), new Vector2(Width - 100, Row), 22, Look.Text, TextAlignmentOptions.Right));
            if (ColorsOf(rows[i].field) != null) colors[i] = Look.Box(window, null, new Vector2(40, y), new Vector2(60, 26), Color.white).GetComponent<UnityEngine.UI.Image>();
        }
        bool pad = p.Pad != null;
        Look.Write(window, pad ? $"{Look.Sign(p.Pad, "A")} Choose     {Look.Sign(p.Pad, "LB")}{Look.Sign(p.Pad, "RB")} Further     Right stick: turn" : "Arrows, Enter     Esc: done",
            new Vector2(0, -height / 2 + 26), new Vector2(Width - 40, 30), 18, Look.Quiet, TextAlignmentOptions.Center);
        Show();
    }

    private static bool Ready() {
        if (settings == null) foreach (var s in Resources.FindObjectsOfTypeAll<CharacterCustomizationSettings>()) settings = s;
        return settings != null;
    }
    public static bool Open(Player p) {
        if (IsOpen(p) || !p.HasPosition || !Ready()) return false;
        var em = Session.World.EntityManager;
        if (!em.Alive(p.Character) || !em.HasComponent<CustomizationFeatures>(p.Character) || !em.HasComponent<Rotation>(p.Character)) return false;
        open[p] = new Mirror(p, em.GetComponentData<CustomizationFeatures>(p.Character));
        if (p.Slot == 0) Pads.Block(true);
        p.Controls?.Ignore();
        return true;
    }
    public static void Close(Player p) {
        if (!open.Remove(p, out var m)) return;
        Object.Destroy(m.frame.gameObject);
        p.Controls?.Ignore();
    }
    public static void Tick() {
        foreach (var p in new List<Player>(open.Keys)) {
            if (Session.Players[p.Slot] != p || !p.HasPosition || p.State != State.Playing || p.Down || p.Dead) { Close(p); continue; }
            var m = open[p];
            m.Read();
            if (!IsOpen(p)) continue;
            p.Controls?.Ignore();
            Hud.Place(m.frame, Hud.AreaOf(p));
            m.window.anchoredPosition = new Vector2(-m.frame.sizeDelta.x / 2 + Width / 2 + 30, 0);
        }
    }

    /// Where their view looks from meanwhile: close by, with the character beside the window.
    public static bool Pose(Player p, float aspect, float fov, out Vector3 from, out Quaternion turn) {
        from = default; turn = default;
        if (p == null || !open.TryGetValue(p, out var m)) return false;
        turn = Quaternion.Euler(12, m.yaw, 0);
        const float away = 3.3f;
        float half = away * Mathf.Tan(fov * Mathf.Deg2Rad / 2) * aspect; // half the width that is seen there
        from = (Vector3)p.Position + Vector3.up * 1.05f - turn * Vector3.forward * away - turn * Vector3.right * half * 0.35f;
        return true;
    }

    private static ColorCollection ColorsOf(int field) => field switch { 1 => settings.SkintoneColors, 3 => settings.EyeColors, 5 => settings.HairColors, _ => null };
    private FeaturesCollection PartsOf(int field) {
        bool male = looks[0] == 0;
        return field switch {
            2 => male ? settings.MaleFaces : settings.FemaleFaces, 4 => male ? settings.MaleHairs : settings.FemaleHairs,
            6 => male ? settings.MaleFeatures : settings.FemaleFeatures, 7 => male ? settings.MaleAccessories : settings.FemaleAccessories, _ => null };
    }
    private int Count(int field) => field == 0 ? 2 : ColorsOf(field)?.Colors.Length ?? PartsOf(field).Entries.Length;
    // Some belong to packs that are bought.
    private static UserContentFlags owned;
    private bool May(int field, int i) {
        var parts = PartsOf(field);
        if (parts == null) return true;
        var needs = parts.Entries[i].Requirements;
        return needs == 0 || (owned & needs) == needs;
    }
    private void Step(int field, int by) {
        int n = Count(field), i = looks[field];
        for (int tries = 0; tries < n; tries++) {
            i = ((i + by) % n + n) % n;
            if (May(field, i)) break;
            by = by < 0 ? -1 : 1;
        }
        looks[field] = i;
        if (field == 0) foreach (int f in new[] { 2, 4, 6, 7 }) if (looks[f] >= Count(f) || !May(f, looks[f])) looks[f] = 0;
        Send();
    }
    private void Random() {
        foreach (int f in new[] { 0, 1, 2, 3, 4, 5, 6, 7 }) for (int tries = 0; tries < 20; tries++) { looks[f] = UnityEngine.Random.Range(0, Count(f)); if (May(f, looks[f])) break; if (tries == 19) looks[f] = 0; }
        Send();
    }
    private void Send() {
        Link.Send(Msg.Looks, w => { w.Write((byte)player.Slot); foreach (int l in looks) w.Write((byte)l); });
        Show();
    }

    private void Read() {
        var g = player.Pad; var k = player.Slot == 0 ? Keyboard.current : null;
        var s = Vector2.zero; int far = 0;
        if (g != null) {
            s = g.leftStick.ReadValue();
            if (g.dpad.up.isPressed) s.y = 1; if (g.dpad.down.isPressed) s.y = -1; if (g.dpad.left.isPressed) s.x = -1; if (g.dpad.right.isPressed) s.x = 1;
            if (g.leftShoulder.wasPressedThisFrame) far = -1; if (g.rightShoulder.wasPressedThisFrame) far = 1;
            yaw += g.rightStick.ReadValue().x * 150 * Time.unscaledDeltaTime;
        }
        if (k != null) {
            if (k.upArrowKey.isPressed || k.wKey.isPressed) s.y = 1; if (k.downArrowKey.isPressed || k.sKey.isPressed) s.y = -1;
            if (k.leftArrowKey.isPressed || k.aKey.isPressed) s.x = -1; if (k.rightArrowKey.isPressed || k.dKey.isPressed) s.x = 1;
        }
        if (Mathf.Abs(s.x) > Mathf.Abs(s.y)) s.y = 0; else s.x = 0;
        if (Mathf.Abs(s.y) < 0.5f) nextUp = 0;
        else if (Time.unscaledTime >= nextUp) { nextUp = Time.unscaledTime + (nextUp == 0 ? 0.35f : 0.12f); at = (at + (s.y > 0 ? -1 : 1) + Rows) % Rows; Show(); }
        if (Mathf.Abs(s.x) < 0.5f) { nextSide = 0; steps = 0; }
        else if (at < rows.Length && Time.unscaledTime >= nextSide) { nextSide = Time.unscaledTime + (steps++ == 0 ? 0.35f : 0.12f); Step(rows[at].field, s.x > 0 ? 1 : -1); }
        if (far != 0 && at < rows.Length) Step(rows[at].field, far * (Count(rows[at].field) > 30 ? 10 : 1));
        if (g != null && g.buttonSouth.wasPressedThisFrame || k != null && k.enterKey.wasPressedThisFrame) { if (at < rows.Length) Step(rows[at].field, 1); else if (at == rows.Length) Random(); else Close(player); }
        else if (k != null && k.escapeKey.wasPressedThisFrame) Close(player);
        else if (g != null && g.buttonEast.wasPressedThisFrame) { if (at == Rows - 1) Close(player); else { at = Rows - 1; Show(); } } // not by mistake: it is asked only once
    }

    private void Show() {
        var mapper = Session.World.GetExistingSystemManaged<CharacterCreationMenuMapper>();
        if (mapper != null) Plugin.Try("packs owned", () => owned = mapper.GetUserContentFlags());
        for (int i = 0; i < names.Count; i++) names[i].color = i == at ? Color.white : Look.Quiet;
        focus.anchoredPosition = names[at].rectTransform.anchoredPosition;
        for (int i = 0; i < rows.Length; i++) {
            int f = rows[i].field;
            values[i].text = i == at ? $"<  {looks[f] + 1} / {Count(f)}  >" : $"{looks[f] + 1} / {Count(f)}";
            values[i].color = i == at ? Color.white : Look.Quiet;
            if (colors[i] != null) { var c = ColorsOf(f).Colors[Mathf.Min(looks[f], Count(f) - 1)]; c.a = 1; colors[i].color = c; }
        }
    }
}
