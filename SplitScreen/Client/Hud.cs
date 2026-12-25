using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.UI;
using StunShared.UI;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Rendering.HighDefinition;

namespace SplitScreen.Client;

/// Each guest's part of the HUD: a copy of the game's own bottom bar, filled by extra instances of the game's own systems,
/// which run in that guest's turn.
public class GuestHud {
    private readonly Player player;
    private readonly GameObject canvas;
    private readonly RectTransform frame, over; // over: for what a fallen player sees instead of the rest
    private readonly CanvasGroup rest;
    private readonly UIDataSystem.UIComponents components;
    public UIDataSystem.UIComponents Components => components;
    private readonly List<SystemBase> systems = new();
    private readonly LocalizedText health;
    private int2 healthShown = -1;
    private bool ran;
    private readonly Bars bars;
    private readonly Numbers numbers;
    private readonly Fallen fallen;
    private readonly GameObject bottomBar;
    private readonly float barY;
    private readonly ActionBarParentMapper items;
    private readonly AchievementsSystem journal;
    private AchievementsParent pages;
    private CanvasGroup pagesGroup;
    public readonly Wheel Wheel;
    // Panels that a system of the game makes for itself, next to player 1's: each guest's own instance makes another, which is moved here.
    private readonly ClockHUDSystem clock;
    private readonly MiniMapHUDSystem minimap;
    public MiniMapHUDSystem Map => minimap;
    private readonly TargetInfoParentSystem target;
    private readonly AnnouncementHUDSystem announcements;
    private readonly AnnouncementHUDEventsSystem news;
    private readonly DangerTextParentSystem danger;
    private readonly AlertsUISystem alerts;
    private readonly FeedInteractionProgressSystem feeding;
    private readonly ReviveCancelSystem reviving;
    private readonly ClanClientSystem friends;
    private readonly VoiceOverlaySystem circle;
    private readonly ProjectM.Presentation.AimDirectionPreviewSystem direction;
    private readonly ProjectM.Presentation.AimWorldTargetPreviewSystem aimedAt;
    private readonly TutorialSystem lessons;
    private TutorialParent lesson;
    private RectTransform lessonHome;
    private readonly HashSet<ButtonInputAction> before = new();
    private RectTransform clockHome, minimapHome, targetHome, announcementsHome, dangerHome, alertsHome, feedingHome, revivingHome, friendsHome, circleHome;
    private readonly HUD.HUDCameraControlsReminder cameraHints;
    private bool cameraShown;
    private readonly HUDControlsReminder reminders; // which buttons open the menus and the wheel
    private static readonly ButtonInputAction[] slots = { ButtonInputAction.ActionBar1, ButtonInputAction.ActionBar2, ButtonInputAction.ActionBar3, ButtonInputAction.ActionBar4,
        ButtonInputAction.ActionBar5, ButtonInputAction.ActionBar6, ButtonInputAction.ActionBar7, ButtonInputAction.ActionBar8 };

    public GuestHud(Player p, BottomBarParent original, Canvas around) {
        player = p;
        canvas = new GameObject("SplitScreenHud" + (p.Slot + 1));
        Object.DontDestroyOnLoad(canvas);
        var c = canvas.AddComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay;
        c.sortingOrder = around.sortingOrder;
        var scaler = canvas.AddComponent<CanvasScaler>();
        var like = around.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = like.uiScaleMode; scaler.referenceResolution = like.referenceResolution;
        scaler.screenMatchMode = like.screenMatchMode; scaler.matchWidthOrHeight = like.matchWidthOrHeight;
        frame = Hud.NewFrame(canvas.transform);
        var bar = Object.Instantiate(original.gameObject, frame).GetComponent<BottomBarParent>();
        bar.gameObject.SetActive(true);
        // Only made from a hidden original after a long wait (see Hud.Tick): the copy has nobody to finish its fading in.
        foreach (var g in bar.GetComponentsInChildren<CanvasGroup>(true)) if (g.name == "Content") { g.gameObject.SetActive(true); g.alpha = 1; }
        // While player 1 is in their coffin the places for items are switched off; the copy's would stay so.
        foreach (var t in bar.ActionBar.GetComponentsInChildren<Transform>(true)) if (t.name.StartsWith("ActionBarEntry") || t.name == "KeybindImage") t.gameObject.SetActive(true);
        reminders = bar.GetComponentInChildren<HUDControlsReminder>(true);
        // What the original was filled with at run time isn't copied along, so the copy starts empty.
        foreach (var grid in new[] { bar.BuffBarParent.BuffParent, bar.BuffBarParent.DebuffParent })
            for (int i = grid.transform.childCount - 1; i >= 0; i--) Object.DestroyImmediate(grid.transform.GetChild(i).gameObject);
        foreach (var m in bar.GetComponentsInChildren<MonoBehaviour>(true)) m.TryCast<IInitializeableUI>()?.InitializeUI();
        bar.AbilityBar.Init(Pads.System);
        health = bar.Text_CurrentHealth;

        components = Turn.Ui.UI;
        components.BottomBar = bar;
        components.AbilityBar = bar.AbilityBar;
        components.ActionBar = bar.ActionBar;
        components.BuffBarParent = bar.BuffBarParent;

        var w = Session.World;
        remap = w.CreateSystemManaged<RemapAbilitySlotsForGamepadSystem>();
        var binder = Add(w.CreateSystemManaged<AbilityBarParentBinderSystem>());
        Add(w.CreateSystemManaged<AbilityBarParentMapper>())._AbilityBarParentBinderSystem = binder;
        items = Add(w.CreateSystemManaged<ActionBarParentMapper>());
        Add(w.CreateSystemManaged<BloodOrbMapper>());
        Add(w.CreateSystemManaged<BuffBarParentSystem>());
        Wheel = new Wheel(p, Add(w.CreateSystemManaged<ActionWheelSystem>()), frame);
        journal = Add(w.CreateSystemManaged<AchievementsSystem>());
        clock = Add(w.CreateSystemManaged<ClockHUDSystem>());
        // It uncovers the map around its player, and has the picture of that for one map at a time.
        var uncover = Add(w.CreateSystemManaged<RevealMapPresentationSystem>());
        minimap = Add(w.CreateSystemManaged<MiniMapHUDSystem>());
        minimap._RevealMapPresentationSystem = uncover;
        target = Add(w.CreateSystemManaged<TargetInfoParentSystem>());
        announcements = Add(w.CreateSystemManaged<AnnouncementHUDSystem>());
        news = Add(w.CreateSystemManaged<AnnouncementHUDEventsSystem>());
        danger = Add(w.CreateSystemManaged<DangerTextParentSystem>()); // out of blood, burning in the sun
        var worn = Add(w.CreateSystemManaged<DurabilityUISystem>());
        alerts = Add(w.CreateSystemManaged<AlertsUISystem>()); // something broken, points to spend
        alerts._DurabilitySystem = worn;
        feeding = Add(w.CreateSystemManaged<FeedInteractionProgressSystem>());
        reviving = Add(w.CreateSystemManaged<ReviveCancelSystem>());
        friends = Add(w.CreateSystemManaged<ClanClientSystem>()); // invitations
        circle = Add(w.CreateSystemManaged<VoiceOverlaySystem>()); // the clan with its health
        // The signs on the ground that show where an ability will go.
        direction = Add(w.CreateSystemManaged<ProjectM.Presentation.AimDirectionPreviewSystem>());
        aimedAt = Add(w.CreateSystemManaged<ProjectM.Presentation.AimWorldTargetPreviewSystem>());
        lessons = w.CreateSystemManaged<TutorialSystem>(); // not with the others: it has something to say to the server
        // Shown while the camera button is held: the copy would follow player 1's.
        cameraHints = bar.GetComponentInChildren<HUD.HUDCameraControlsReminder>(true);
        if (cameraHints != null) cameraHints.enabled = false;
        bars = new Bars(p, canvas.transform);
        numbers = new Numbers(p, canvas.transform);
        over = Hud.NewFrame(canvas.transform);
        fallen = new Fallen(p, over);
        rest = frame.gameObject.AddComponent<CanvasGroup>();
        bottomBar = bar.gameObject;
        barY = bar.transform.Cast<RectTransform>().anchoredPosition.y;
    }
    private T Add<T>(T s) where T : SystemBase { systems.Add(s); return s; }
    public IEnumerable<ComponentSystemBase> Systems => systems.Select(s => s.Cast<ComponentSystemBase>());
    private List<IInputContext> listening;
    private IInputContext playing;

