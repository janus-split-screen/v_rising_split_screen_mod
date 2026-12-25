using ProjectM.UI;
using UnityEngine;

namespace SplitScreen.Client;

/// The game has one full map. While somebody else is in it, or in another full menu, a player's own minimap grows to the middle of their
/// part instead: they can walk on with it, and put no marks on it.
public static class BigMap {
    private const float Far = 0.4f; // of the usual zoom
    private static float zoom; // as player 1 set it

    public static void Toggle(Player p) {
        p.BigMap = !p.BigMap;
        if (p.BigMap) Notices.Say(Look.Sign(p.Pad, "Select") + " closes the map", p, 4);
    }

    public static float Zoom(Player p) => p.BigMap ? zoom * Far : zoom;

    public static void Tick() {
        var one = Session.World.GetExistingSystemManaged<MiniMapHUDSystem>();
        foreach (var p in Session.Players) {
            if (p == null) continue;
            if (p.BigMap && (p.Dead || p.Asleep || Menus.Viewer == p || Bag.IsOpen(p) || Mirror.IsOpen(p))) p.BigMap = false;
            var map = p.Slot == 0 ? one : Hud.Of(p)?.Map;
            if (map == null) continue;
            if (p.Slot == 0) {
                if (!p.BigMap && p.MapHome == null) zoom = map._MapScale;
                else map._MapScale = Zoom(p);
            }
            var panel = map._MiniMapParent?.transform.Find("Root/Panel")?.Cast<RectTransform>();
            if (panel == null) continue;
            if (!p.BigMap) {
                if (p.MapHome is { } home) { panel.localScale = Vector3.one; panel.anchoredPosition = home; p.MapHome = null; }
                continue;
            }
            p.MapHome ??= panel.anchoredPosition;
            var area = Hud.AreaOf(p);
            float size = Mathf.Min(area.width * Screen.width, area.height * Screen.height) * 0.7f;
            panel.localScale = Vector3.one * (size / (panel.rect.width * panel.parent.lossyScale.x));
            var middle = new Vector3((area.x + area.width / 2) * Screen.width, (area.y + area.height * 0.55f) * Screen.height);
            panel.position += middle - panel.TransformPoint(panel.rect.center);
        }
    }
}
