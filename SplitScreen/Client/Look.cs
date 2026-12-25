using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.DualShock;
using UnityEngine.UI;

namespace SplitScreen.Client;

/// The game's own pictures, letters and button signs, for the few things that the mod draws itself.
public static class Look {
    public static readonly Color Text = new(0.9f, 0.9f, 0.9f), Quiet = new(0.6f, 0.62f, 0.66f), Head = new(0.93f, 0.85f, 0.7f);
    private static readonly Dictionary<string, Sprite> sprites = new();
    private static TMP_FontAsset font;
    private static RectTransform canvas;

    /// Above the game's HUD and menus, and scaled like them.
    public static RectTransform Canvas {
        get {
            if (canvas != null) return canvas;
            var go = new GameObject("SplitScreenPanels");
            Object.DontDestroyOnLoad(go);
            var c = go.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = 20000;
            var s = go.AddComponent<CanvasScaler>();
            s.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; s.referenceResolution = new Vector2(1920, 1080);
            s.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight; s.matchWidthOrHeight = 1;
            return canvas = go.GetComponent<RectTransform>();
        }
    }

    private static Sprite Find(string name) {
        if (sprites.TryGetValue(name, out var s) && s != null) return s;
        foreach (var x in Resources.FindObjectsOfTypeAll<Sprite>()) if (x.name == name) return sprites[name] = x;
        return null;
    }

    public static RectTransform Box(Transform parent, string sprite, Vector2 at, Vector2 size, Color color) {
        var i = new GameObject(sprite ?? "Box").AddComponent<Image>();
        i.transform.SetParent(parent, false);
        i.sprite = sprite == null ? null : Find(sprite);
        if (i.sprite != null && i.sprite.border != Vector4.zero) i.type = Image.Type.Sliced;
        i.color = color; i.raycastTarget = false;
        i.rectTransform.anchoredPosition = at; i.rectTransform.sizeDelta = size;
        return i.rectTransform;
    }

    public static TextMeshProUGUI Write(Transform parent, string text, Vector2 at, Vector2 size, float height, Color color, TextAlignmentOptions align) {
        if (font == null) foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>()) if (f.name == "BORUTTA GROUP - Nocturne Serif Regular SDF") font = f;
        var t = new GameObject("Text").AddComponent<TextMeshProUGUI>();
        t.transform.SetParent(parent, false);
        if (font != null) t.font = font;
        t.fontSize = height; t.color = color; t.alignment = align; t.raycastTarget = false;
        t.rectTransform.anchoredPosition = at; t.rectTransform.sizeDelta = size;
        t.text = text;
        return t;
    }

    public static RectTransform Fill(Transform parent, string sprite, Color color) {
        var t = Box(parent, sprite, default, default, color);
        t.anchorMin = Vector2.zero; t.anchorMax = Vector2.one;
        return t;
    }

    // The buttons of the game's main menu and System page.
    private static Transform button;
    private static Transform Button {
        get {
            if (button == null) foreach (var b in Resources.FindObjectsOfTypeAll<ProjectM.UI.MenuButton>()) if (b.name == "MenuButton_new" && !b.gameObject.scene.IsValid()) button = b.transform;
            return button;
        }
    }
    /// A line as on such a button.
    public static TextMeshProUGUI Entry(Transform parent, string text, float y, float height) {
        var t = Write(parent, text, new Vector2(0, y), new Vector2(1200, height * 1.6f), height, Text, TextAlignmentOptions.Center);
        if (Button?.Find("Text (TMP)")?.GetComponent<TextMeshProUGUI>() is { } like) { t.font = like.font; t.fontSharedMaterial = like.fontSharedMaterial; t.fontStyle = like.fontStyle; t.characterSpacing = like.characterSpacing; }
        return t;
    }
    /// The light behind the one that is chosen.
    public static RectTransform Glow(Transform parent, float height) => Box(parent, "SelectionGlow", default, new Vector2(1040, height), new Color(1, 1, 1, 0.55f));

    public static bool IsPlayStation(Gamepad pad) => pad?.TryCast<DualShockGamepad>() != null;
    /// The sign of a button, named as on an Xbox controller.
    public static string Sign(Gamepad pad, string button) {
        if (IsPlayStation(pad)) button = button switch { "A" => "Cross", "B" => "Circle", "X" => "Square", "Y" => "Triangle", "Start" => "Options", "Select" => "Share", _ => button };
        return $"<sprite=\"{(IsPlayStation(pad) ? "PS5SpriteAsset" : "XboxSpriteAsset")}\" name=\"{button}\">"; // named like this, the sheet is loaded when it's needed
    }
}