    public void Show(Rect area, float barAt, bool visible) {
        Hud.Place(frame, area); Hud.Place(over, area);
        var at = bottomBar.transform.Cast<RectTransform>();
        float lower = (barAt - area.y) * frame.parent.Cast<RectTransform>().rect.height / frame.localScale.y;
        if (!Mathf.Approximately(at.anchoredPosition.y, barY + lower)) at.anchoredPosition = new Vector2(at.anchoredPosition.x, barY + lower);
        if (canvas.activeSelf != visible) canvas.SetActive(visible);
        // In a view shared by more than two, the others' abilities are where these would be.
        if (reminders != null) {
            bool room = !Hud.Under(player, area);
            if (reminders.gameObject.activeSelf != room) reminders.gameObject.SetActive(room);
        }
        // One clock and one map are enough for those who share a view: they are in the same place.
        bool first = Hud.Corner(player) == player && Views.Of(player)?.Watching.Contains(Session.Players[0]) != true;
        if (clockHome != null && clockHome.gameObject.activeSelf != first) clockHome.gameObject.SetActive(first);
        if (minimapHome != null && minimapHome.gameObject.activeSelf != (first || player.BigMap)) minimapHome.gameObject.SetActive(first || player.BigMap);
        if (circle._PlayerListOverlay != null) Hud.PlaceClan(circle._PlayerListOverlay.transform.Cast<RectTransform>(), frame);
        bool friendly = first && Menus.Owner != player && !MenuSet.Open(player);
        if (circleHome != null && circleHome.gameObject.activeSelf != friendly) circleHome.gameObject.SetActive(friendly);
    }

    /// The game hides parts of the HUD by their kind, everybody's at once. A guest's are hidden by their own menus only.
    public void Hide(HUDElementType kinds) {
        if (Time.unscaledTime > nextParts) { nextParts = Time.unscaledTime + 1; parts = canvas.GetComponentsInChildren<HUDElementComponent>(true); foreach (var part in parts) Hud.OfGuests.Add(part.Pointer); }
        foreach (var part in parts) {
            if (part == null || part.HideObjects == null) continue;
            bool show = (part.ElementType & kinds) == 0;
            foreach (var o in part.HideObjects) if (o != null && o.activeSelf != show) o.SetActive(show);
        }
    }
    /// On a horse and in some forms the abilities are on other buttons of a controller. The game looks at that again when player 1 changes.
    private void Remap() {
        var em = Session.World.EntityManager;
        if (!em.HasComponent<BuffBuffer>(player.Character)) return;
        var buffs = em.GetBuffer<BuffBuffer>(player.Character);
        int now = 1;
        for (int i = 0; i < buffs.Length; i++) if (em.Exists(buffs[i].Entity) && em.HasComponent(buffs[i].Entity, remapping)) now = now * 31 + buffs[i].Entity.GetHashCode();
        if (now == remapped) return;
        remapped = now;
        em.CreateEntity(Ecs.Type<RecalculateRemapAbilitySlotsEvent>()); // the system takes it away
        remap.Update();
    }
    private readonly RemapAbilitySlotsForGamepadSystem remap;
    private readonly ComponentType remapping = Ecs.Type<RemapAbilitySlotsForGamepadBuff>();
    private int remapped;
    private float nextParts;
    private Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<HUDElementComponent> parts;

