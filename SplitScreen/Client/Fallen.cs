using System;
using ProjectM;
using ProjectM.UI;
using StunShared.UI;
using Stunlock.Localization;
using Unity.Entities;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SplitScreen.Client;

/// What a guest sees in their part of the screen while they are down or dead: copies of the game's own panels.
public class Fallen {
    private readonly Player player;
    private readonly RectTransform frame;
    private GameObject dead, sleeping;
    private Motion2DInOut motion;
    public Fallen(Player p, RectTransform on) { player = p; frame = on; }

    /// Whether the rest of their HUD should make way.
    public bool Covers => dead != null && dead.activeSelf;

    // "Press A to wake up", as player 1's coffin says.
    private void Sleeping() {
        bool asleep = player.Asleep && !Beginning.Waits(player) && !Beginning.Rising;
        if (asleep && sleeping == null) {
            SpawnMenu like = null;
            foreach (var m in Resources.FindObjectsOfTypeAll<SpawnMenu>()) if (!m.gameObject.scene.IsValid()) like = m;
            var text = like == null ? null : like.transform.Find("Root/RespawnText") ?? FindDeep(like.transform, "RespawnText");
            if (text == null) return;
            sleeping = Object.Instantiate(text.gameObject, frame);
            var t = sleeping.transform.Cast<RectTransform>();
            t.anchorMin = t.anchorMax = new Vector2(0.5f, 0); t.pivot = new Vector2(0.5f, 0); t.anchoredPosition = new Vector2(0, 160); t.sizeDelta = new Vector2(900, 60);
            foreach (var m in sleeping.GetComponentsInChildren<Motion2DInOut>(true)) m.enabled = false;
            var g = sleeping.GetComponent<CanvasGroup>(); if (g != null) g.alpha = 1;
            sleeping.GetComponent<LocalizedText>()?.ForceSet(Localization.Get(like.LKey_PressButtonToSpawnKey).Replace("{button}", Look.Sign(player.Pad, "A")));
        }
        if (sleeping != null && sleeping.activeSelf != asleep) sleeping.SetActive(asleep);
    }
    private static Transform FindDeep(Transform t, string name) {
        foreach (var c in t.GetComponentsInChildren<Transform>(true)) if (c.name == name) return c;
        return null;
    }

    /// In the player's turn, with the labels of a controller.
    public void Update() {
        Sleeping();
        if (player.Dead && dead == null) Make();
        if (dead != null) {
            if (player.Dead && !dead.activeSelf) { dead.SetActive(true); motion?.Evaluate(true, true); dead.transform.SetAsLastSibling(); }
            if (!player.Dead && dead.activeSelf) { Object.Destroy(dead); dead = null; return; }
            if (dead != null && dead.activeSelf) motion?.Evaluate(true);
        }
    }

    private void Make() {
        DeathMenu like = null;
        foreach (var m in Resources.FindObjectsOfTypeAll<DeathMenu>()) if (!m.gameObject.scene.IsValid()) like = m;
        if (like == null) return;
        // Only what is on it: the menu itself would become player 1's as well.
        dead = Object.Instantiate(like.Root, frame);
        dead.SetActive(false);
        motion = dead.GetComponent<Motion2DInOut>();
        Write("Background/Header", Localization.Get(like.Header.LocalizationKey));
        Write("Background/SubHeader", Localization.Get(like.LKey_SourceDeathTime).Replace("{time}", DateTime.Now.ToString()).Split('\n')[0]);
        Write("RespawnText", Localization.Get(like.LKey_PressButtonToSpawnKey).Replace("{button}", Look.Sign(player.Pad, "A")));
        var black = dead.transform.Find("Background_Black(remove when fullscreen effect is in place)")?.GetComponent<UnityEngine.UI.Image>();
        if (black != null) black.color = new Color(0, 0, 0, 0.89f); // behind player 1's there is the shade of an open menu as well
        foreach (var name in new[] { "Background/DurabilityLossHeader", "Background_RespawnProgress", "TipText", "FakePopup" }) dead.transform.Find(name)?.gameObject.SetActive(false);
    }
    private void Write(string where, string text) => dead.transform.Find(where)?.GetComponent<LocalizedText>()?.ForceSet(text);
}
