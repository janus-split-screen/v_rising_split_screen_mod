using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Shared;
using ProjectM.UI;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UI;

namespace SplitScreen.Client;

/// Names, health bars and the like above the characters. The game has two systems for them, which know one camera. Each guest who has
/// a view of their own gets another pair, which works with the camera of that view; and each view has a layer for them, cut off at its edge.
public class Bars {
    private static readonly int Size = Marshal.SizeOf<HybridCameraData>();
    private static readonly int RecordAt = (int)IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(Il2CppClassPointerStore<UIDataSystem>.NativeClassPtr, "HybridCameraData"));
    private readonly Player player;
    private readonly RectTransform layer;
    private readonly GetCharacterHUDSystem read;
    private readonly SetCharacterHUDSystem show;
    private readonly RectTransform promptLayer;
    private readonly InteractHUDSystem prompt; // "hold A to open"

    public static RectTransform NewLayer(Transform canvas) {
        var t = new GameObject("SplitScreenBars").AddComponent<RectTransform>();
        t.SetParent(canvas, false);
        t.SetAsFirstSibling();
        t.anchorMin = t.anchorMax = t.pivot = Vector2.zero;
        t.gameObject.AddComponent<RectMask2D>();
        return t;
    }
    public static void Over(RectTransform layer, Rect view) {
        var size = layer.parent.Cast<RectTransform>().rect.size;
        layer.anchoredPosition = new Vector2(view.x * size.x, view.y * size.y);
        layer.sizeDelta = new Vector2(view.width * size.x, view.height * size.y);
    }

    public Bars(Player p, Transform canvas) {
        player = p;
        layer = NewLayer(canvas);
        var w = Session.World;
        read = w.CreateSystemManaged<GetCharacterHUDSystem>();
        show = w.CreateSystemManaged<SetCharacterHUDSystem>();
        show._CharacterHUDSystem = read;
        show.EntriesParent = layer;
        promptLayer = NewLayer(canvas);
        prompt = w.CreateSystemManaged<InteractHUDSystem>();
    }
    private static Entity TargetOf(Player p) {
        if (p.Slot > 0) return p.Target;
        var em = Session.World.EntityManager;
        return em.HasComponent<Interactor>(p.Character) ? em.GetComponentData<Interactor>(p.Character).Target : Entity.Null;
    }
    // The game has it in the middle, where its player always is. In a shared view that is somebody else's place.
    private static void PlacePrompt(InteractHUDSystem system, RectTransform on, Player p) {
        var hud = system._InteractHUD;
        var view = Views.Of(p);
        if (hud == null || view?.Camera == null) return;
        var t = hud.transform.Cast<RectTransform>();
        if (t.parent != on) t.SetParent(on, false);
        Over(on, view.Camera.rect);
        // Two who stand at the same thing in a shared view need to be told once.
        bool told = false; var thing = TargetOf(p);
        if (thing != Entity.Null) foreach (var q in view.Watching) if (q.Slot < p.Slot && TargetOf(q) == thing) told = true;
        if (on.gameObject.activeSelf == told) on.gameObject.SetActive(!told);
        var at = view.Camera.WorldToViewportPoint((Vector3)p.Position + Vector3.up);
        t.anchorMin = t.anchorMax = new Vector2(0.5f, 0.5f);
        t.anchoredPosition = Vector2.Scale(new Vector2(at.x - 0.5f, at.y - 0.5f), on.sizeDelta);
    }
    /// In the player's turn.
    public unsafe void Update() {
        Plugin.Try("prompt", prompt.Update);
        PlacePrompt(prompt, promptLayer, player);
        var view = player.View;
        bool own = view != null && view.Shown && Views.Of(player) == view;
        if (layer.gameObject.activeSelf != own) layer.gameObject.SetActive(own);
        // In a shared view nobody sees this layer, but the ring around the guest's blood is filled in the same step.
        var camera = own ? view.Camera : Views.Of(player)?.Camera;
        if (camera == null) return;
        Over(layer, camera.rect);
        byte* record = (byte*)Turn.Ui.Pointer + RecordAt; // whether there is one, and then the record
        var before = stackalloc byte[Size + 4];
        Buffer.MemoryCopy(record, before, Size + 4, Size + 4);
        try {
            record[0] = 1;
            Fill(record + 4, camera);
            Plugin.Try("read bars", read.Update);
            Plugin.Try("level bars", () => Level(camera.pixelWidth * 0.5f));
            Plugin.Try("show bars", show.Update);
        } finally { Buffer.MemoryCopy(before, record, Size + 4, Size + 4); }
    }
    // A bar is tilted a little by how far to the side it is. For the player's own that comes out as if they were far off, though they are in the middle.
    private void Level(float half) {
        var entries = read.Entries;
        for (int i = 0; i < entries.Length; i++) {
            var e = entries[i];
            float side = (e.Position.x - half) / half;
            if (Mathf.Abs(e.ScreenPosNormalized - side) < 0.3f) continue;
            e.ScreenPosNormalized = side * 0.9f;
            entries[i] = e;
        }
    }
    public void Remove() {
        if (Session.World == null || !Session.World.IsCreated) return;
        Session.World.DestroySystemManaged(prompt); Session.World.DestroySystemManaged(show); Session.World.DestroySystemManaged(read);
    }

    /// As the game fills it in: size in pixels, lens, projection, then where the camera is.
    public static unsafe void Fill(byte* to, Camera c) {
        var f = (float*)to;
        to[0] = 1;
        f[1] = c.fieldOfView; f[2] = c.pixelWidth; f[3] = c.pixelHeight; f[4] = c.nearClipPlane; f[5] = c.farClipPlane; f[6] = c.aspect;
        *(Matrix4x4*)(f + 7) = c.projectionMatrix;
        *(Matrix4x4*)(f + 23) = c.worldToCameraMatrix;
        *(Vector3*)(f + 39) = c.transform.position;
        *(Quaternion*)(f + 42) = c.transform.rotation;
    }

    // ---- player 1's ----

    private static RectTransform mine, prompts;
    private static TMPro.TextMeshProUGUI tag;
    private static EntityQuery cameras;
    public static void Install(World w) { mine = null; tag = null; cameras = w.EntityManager.Query(Ecs.Type<HybridCameraData>()); }
    public static void Tick() {
        if (Views.Main == null) return;
        if (mine == null) {
            var canvas = Turn.Ui.UI?.CanvasBase?.CharacterHUDs;
            var system = Session.World.GetExistingSystemManaged<SetCharacterHUDSystem>();
            if (canvas == null || system == null || system.EntriesParent == null) return;
            mine = NewLayer(canvas);
            for (int i = canvas.childCount - 1; i > 0; i--) if (canvas.GetChild(i).GetComponent<CharacterHUDEntry>() != null) canvas.GetChild(i).SetParent(mine, false);
            system.EntriesParent = mine;
        }
        Over(mine, Views.Main.rect);
        Plugin.Try("name", Tag);
        if (prompts == null) prompts = NewLayer(mine.parent);
        PlacePrompt(Session.World.GetExistingSystemManaged<InteractHUDSystem>(), prompts, Session.Players[0]);
    }
    /// The game doesn't write a player's own name over their head. In a shared view that leaves one of them without a name, so it is written there.
    private static void Tag() {
        var p = Session.Players[0];
        var view = Views.Of(p);
        bool wanted = view != null && view.Watching.Count > 1 && !p.Dead && !Menus.IsOpen && p.CharacterName.Length > 0;
        if (tag == null) {
            if (!wanted) return;
            foreach (var entry in mine.GetComponentsInChildren<CharacterHUDEntry>()) if (entry.Name?.Text != null && entry.Name.isActiveAndEnabled && entry.Name.Text.text.Length > 0 && entry.Name.Text.color.a > 0.5f) {
                tag = UnityEngine.Object.Instantiate(entry.Name.Text.gameObject, mine).GetComponent<TMPro.TextMeshProUGUI>();
                tag.name = "SplitScreenName";
                foreach (var g in tag.GetComponents<MonoBehaviour>()) if (g.Pointer != tag.Pointer) g.enabled = false;
                tag.alignment = TMPro.TextAlignmentOptions.Center;
                var t0 = tag.rectTransform;
                t0.anchorMin = t0.anchorMax = Vector2.zero; t0.pivot = new Vector2(0.5f, 0); t0.sizeDelta = new Vector2(300, 30); t0.localScale = Vector3.one;
                break;
            }
            if (tag == null) return;
        }
        if (tag.gameObject.activeSelf != wanted) tag.gameObject.SetActive(wanted);
        if (!wanted) return;
        string name = p.CharacterName.ToString();
        if (tag.text != name) tag.text = name;
        var at = view.Camera.WorldToViewportPoint((Vector3)p.Position + Vector3.up * 2.6f);
        tag.rectTransform.anchoredPosition = Vector2.Scale(new Vector2(at.x, at.y), mine.sizeDelta);
    }
    /// The game noted where its camera was before it was moved for a shared view.
    public static unsafe void Moved() {
        if (cameras.IsEmpty) return;
        var now = new byte[Size];
        fixed (byte* p = now) Fill(p, Views.Main);
        foreach (var e in cameras.ToEntityArray(Unity.Collections.Allocator.Temp)) Session.World.EntityManager.PutBytes(e, Ecs.Type<HybridCameraData>(), now);
    }
}