    public void Update() {
        Turn.Take(player, components, () => {
            Pads.ShowButtons(true);
            try {
                if (!ran && reminders != null) Plugin.Try("reminders", () => { reminders.gameObject.SetActive(true); reminders.Init(Pads.System); reminders.RefreshInput(); });
                // The one for news would otherwise look for the first panel there is, player 1's. It needs one to itself: the other system
                // puts away whatever isn't its own.
                if (news._AnnouncementParent == null && announcements._AnnouncementParent != null) {
                    var from = announcements._AnnouncementParent;
                    var to = Object.Instantiate(from.gameObject, from.transform.parent).GetComponent<AnnouncementHUDParent>();
                    to._EntityManager = from._EntityManager; to._PrefabLookupMap = from._PrefabLookupMap;
                    to._PrefabCollectionSystem = from._PrefabCollectionSystem; to._GameDataSystem = from._GameDataSystem;
                    news._AnnouncementParent = to;
                }
                if (news._AnnouncementParent != null) Plugin.Try("told", () => Told.Begin(player));
                Plugin.Try("remap", Remap);
                Plugin.Try("pick", () => Aiming.ShowPick(player));
                // The places for items are only filled in while the buttons for playing are in use, and those are player 1's.
                playing ??= Session.World.GetExistingSystemManaged<GameplayInputSystem>().Cast<IInputContext>();
                bool own = Pads.System.IsContextRegistered(playing);
                if (!own) Pads.System.AddInputContext(playing, Session.World, 0);
                // When a menu opens or closes, the one for the clan looks again for its list in the place for it, and would find player 1's.
                var ground = Turn.Ui.UI?.CanvasBase; var clanPlace = ground?.HUDClanParent;
                if (clanPlace != null) { if (circleHome == null) circleHome = HomeLike(clanPlace); ground.HUDClanParent = circleHome; }
                try { foreach (var s in systems) if (s.Pointer != news.Pointer || news._AnnouncementParent != null) Plugin.Try(s.GetIl2CppType().Name, s.Update); }
                finally { if (!own) Pads.System.RemoveInputContext(playing); if (clanPlace != null) ground.HUDClanParent = clanPlace; }
                Plugin.Try("journal", ShowJournal);
                Plugin.Try("lessons", ShowLessons);
                if (MenuSet.Of(player) is { } menus) Plugin.Try("quests", menus.Tasks);
                bars.Update();
                Plugin.Try("numbers", numbers.Update);
                Plugin.Try("fallen", fallen.Update);
                Plugin.Try("wheel", Wheel.Update);
                Plugin.Try("items", UseItems);
                Plugin.Try("camera hints", CameraHints);
            } finally { Pads.ShowButtons(false); Told.End(); }
        });
        bool away = fallen.Covers || player.Asleep; // as player 1's while in the coffin
        if (bottomBar.activeSelf == away) bottomBar.SetActive(!away);
        rest.alpha = away ? 0 : 1;
        Plugin.Try("adopt", Adopt);
        var em = Session.World.EntityManager;
        if (em.HasComponent<Health>(player.Character)) {
            var h = em.GetComponentData<Health>(player.Character);
            var now = new int2((int)math.ceil(h.Value), (int)math.ceil(h.MaxHealth._Value));
            if (!now.Equals(healthShown)) { healthShown = now; health.ForceSet($"{now.x} / {now.y}"); }
        }
        // They sign up for player 1's buttons, some of them again each time they have something to show.
        if (listening == null) {
            listening = new();
            foreach (var s in systems.Append(lessons)) { var i = s.TryCast<IInputContext>(); if (i != null) listening.Add(i); }
        }
        foreach (var i in listening) if (Pads.System.IsContextRegistered(i)) Pads.System.RemoveInputContext(i);
        MenuSet.Of(player)?.Unlist(listening); // nor for their own menus' buttons: they are handed theirs
        ran = true;
    }

    private GameObject cameraList;
    private StunShared.UI.Motion2DInOut cameraMotion;
    private void CameraHints() {
        if (cameraHints == null) return;
        if (cameraList == null) {
            cameraList = cameraHints.transform.Find("Bindings")?.gameObject;
            if (cameraList == null) return;
            cameraMotion = cameraList.GetComponent<StunShared.UI.Motion2DInOut>();
        }
        bool held = player.Controls != null && !InMenu && player.Controls.Held.Contains(ButtonInputAction.RotateCamera);
        if (held != cameraShown) {
            cameraShown = held;
            if (held) { // until the game fills it in, it holds the words of its template, which are about something else
                cameraList.SetActive(true);
                cameraHints._InputActionSystem = Pads.System;
                cameraHints.RefreshCameraInputReminder(true);
                cameraMotion?.Evaluate(true, true);
            }
            else cameraList.SetActive(false);
        } else if (held) cameraMotion?.Evaluate(true);
    }

    // What the guest's systems have made goes where player 1's is, in the guest's part of the screen.
    private void Adopt() {
        var p1 = Session.World;
        Adopt(clock._ClockParent?.transform, p1.GetExistingSystemManaged<ClockHUDSystem>()._ClockParent?.transform, ref clockHome);
        var theirs = p1.GetExistingSystemManaged<MiniMapHUDSystem>();
        minimap._MapScale = BigMap.Zoom(player); // which player 1 sets for everybody
        Adopt(minimap._MiniMapParent?.transform, theirs._MiniMapParent?.transform, ref minimapHome);
        Adopt(announcements._AnnouncementParent?.transform, p1.GetExistingSystemManaged<AnnouncementHUDSystem>()._AnnouncementParent?.transform, ref announcementsHome);
        if (announcementsHome != null) {
            if (news._AnnouncementParent != null && news._AnnouncementParent.transform.parent != announcementsHome) news._AnnouncementParent.transform.SetParent(announcementsHome, false);
            int under = bottomBar.transform.GetSiblingIndex();
            if (announcementsHome.GetSiblingIndex() != under - 1) announcementsHome.SetSiblingIndex(announcementsHome.GetSiblingIndex() < under ? under - 1 : under); // over the clock
        }
        Adopt(target._TargetInfoParent?.transform, p1.GetExistingSystemManaged<TargetInfoParentSystem>()._TargetInfoParent?.transform, ref targetHome);
        Adopt(lesson?.transform, p1.GetExistingSystemManaged<TutorialSystem>()._TutorialParent?.transform, ref lessonHome);
        Adopt(danger._DangerTextParent?.transform, p1.GetExistingSystemManaged<DangerTextParentSystem>()._DangerTextParent?.transform, ref dangerHome);
        Adopt(alerts._AlertsParent?.transform, p1.GetExistingSystemManaged<AlertsUISystem>()._AlertsParent?.transform, ref alertsHome);
        Adopt(feeding._FeedInteractionProgress?.transform, p1.GetExistingSystemManaged<FeedInteractionProgressSystem>()._FeedInteractionProgress?.transform, ref feedingHome);
        Adopt(reviving._ReviveCancel?.transform, p1.GetExistingSystemManaged<ReviveCancelSystem>()._ReviveCancel?.transform, ref revivingHome);
        Hud.Raise(reviving, frame);
        Adopt(friends._ClanParent?.transform, p1.GetExistingSystemManaged<ClanClientSystem>()._ClanParent?.transform, ref friendsHome);
        Adopt(circle._PlayerListOverlay?.transform, p1.GetExistingSystemManaged<VoiceOverlaySystem>()._PlayerListOverlay?.transform, ref circleHome);
        if (circle._PlayerListOverlay != null) Hud.PlaceClan(circle._PlayerListOverlay.transform.Cast<RectTransform>(), frame);
    }
    private void Adopt(Transform mine, Transform theirs, ref RectTransform home) {
        if (mine == null || theirs == null || mine.Pointer == theirs.Pointer) return;
        if (home == null) home = HomeLike(theirs.parent.Cast<RectTransform>());
        if (mine.parent == null || mine.parent.Pointer != home.Pointer) mine.SetParent(home, false);
    }
    // An empty place laid out as the one player 1's is in.
    private RectTransform HomeLike(RectTransform like) {
        bool canvas = like.GetComponent<Canvas>() != null || like.name == "SplitScreenFrame";
        var home = new GameObject("SplitScreen" + like.name).AddComponent<RectTransform>();
        home.SetParent(frame, false);
        if (canvas) { home.anchorMin = Vector2.zero; home.anchorMax = Vector2.one; home.offsetMin = home.offsetMax = Vector2.zero; }
        else { home.anchorMin = like.anchorMin; home.anchorMax = like.anchorMax; home.pivot = like.pivot; home.anchoredPosition = like.anchoredPosition; home.sizeDelta = like.sizeDelta; }
        home.SetAsFirstSibling(); // under the bar and the menus
        clockHome?.SetAsFirstSibling(); // it has the dark disc that the minimap lies on
        return home;
    }

    private bool InMenu => Menus.Owner == player || MenuSet.Open(player);
    private static readonly System.IntPtr toDirection = Wheel.Input.Listener(typeof(ProjectM.Presentation.AimDirectionPreviewSystem)), toTarget = Wheel.Input.Listener(typeof(ProjectM.Presentation.AimWorldTargetPreviewSystem));
    private static readonly System.IntPtr toLessons = Wheel.Input.Listener(typeof(TutorialSystem)), toReviving = Wheel.Input.Listener(typeof(ReviveCancelSystem));
    private Wheel.Input given;
    /// The hints that teach the buttons. How far somebody has got with them is kept for each user.
    private void ShowLessons() {
        if (player.Controls != null) {
            var held = InMenu ? new HashSet<ButtonInputAction>() : player.Controls.Held;
            var input = new Wheel.Input(System.Linq.Enumerable.Where(before, b => !held.Contains(b)), System.Linq.Enumerable.Where(held, b => !before.Contains(b)), held, player.Controls);
            input.Give(lessons, toLessons);
            input.Give(reviving, toReviving);
            input.Give(direction, toDirection); input.Give(aimedAt, toTarget);
            given?.Dispose(); given = input; // the one for being down keeps what it is given and reads it when it runs: freed at once, that crashed the game
            before.Clear(); before.UnionWith(held);
        }
        Events.Catch(player, () => {
            lessons.Update();
            if (lesson == null && (lesson = lessons._TutorialParent) != null) lesson.enabled = false; // it would look after itself outside the player's turn
            if (lesson != null && lesson.isActiveAndEnabled == false && lesson.gameObject.activeInHierarchy) lesson.Update();
        });
    }

    // The system makes its own display, next to player 1's.
    private void ShowJournal() {
        if (pages == null) {
            pages = journal._AchievementParent;
            if (pages == null) return;
            pages.transform.SetParent(frame, false);
            pages.enabled = false; // it would look after itself outside the player's turn
        }
        pages.Update();
        // With three in a narrow view only the topmost has room for it; the others would have it across somebody's health.
        var view = Views.Of(player); var area = Hud.AreaOf(player);
        bool room = view?.Camera == null || view.Watching.Count < 3 || area.yMax > view.Camera.rect.yMax - 0.01f;
        if (pagesGroup == null) pagesGroup = pages.gameObject.GetComponent<CanvasGroup>() ?? pages.gameObject.AddComponent<CanvasGroup>();
        pagesGroup.alpha = room ? 1 : 0;
        if (player.Controls == null || InMenu || !player.Controls.Down.Contains(ButtonInputAction.JournalClaim)) return;
        foreach (var e in pages.AchievementEntries)
            if (e.gameObject.activeInHierarchy && e.ClaimButtonParent.activeInHierarchy) { Events.Catch(player, e.ClaimButton.onClick.Invoke); return; }
    }

    // The last four are on the same buttons as the first ones, with another one held.
    private void UseItems() {
        if (player.Controls == null || player.Down || player.Dead || InMenu || Wheel.Open) return;
        int from = player.Controls.Held.Contains(ButtonInputAction.BlockActionBar) ? 4 : 0;
        for (int i = from; i < from + 4; i++) if (player.Controls.Down.Contains(slots[i])) { Events.Catch(player, () => items.TryUseSlot(i)); return; }
    }

    public void Remove() {
        if (canvas != null) Object.Destroy(canvas);
        if (Session.World != null && Session.World.IsCreated) { foreach (var s in systems) Session.World.DestroySystemManaged(s); Session.World.DestroySystemManaged(lessons); Session.World.DestroySystemManaged(remap); }
        systems.Clear();
        given?.Dispose(); given = null;
        bars.Remove();
        numbers.Remove();
    }
}

public static class Hud {
    // The canvases of which player 1 gets the part that is theirs.
    private static readonly string[] own = { "BottomBarCanvas", "HUDClockCanvas", "JournalCanvas", "HUDWheelCanvas", "TargetInfoPanelCanvas" };
    private static readonly List<RectTransform> frames = new();
    // One canvas has things of player 1 and things of whoever has a menu open; and each menu has its own canvas.
    private static readonly string[] player1s = { "HUDOther", "HUDChatParent", "HUDClan", "HUDTutorial", "HUDEdgeParent", "HUDRecipeTrackerParent", "FadeScreen", "AlertParent" };
    private static readonly string[] owners = { "InputReminderBannerParent", "HUDBuildWheel", "HUDDragAndDrop", "TooltipParent", "PopupNode", "MenuParent" };
    private static RectTransform sharedCanvas, player1Frame, ownerFrame;
    private static readonly Dictionary<System.IntPtr, RectTransform> menuFrames = new();
    private static readonly Dictionary<System.IntPtr, (Player, bool)> menuOf = new(); // whose menu it was last, and whether it keeps the shape of the screen
    public static GuestHud Of(Player p) => guests.TryGetValue(p, out var h) ? h : null;
    private static readonly Dictionary<Player, GuestHud> guests = new();
    private static readonly Dictionary<Player, GameObject> lights = new();
    private static GameObject light;

    public static void Install(World w) {
        Bars.Install(w);
        Numbers.Install(w);
        MenuSet.Install(); guests.Clear(); lights.Clear(); frames.Clear(); menuFrames.Clear(); menuOf.Clear(); moved.Clear(); gaps.Clear(); beside.Clear(); rows.Clear(); OfGuests.Clear(); sharedCanvas = null;
        Carrier.Install(w, "PresentationSystemGroup", "DebugCubeSystem", "UIGroup", Fill);
    }

    public static RectTransform NewFrame(Transform canvas) {
        var t = new GameObject("SplitScreenFrame").AddComponent<RectTransform>();
        t.SetParent(canvas, false);
        t.pivot = new Vector2(0, 0);
        Place(t, new Rect(0, 0, 1, 1));
        return t;
    }

    /// Puts a frame over a part of the screen. Its contents are laid out as on a smaller screen and shrunk to fit.
    public static void Place(RectTransform frame, Rect area, float least = 1330, float tall = 700) {
        var size = frame.parent.Cast<RectTransform>().rect.size;
        float width = area.width * size.x, scale = Mathf.Min(1, width / least, area.height * size.y / tall);
        var want = new Vector2(width, area.height * size.y) / scale;
        var at = new Vector2(area.x * size.x, area.y * size.y);
        if (frame.sizeDelta == want && frame.anchoredPosition == at && Mathf.Approximately(frame.localScale.x, scale)) return;
        frame.anchorMin = frame.anchorMax = Vector2.zero;
        frame.anchoredPosition = at;
        frame.sizeDelta = want;
        frame.localScale = new Vector3(scale, scale, 1);
    }

    /// With two players everybody's HUD keeps its place on the screen, also while the view is shared. With more, it is in the view
    /// of its player, next to those who share it.
    public static Rect AreaOf(Player p) {
        int n = 0, index = 0;
        foreach (var q in Session.Players) if (q != null && (q.HasPosition || q == p)) { if (q == p) index = n; n++; }
        var view = n > 2 ? Views.Of(p) : null;
        if (view == null || view.Camera == null) return Views.Place(index, n);
        var r = view.Camera.rect;
        int count = view.Watching.Count, at = 0;
        foreach (var q in view.Watching) if (q.Slot < p.Slot) at++;
        var part = count > 2 && r.width == 1 && r.height == 1 ? Views.Place(at, count)
            : r.width < r.height ? new Rect(0, 1 - (at + 1f) / count, 1, 1f / count) : new Rect((float)at / count, 0, 1f / count, 1);
        return new Rect(r.x + part.x * r.width, r.y + part.y * r.height, part.width * r.width, part.height * r.height);
    }

    /// Who has the upper right corner of a view: its clock and map go there, as large as when everybody has their own, with room for the rest.
    public static Player Corner(Player p) {
        var all = Views.Of(p)?.Watching;
        if (all == null || all.Count < 2) return p;
        Player best = null; float most = -1;
        foreach (var q in all) { var a = AreaOf(q); if (a.xMax + a.yMax > most) { most = a.xMax + a.yMax; best = q; } }
        return best;
    }

    // Who shares a view has their bars one above the other at its bottom: higher up they would cover what happens.
    private static float BarAt(Player p, Rect area) {
        var camera = Views.Of(p)?.Camera;
        if (camera == null) return area.y;
        float bottom = camera.rect.y, below = Mathf.Round((area.y - bottom) / area.height);
        return below < 1 ? area.y : bottom + below * 0.18f;
    }

    /// Another one's bar is right above this player's.
    public static bool Under(Player p, Rect area) {
        var v = Views.Of(p);
        if (v == null || v.Watching.Count < 2 || BarAt(p, area) != area.y) return false;
        foreach (var o in v.Watching) if (o != p && BarAt(o, AreaOf(o)) > area.y + 0.01f && Mathf.Approximately(AreaOf(o).x, area.x)) return true;
        return false;
    }

    private static float waitingSince;
    private static bool Shown(BottomBarParent bar) {
        var c = bar.transform.Find("Content");
        if (c == null) return bar.gameObject.activeInHierarchy;
        var g = c.GetComponent<CanvasGroup>();
        return c.gameObject.activeInHierarchy && (g == null || g.alpha > 0.99f);
    }

    public static void Tick() {
        if (sharedCanvas == null) foreach (var c in Object.FindObjectsOfType<Canvas>()) {
            var t = c.isRootCanvas ? c.transform.Find("HUDOther") : null;
            if (t == null) continue;
            sharedCanvas = c.transform.Cast<RectTransform>();
            player1Frame = NewFrame(sharedCanvas); ownerFrame = NewFrame(sharedCanvas);
            foreach (var name in player1s) sharedCanvas.Find(name)?.SetParent(player1Frame, false);
            foreach (var name in owners) sharedCanvas.Find(name)?.SetParent(ownerFrame, false);
        }
        if (frames.Count == 0)
            foreach (var c in Object.FindObjectsOfType<Canvas>()) if (c.isRootCanvas && System.Array.IndexOf(own, c.name) >= 0) frames.Add(NewFrame(c.transform));
        foreach (var f in frames) {
            // The game makes some parts only when they are needed.
            if (f == null || f.parent.childCount < 2) continue;
            for (int i = f.parent.childCount - 1; i >= 0; i--) { var t = f.parent.GetChild(i); if (t.Pointer != f.Pointer) { t.SetParent(f, false); t.SetAsFirstSibling(); } }
        }
        // Announcements are put with the things of whoever has a menu open, but these are player 1's.
        var said = Session.World.GetExistingSystemManaged<AnnouncementHUDSystem>()?._AnnouncementParent?.transform;
        if (said != null && player1Frame != null && (said.parent == null || said.parent.Pointer != player1Frame.Pointer)) said.SetParent(player1Frame, false);
        Bars.Tick();
        Numbers.Tick();
        foreach (var p in Session.Players) {
            if (p == null || !p.HasPosition) continue;
            var area = AreaOf(p);
            if (Menus.Viewer == p) { PlaceMenu(p, area); PlaceQuestions(area); }
            if (p.Slot == 0) { if (player1Frame != null) { Place(player1Frame, area); PlaceClan(); } foreach (var f in frames) if (f != null) Place(f, f.parent.name == "BottomBarCanvas" ? new Rect(area.x, BarAt(p, area), area.width, area.height) : f.parent.name == "HUDClockCanvas" ? AreaOf(Corner(p)) : area); continue; }
            if (!guests.TryGetValue(p, out var hud)) {
                // Player 1 may be using the keyboard, and then the game has made only the bar for that.
                var ui = Turn.Ui.UI;
                var around = ui?.BottomBar == null ? null : ui.BottomBar.GetComponentInParent<Canvas>();
                if (around == null || ui.CanvasBase?.BottomBarParentPrefab_Gamepad == null) continue;
                var live = Turn.Ui._BottomBar_Gamepad;
                // At the first waking up in a new world player 1's bar is still hidden or fading in, and a copy would stay so.
                if (live != null && !Shown(live) && Time.unscaledTime < (waitingSince > 0 ? waitingSince : waitingSince = Time.unscaledTime) + 60) continue;
                waitingSince = 0;
                hud = guests[p] = new GuestHud(p, live != null ? live : ui.CanvasBase.BottomBarParentPrefab_Gamepad, around.rootCanvas);
            }
            // Like player 1's, it is away while they have a whole-screen menu.
            hud.Show(area, BarAt(p, area), !Mirror.IsOpen(p) && MenuSet.Of(p)?.Type is not (HUDMenuType.FullscreenMenu or HUDMenuType.CharacterCreationMenu));
            Light(p);
        }
        // Some stay up for a moment, or under another one. The screen may also get its real size only after they have opened.
        foreach (var (c, f) in menuFrames) {
            if (f == null || !f.gameObject.activeInHierarchy || !menuOf.TryGetValue(c, out var of) || !of.Item1.HasPosition) continue;
            if (of.Item2) PlaceWhole(f, AreaOf(of.Item1), f); else PlaceRow(f, AreaOf(of.Item1), Menus.Type);
            Descriptions(f);
        }
    }

    // In a low view the list of the clan would lie over the health.
    private static RectTransform clan;
    private static void PlaceClan() {
        if (clan == null) clan = player1Frame.Find("HUDClan/PlayerList_Overlay(Clone)")?.TryCast<RectTransform>();
        if (clan != null) PlaceClan(clan, player1Frame);
    }
    public static void PlaceClan(RectTransform list, RectTransform frame) {
        var want = new Vector2(list.anchoredPosition.x, -Mathf.Min(392, frame.sizeDelta.y - 410));
        if (list.anchoredPosition != want) list.anchoredPosition = want;
    }

    // The descriptions of things are placed for a menu as wide as the screen, with the one to compare with on their left.
    private static readonly Dictionary<System.IntPtr, List<RectTransform>> descriptions = new();
    private static readonly Dictionary<int, (Vector2 from, Vector2 to)> moved = new();
    private static float nextSearch;
    private static readonly Dictionary<System.IntPtr, float> beside = new(); // how much room there is for them next to a menu that is by itself
    private static void Descriptions(RectTransform f) {
        if (f.rect.width * f.lossyScale.x > Screen.width * 0.9f) return;
        if (Time.unscaledTime > nextSearch) { descriptions.Clear(); nextSearch = Time.unscaledTime + 0.5f; }
        if (!descriptions.TryGetValue(f.Pointer, out var all)) {
            descriptions[f.Pointer] = all = new();
            foreach (var d in f.GetComponentsInChildren<FakeTooltip>(true)) if (d.transform.parent.GetComponent<FakeTooltip>() == null) all.Add(d.transform.Cast<RectTransform>());
        }
        foreach (var t in all) {
            if (t == null || !t.gameObject.activeInHierarchy) continue;
            // From where the game wants it, not from where it was moved to while the menu was still sliding in.
            // Each way by itself: it is moved up and down for every item.
            if (moved.TryGetValue(t.GetInstanceID(), out var m)) {
                var at = t.anchoredPosition;
                t.anchoredPosition = new Vector2(Mathf.Abs(at.x - m.to.x) < 0.5f ? m.from.x : at.x, Mathf.Abs(at.y - m.to.y) < 0.5f ? m.from.y : at.y);
            }
            // The game keeps it on the screen as if it were as large as on a whole screen, which pushes it over the menu of
            // whoever plays at the right edge. Back to where the game asked for; KeepInside does the same with its real size.
            var asked = t.GetComponent<FakeTooltip>()._CachedPosition;
            if (asked.x > t.position.x + 0.5f) t.position = new Vector3(asked.x, t.position.y, t.position.z);
            var wanted = t.anchoredPosition;
            float fit = beside.TryGetValue(f.Pointer, out float room) && t.rect.width > room ? room / t.rect.width : 1;
            if (!Mathf.Approximately(t.localScale.x, fit)) t.localScale = new Vector3(fit, fit, 1);
            float scale = t.lossyScale.y, bottom = t.position.y + t.rect.yMin * scale;
            for (int i = 0; i < t.childCount; i++) {
                var c = t.GetChild(i);
                if (!c.gameObject.activeSelf || c.GetComponent<FakeTooltip>() == null) continue;
                var other = c.Cast<RectTransform>();
                other.position = new Vector3(t.position.x + (t.rect.center.x - other.rect.center.x) * scale, bottom - 6 * scale - other.rect.yMax * scale, 0);
                bottom = other.position.y + other.rect.yMin * scale;
            }
            float least = f.position.y + f.rect.yMin * f.lossyScale.y + 10 * scale;
            if (bottom < least) t.position += new Vector3(0, least - bottom, 0);
            KeepInside(f, t);
            moved[t.GetInstanceID()] = (wanted, t.anchoredPosition);
        }
    }
    private static void KeepInside(RectTransform frame, RectTransform t) {
        float scale = t.lossyScale.x, left = t.position.x + t.rect.xMin * scale, right = t.position.x + t.rect.xMax * scale;
        float from = frame.position.x + frame.rect.xMin * frame.lossyScale.x + 10 * scale, to = frame.position.x + frame.rect.xMax * frame.lossyScale.x - 10 * scale;
        float by = left < from ? from - left : right > to ? to - right : 0;
        if (Mathf.Abs(by) > 0.5f) t.position += new Vector3(by, 0, 0);
    }

    // Questions such as "Apply changes to your character?" darken and cover the whole screen.
    public static void PlaceQuestions(Rect area, bool always = false) {
        var s = PopupHelper.GetGenericPopupSystem();
        if (s == null || !always && !s.AnyPopupOpened) return;
        foreach (var popup in new Component[] { s._GenericPopup, s._GenericInputTextPopup, s._SplitStackPopup, s._ReportingPopup }) {
            if (popup == null || !always && !popup.gameObject.activeInHierarchy) continue;
            var t = popup.transform.Cast<RectTransform>();
            if (t.anchorMin != area.min) t.anchorMin = area.min;
            if (t.anchorMax != area.max) t.anchorMax = area.max;
        }
    }

    // In a low view a menu reaches down to where the line with its buttons is, and would cover it. There is room below.
    private static void PlaceButtons(RectTransform frame) {
        var line = frame.Find("InputReminderBannerParent/InputReminderBanner(Clone)/InputContextEntriesContainer")?.TryCast<RectTransform>();
        if (line == null) return;
        float y = frame.sizeDelta.y < 800 ? 6 : 56;
        if (line.anchoredPosition.y != y) line.anchoredPosition = new Vector2(line.anchoredPosition.x, y);
    }

    /// A guest's own menus.
    public static void PlaceOwn(MenuSet set, Player p) {
        var menu = set.IsOpen ? set.Menu : null;
        Place(set.Under, AreaOf(p)); Place(set.Over, AreaOf(p));
        PlaceButtons(set.Under);
        bool whole = menu != null && menu.TryCast<FullscreenMenu>() != null;
        if (set.Frame.Find("SplitScreenGround") is { } g && g.gameObject.activeSelf != whole) g.gameObject.SetActive(whole);
        if (menu == null) { Place(set.Frame, AreaOf(p), 1330, 1080); return; }
        if (whole) PlaceWhole(set.Frame, AreaOf(p), menu.transform); else PlaceRow(set.Frame, AreaOf(p), set.Type);
        Descriptions(set.Frame);
    }
    private static void PlaceMenu(Player p, Rect area) {
        if (ownerFrame != null) { Place(ownerFrame, area); PlaceButtons(ownerFrame); }
        var menu = Turn.Ui.World.GetExistingSystemManaged<OpenHUDMenuSystem>().CurrentMenu;
        var canvas = menu == null ? null : menu.GetComponentInParent<Canvas>()?.rootCanvas;
        if (canvas == null) return;
        if (!menuFrames.TryGetValue(canvas.Pointer, out var f) || f == null) {
            f = menuFrames[canvas.Pointer] = NewFrame(canvas.transform);
            f.gameObject.AddComponent<RectMask2D>();
        }
        Gather(f);
        menuOf[canvas.Pointer] = (p, menu.TryCast<FullscreenMenu>() != null || Menus.Type == HUDMenuType.FullscreenMenu);
    }
    // Your own things, and next to them what is in the chest or on the workbench. Between them is room for a whole screen's width.
    private static readonly Dictionary<System.IntPtr, float> gaps = new();
    private static readonly Dictionary<System.IntPtr, HorizontalLayoutGroup> rows = new();
    private static void PlaceRow(RectTransform f, Rect area, HUDMenuType type) {
        var row = f.Find("MenuParent")?.GetComponent<HorizontalLayoutGroup>();
        if (row == null && (!rows.TryGetValue(f.Pointer, out row) || row == null || !row.isActiveAndEnabled)) { // the character's menu has it further in
            row = null;
            foreach (var r in f.GetComponentsInChildren<HorizontalLayoutGroup>(false)) if (r.name == "MenuParent") { row = r; break; }
            rows[f.Pointer] = row;
        }
        if (row == null) { Place(f, area, type == HUDMenuType.CharacterCreationMenu ? 1920 : 1330, 1080); return; }
        if (!gaps.TryGetValue(row.Pointer, out float gap)) gap = gaps[row.Pointer] = row.spacing;
        // The signs for the triggers stand out on both sides.
        int left = 30;
        if (row.padding.right < 30) { row.padding.right = 30; row.SetDirty(); }
        float sum = 30 + row.padding.right; int n = 0;
        for (int i = 0; i < row.transform.childCount; i++) {
            var t = row.transform.GetChild(i).Cast<RectTransform>();
            if (t.gameObject.activeSelf && !t.name.StartsWith("Empty")) { sum += t.rect.width; n++; } // an empty one only fills up the row
        }
        bool alone = n == 1 && area.width < 0.9f;
        Place(f, area, alone ? 1440 : Mathf.Max(1330, sum + 10 * (n - 1)), 1080); // they reach that high
        if (alone) beside[f.Pointer] = (f.sizeDelta.x - (sum - 30 - row.padding.right)) / 2 - 24; else beside.Remove(f.Pointer);
        // One alone is in the middle of the player's own part. On a whole screen it is where the game has it.
        if (alone) left = Mathf.Max(30, Mathf.RoundToInt((f.sizeDelta.x - (sum - 30 - row.padding.right)) / 2));
        if (row.padding.left != left) { row.padding.left = left; row.SetDirty(); }
        if (n < 2) return;
        float fits = Mathf.Min(gap, (f.sizeDelta.x - sum) / (n - 1));
        if (!Mathf.Approximately(row.spacing, fits)) row.spacing = fits;
        // Opened in the same moment in which the views change their places, the row can stay as it was laid out before.
        for (int i = 0; i < row.transform.childCount; i++) {
            var t = row.transform.GetChild(i).Cast<RectTransform>();
            if (!t.gameObject.activeSelf || t.anchoredPosition.x - t.pivot.x * t.rect.width >= -1 && t.anchoredPosition.x + (1 - t.pivot.x) * t.rect.width <= f.sizeDelta.x + 1) continue;
            LayoutRebuilder.ForceRebuildLayoutImmediate(row.transform.Cast<RectTransform>());
            break;
        }
    }
    // A menu that is made for the whole screen fills the player's part, laid out for its shape (no bars above and below), on a dark ground.
    private static void PlaceWhole(RectTransform f, Rect area, Transform root) {
        var outer = root.Find("Root/OuterLayout")?.Cast<RectTransform>();
        var inner = outer?.Find("InnerLayout")?.Cast<RectTransform>();
        Place(f, area, inner != null ? inner.sizeDelta.x : 1330, 1080); // what is in it can't be narrower
        // As tall as the player's part is; the tabs and the row of buttons keep their height.
        if (inner != null) { Tall(outer, 0); Tall(inner, 106); if (inner.Find("ViewParent") is { } view) Tall(view.Cast<RectTransform>(), 210); }
        void Tall(RectTransform t, float less) { float h = f.sizeDelta.y - less; if (Mathf.Abs(t.sizeDelta.y - h) > 0.5f) t.sizeDelta = new Vector2(t.sizeDelta.x, h); }
        var spare = Vector2.zero;
        var mask = f.GetComponent<RectMask2D>();
        if (mask.padding != Vector4.zero) mask.padding = Vector4.zero;
        var ground = f.Find("SplitScreenGround")?.Cast<RectTransform>();
        if (ground == null) {
            var image = new GameObject("SplitScreenGround").AddComponent<Image>();
            image.color = new Color(0, 0, 0, 0.92f); image.raycastTarget = false;
            ground = image.rectTransform;
            ground.SetParent(f, false);
            ground.anchorMin = Vector2.zero; ground.anchorMax = Vector2.one;
        }
        ground.offsetMin = -spare; ground.offsetMax = spare;
        ground.SetAsFirstSibling();
    }
    private static void Gather(RectTransform f) {
        for (int i = f.parent.childCount - 1; i >= 0; i--) { var t = f.parent.GetChild(i); if (t.Pointer != f.Pointer) { t.SetParent(f, false); t.SetAsFirstSibling(); } }
    }

    // Parts of the guests' HUDs, which the game leaves alone.
    public static readonly HashSet<System.IntPtr> OfGuests = new();
    public static bool MayHide(HUDElementComponent __instance) => !MenuSet.InTurn && !OfGuests.Contains(__instance.Pointer); // what a guest's menu hides is their own, see MenuSet.Fill
    public static void Hide(Player owner, HUDElementType kinds) { foreach (var (p, hud) in guests) hud.Hide(p == owner ? kinds : default); }

    public static int Restored; // for tests
    // "You are downed!": in a part of the screen the two halves of the bar are close together, and its last line would lie behind them.
    public static void Raise(ReviveCancelSystem s, RectTransform frame) {
        if (s?._ReviveCancel == null) return;
        var t = s._ReviveCancel.transform.Cast<RectTransform>();
        float y = frame.sizeDelta.x < 1700 ? 48 : 0;
        if (t.anchoredPosition.y != y) t.anchoredPosition = new Vector2(t.anchoredPosition.x, y);
    }
    private static void Fill() {
        Menus.AfterUi();
        if (!Session.InGame) return;
        foreach (var (p, hud) in guests) if (p.HasPosition) hud.Update();
        MenuSet.Update();
        if (player1Frame != null) Plugin.Try("downed", () => Raise(Session.World.GetExistingSystemManaged<ReviveCancelSystem>(), player1Frame));
        foreach (var f in frames) {
            if (f == null || f.parent.name != "HUDWheelCanvas") continue;
            var wheels = Session.World.GetExistingSystemManaged<ActionWheelSystem>();
            // Guests' wheels are on canvases of their own, but their systems switch this one off whenever they have none open.
            var c = f.parent.GetComponent<Canvas>();
            if (c != null && wheels._CurrentActiveWheel != null && !c.enabled) { c.enabled = true; Restored++; }
            Wheel.Centre(wheels, f);
        }
    }

    // The game lights its player from above, so they stand out in the dark.
    private static void Light(Player p) {
        if (light == null) light = GameObject.Find("SceneLightingGameObjects/Player Spotlight");
        if (light == null) return;
        if (!lights.TryGetValue(p, out var l) || l == null) {
            var own = StunlockPlayerSpotlight.Instance;
            l = lights[p] = Object.Instantiate(light);
            StunlockPlayerSpotlight.Instance = own; // the newest one takes over
            l.name = "SplitScreenSpotlight" + (p.Slot + 1);
            Object.DontDestroyOnLoad(l);
        }
        l.transform.SetPositionAndRotation((Vector3)p.Position + (light.transform.position - (Vector3)Session.Players[0].Position), light.transform.rotation);
        // Choosing their looks, they are seen from the front.
        if (Mirror.Pose(p, 1, 40, out var eye, out var turn)) { eye += Vector3.up * 0.8f - turn * Vector3.forward * 1.5f; l.transform.SetPositionAndRotation(eye, Quaternion.LookRotation((Vector3)p.Position + Vector3.up * 0.9f - eye)); }
        Moods.Lamp(p, l);
        // Whoever has a view of their own gets the light of the place where they are.
        if (!Moods.Has(p)) {
            var by = Views.Of(p)?.Owner;
            var from = (by != null && by.Slot > 0 && lights.TryGetValue(by, out var theirs) && theirs != null ? theirs : light).GetComponent<Light>(); var to = l.GetComponent<Light>();
            to.enabled = from.enabled; to.color = from.color; to.intensity = from.intensity;
        }
        if (l.activeSelf != light.activeInHierarchy) l.SetActive(light.activeInHierarchy);
    }

    public static void Forget(Player p) {
        MenuSet.Forget(p);
        if (guests.Remove(p, out var h)) h.Remove();
        Moods.Forget(p); Blackout.Forget(p);
        if (lights.Remove(p, out var l) && l != null) Object.Destroy(l);
    }
}
