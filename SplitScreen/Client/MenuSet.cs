using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using ProjectM;
using ProjectM.UI;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Context = ProjectM.InputActionSystem.InputContextState;
using Lookup = Il2CppSystem.Collections.Generic.Dictionary<Il2CppSystem.Type, Unity.Entities.ComponentSystemBase>;

namespace SplitScreen.Client;

/// A guest's own set of the game's menus. A menu is a few entities with the things on the screen, and the systems that fill them: so a
/// guest gets instances of those systems, and what they make is only there in the guest's turn. In that turn everything that the
/// game has once (who listens for buttons, what is selected, where the menus go, how systems find each other) is the guest's.
public class MenuSet {
    private static readonly HashSet<string> also = new() { "InteractSystemHUD", "CharacterScreenCraftingSystem", "AbilityDetailsMapper", "TooltipsParentSystem", "PromptConfirmationCallbackSystem", "GamepadCursorSystem",
        "HandleJewelEquippedResponseSystem", "HandleClientActionResponseSystem", "SetHUDElementVisibilitySystem", "InventoryRouteTransferResponseSystem", "InventoryRouteTransferCompletedSystem", "TerritoryOwnerCacheSystem" };
    // These stay with player 1: dying, building and what is for developers.
    private static readonly HashSet<string> not = new() { "DeathMenuMapper", "SpawnMenuMapper", "DebugMenuMapper", "DebugViewMapper", "BuildInventoryItemMenuMapper", "BuildMenuMapper", "ArenaZoneMenuMapper" };
    private static bool Wanted(string n) => !not.Contains(n) && (also.Contains(n) || n.EndsWith("MenuMapper") || n.EndsWith("MenuMapperSystem"));

    // The journal: that they have opened the map, and the signs on it for good places for a first castle.
    private static readonly HashSet<string> quests = new() { "MapOpenedSystem_Client", "AddRecommendedTerritoryMarkerSystems", "UpdateRecommendedTerritoryMarkerSystems", "RemoveRecommendedTerritoryMarkerSystems" };
    private readonly List<ComponentSystemBase> tasks = new();
    /// In their turn, in every frame, also without a menu.
    public void Tasks() => Events.Catch(player, () => { foreach (var s in tasks) if (s.Enabled) Plugin.Try(s.GetIl2CppType().Name, s.Update); });
    private readonly List<Entity> signs = new(), otherSigns = new(); // on the map: theirs, and those of player 1 meanwhile
    private static EntityQuery signsNow;
    private static World signsOf;
    /// Theirs are known by the owner: when there are new ones, that they are visible doesn't tell whose they are.
    private void Swap(EntityManager em, List<Entity> hide, List<Entity> show, bool mine) {
        if (signsOf != Session.World) { signsOf = Session.World; signsNow = em.Query(Ecs.Type<TutorialMarker>(), Ecs.Type<EntityOwner>()); }
        var off = Ecs.Type<Disabled>();
        hide.Clear();
        if (!signsNow.IsEmpty) { foreach (var e in signsNow.ToEntityArray(Allocator.Temp)) if (em.GetComponentData<EntityOwner>(e).Owner == player.User == mine) hide.Add(e); foreach (var e in hide) em.AddComponent(e, off); }
        foreach (var e in show) if (em.Exists(e)) em.RemoveComponent(e, off);
    }

    private static readonly List<MenuSet> all = new();
    public static MenuSet Of(Player p) { foreach (var s in all) if (s.player == p) return s; return null; }
    public static bool Open(Player p) => Of(p)?.IsOpen == true;

    private readonly Player player;
    private readonly World world;
    private readonly List<ComponentSystemBase> screens = new(), listeners = new(), made = new();
    private readonly OpenHUDMenuSystem opener;
    // Questions, and how much of a stack to take. The game has one of these for everything, also for the main menu.
    private readonly GenericPopupSystem popups;
    private readonly UINavigationInputSystem walker; // goes through the page with the options; also in the world of the main menu
    private static MenuSet now;
    public static bool InTurn => now != null;
    private static void OwnPopups(ref GenericPopupSystem __result) { if (now?.popups != null) __result = now.popups; }
    private IEnumerable<Component> Popups => new Component[] { popups._GenericPopup, popups._GenericInputTextPopup, popups._SplitStackPopup, popups._ReportingPopup, popups._ChangeDifficultyPopup, popups._BrightnessPopup };
    private void PlacePopups(Rect area) {
        foreach (var c in Popups) {
            if (c == null) continue;
            var t = c.transform.Cast<RectTransform>();
            if (t.parent.Pointer != canvas.transform.Pointer) { t.SetParent(canvas.transform, false); t.SetAsLastSibling(); }
            Fit(c, area);
        }
    }
    /// Player 1's questions stay in their part of the screen as well.
    private static void PlaceFirst() {
        var one = Session.Players[0];
        if (one == null || Session.World is not { IsCreated: true } || PopupHelper.GetGenericPopupSystem() is not { } s) return;
        var area = Session.InGame && Session.Count > 1 ? Hud.AreaOf(one) : new Rect(0, 0, 1, 1);
        foreach (var c in new Component[] { s._GenericPopup, s._GenericInputTextPopup, s._SplitStackPopup, s._ReportingPopup, s._ChangeDifficultyPopup, s._BrightnessPopup }) if (c != null) Fit(c, area);
    }
    /// Into a part of the screen, smaller if it is too wide for it.
    private static void Fit(Component c, Rect area) {
        var t = c.transform.Cast<RectTransform>();
        var whole = t.parent.Cast<RectTransform>().rect.size;
        var room = new Vector2(area.width * whole.x, area.height * whole.y);
        bool wide = c.TryCast<ChangeDifficultyPopup>() != null || c.TryCast<BrightnessCalibrationPopup>() != null, all = c.TryCast<Transform>() != null;
        float scale = Mathf.Min(1, room.x / (all ? 1920 : wide ? 1700 : 960), room.y / (all ? 1080 : wide ? 780 : 640));
        var more = room * (1 / scale - 1);
        if (t.anchorMin != area.min) t.anchorMin = area.min;
        if (t.anchorMax != area.max) t.anchorMax = area.max;
        if (t.sizeDelta != more) t.sizeDelta = more;
        if (!Mathf.Approximately(t.localScale.x, scale)) t.localScale = new Vector3(scale, scale, 1);
    }
    private readonly Lookup lookup;
    private readonly Il2CppSystem.Collections.Generic.List<Context> contexts;
    private readonly EventSystem selection;
    private readonly GameObject canvas;
    public readonly RectTransform Frame, Under, Over;
    private HUDElementType hidden;
    private readonly List<Entity> mine = new();
    public HUDMenuType Type => opener.CurrentMenuType;
    public HUDMenu Menu => opener.CurrentMenu;
    public bool IsOpen => opener.CurrentMenuType != HUDMenuType.None;
    private int until; // it runs up to this frame, also with no menu open yet

    // ---- making it ----

    public MenuSet(Player p, UICanvasBase original) {
        player = p; world = Session.World;
        var em = world.EntityManager;
        var ui = original.Canvas;
        canvas = new GameObject("SplitScreenMenus" + (p.Slot + 1));
        UnityEngine.Object.DontDestroyOnLoad(canvas);
        var c = canvas.AddComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = ui.sortingOrder + 1;
        var like = ui.GetComponent<CanvasScaler>(); var scaler = canvas.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = like.uiScaleMode; scaler.referenceResolution = like.referenceResolution; scaler.screenMatchMode = like.screenMatchMode; scaler.matchWidthOrHeight = like.matchWidthOrHeight;
        canvas.AddComponent<GraphicRaycaster>();
        Under = Hud.NewFrame(canvas.transform); Frame = Hud.NewFrame(canvas.transform); Over = Hud.NewFrame(canvas.transform);
        Frame.gameObject.AddComponent<RectMask2D>();
        // The line with the buttons, which darkens what is behind it, is behind the menu, and as large as player 1's.
        for (int i = 0; i < places.Length; i++) homes.Add(Home(places[i].get(original), i is 1 or 2 ? Over : i is 3 or 4 ? Under : Frame));
        if (original.InputReminderBanner != null) banner = NewBanner(original.InputReminderBanner, homes[^1]);

        selection = new GameObject("SplitScreenSelection" + (p.Slot + 1)).AddComponent<EventSystem>();
        UnityEngine.Object.DontDestroyOnLoad(selection.gameObject);
        selection.sendNavigationEvents = false;

        contexts = EmptyLike(Pads.System._InputContexts);
        lookup = new Lookup(world.m_SystemLookup.Cast<Il2CppSystem.Collections.Generic.IDictionary<Il2CppSystem.Type, ComponentSystemBase>>());

        var before = new HashSet<Entity>();
        foreach (var e in em.GetAllEntities(Allocator.Temp)) before.Add(e);
        var wanted = new List<(ComponentSystemBase, List<ComponentSystemBase>)>();
        foreach (var s in world.Systems) {
            var g = s.TryCast<ComponentSystemGroup>();
            if (g == null) continue;
            string of = g.GetIl2CppType().Name;
            foreach (var m in g.m_managedSystemsToUpdate) {
                if (m == null) continue;
                string n = m.GetIl2CppType().Name;
                if (of == "UIGroup" && Wanted(n)) wanted.Add((m, screens));
                else if (n is "MenuInputSystem" or "UINavigationInputSystem") wanted.Add((m, listeners));
                else if (quests.Contains(n)) wanted.Add((m, tasks));
            }
        }
        var nav = world.GetExistingSystemManaged<UINavigationInputSystem>();
        if (nav != null && !wanted.Any(w => w.Item1.Pointer == nav.Pointer)) wanted.Add((nav, listeners));
        Turn.Begin(p, null);
        try {
            Lend(em);
            try {
                popups = PopupHelper.GetGenericPopupSystem().World.CreateSystemManaged<GenericPopupSystem>();
                if (popups.World.GetExistingSystemManaged<UINavigationInputSystem>() != null) walker = popups.World.CreateSystemManaged<UINavigationInputSystem>();
                opener = (OpenHUDMenuSystem)Make(world.GetExistingSystemManaged<OpenHUDMenuSystem>(), null);
                foreach (var (o, to) in wanted) Plugin.Try("make " + o.GetIl2CppType().Name, () => Make(o, to));
                foreach (var s in made) Relink(s, pairs);
                foreach (var e in em.GetAllEntities(Allocator.Temp)) if (!before.Contains(e)) { created.Add(e); }
            } finally { TakeBack(em); }
        } finally { Turn.End(); }
        all.Add(this);

        ComponentSystemBase Make(ComponentSystemBase o, List<ComponentSystemBase> to) {
            var type = o.GetIl2CppType();
            var s = o is OpenHUDMenuSystem ? world.CreateSystemManaged<OpenHUDMenuSystem>() : world.CreateSystemManaged(type);
            pairs[o.Pointer] = s; lookup[type] = s; made.Add(s); to?.Add(s);
            return s;
        }
    }
    public readonly List<Entity> created = new();
    private Lookup originals;
    private readonly Dictionary<IntPtr, ComponentSystemBase> pairs = new();
    // Their HUD can come later: in a new world the menus are there first.
    private GuestHud joined;
    private void Join(GuestHud hud) {
        joined = hud;
        if (banner != null) hud.Components.InputReminderBanner = banner;
        foreach (var h in hud.Systems) {
            var type = h.GetIl2CppType();
            if (world.m_SystemLookup.TryGetValue(type, out var o) && o.Pointer != h.Pointer) pairs[o.Pointer] = h;
            lookup[type] = h;
        }
        foreach (var s in made.Concat(hud.Systems)) Relink(s, pairs);
    }

    // Systems keep links to each other from when they were made: those to player 1's become links to the guest's.
    private static unsafe void Relink(ComponentSystemBase s, Dictionary<IntPtr, ComponentSystemBase> pairs) {
        for (var k = IL2CPP.il2cpp_object_get_class(s.Pointer); k != IntPtr.Zero; k = IL2CPP.il2cpp_class_get_parent(k)) {
            IntPtr at = IntPtr.Zero, f;
            while ((f = IL2CPP.il2cpp_class_get_fields(k, ref at)) != IntPtr.Zero) {
                if ((IL2CPP.il2cpp_field_get_flags(f) & 0x10) != 0 || IL2CPP.il2cpp_type_get_type(IL2CPP.il2cpp_field_get_type(f)) != 0x12) continue;
                var place = s.Pointer + (int)IL2CPP.il2cpp_field_get_offset(f);
                if (pairs.TryGetValue(*(IntPtr*)place, out var to)) IL2CPP.il2cpp_gc_wbarrier_set_field(s.Pointer, place, to.Pointer);
            }
        }
    }
    private static unsafe Il2CppSystem.Collections.Generic.List<Context> EmptyLike(Il2CppSystem.Collections.Generic.List<Context> l) {
        var items = *(IntPtr*)(l.Pointer + 0x10);
        var list = IL2CPP.il2cpp_object_new(IL2CPP.il2cpp_object_get_class(l.Pointer));
        var result = new Il2CppSystem.Collections.Generic.List<Context>(list);
        var array = IL2CPP.il2cpp_array_new(IL2CPP.il2cpp_class_get_element_class(IL2CPP.il2cpp_object_get_class(items)), 32);
        IL2CPP.il2cpp_gc_wbarrier_set_field(list, list + 0x10, array);
        *(int*)(list + 0x18) = 0;
        return result;
    }

    // Where the canvas says that menus and what belongs to them go.
    private static readonly (Func<UICanvasBase, RectTransform> get, Action<UICanvasBase, RectTransform> set)[] places = {
        (c => c.HUDMenuParent, (c, t) => c.HUDMenuParent = t), (c => c.HUDDragAndDropParent, (c, t) => c.HUDDragAndDropParent = t), (c => c.TooltipsParent, (c, t) => c.TooltipsParent = t),
        (c => c.ScreenCraftingParent, (c, t) => c.ScreenCraftingParent = t), (c => c.InputReminderBannerParent, (c, t) => c.InputReminderBannerParent = t) };
    private readonly List<RectTransform> homes = new();
    // The line that explains the buttons.
    private readonly InputReminderBanner banner;
    public InputReminderBanner Banner => banner;
    private InputReminderBanner ownBanner;
    private static RectTransform Home(RectTransform like, RectTransform frame) {
        var t = new GameObject(like.name).AddComponent<RectTransform>();
        t.SetParent(frame, false);
        t.anchorMin = like.anchorMin; t.anchorMax = like.anchorMax; t.pivot = like.pivot; t.anchoredPosition = like.anchoredPosition; t.sizeDelta = like.sizeDelta;
        return t;
    }

    // As the game made its own: from the original, not from the one in use with its buttons on it.
    public static InputReminderBanner NewBanner(InputReminderBanner from, Transform on) {
        foreach (var x in Resources.FindObjectsOfTypeAll<InputReminderBanner>()) if (!x.gameObject.scene.IsValid()) { from = x; break; }
        var b = UnityEngine.Object.Instantiate(from.gameObject, on).GetComponent<InputReminderBanner>();
        foreach (var x in new[] { b.UpperInputContextsCollection, b.LowerInputContextsCollection }) if (x != null) x.Cast<StunShared.UI.IInitializeableUI>().InitializeUI();
        b.Cast<StunShared.UI.IInitializeableUI>().InitializeUI();
        return b;
    }

    // ---- the guest's turn ----

    private static EntityQuery menus;
    private static World menusOf;
    // Everything that is a menu, or asks for one.
    private static EntityQuery Menus(EntityManager em) {
        if (menusOf == Session.World) return menus;
        menusOf = Session.World;
        var types = new List<ComponentType>();
        for (int i = 1, n1 = TypeManager.GetTypeCount(); i < n1; i++) {
            Il2CppSystem.Type type;
            unsafe { type = TypeManager.GetType(TypeManager.GetTypeInfoPointer()[i].TypeIndex); }
            if (type == null) continue;
            string n = type.FullName ?? "";
            if (n.StartsWith("ProjectM.UI.") && !n.EndsWith(".GoToHUDMenu") && (n.EndsWith("Menu") || n.EndsWith("OpenMenuEvent")) || n.EndsWith(".OpenMenuEvent") || n.Contains("HideInteractHUD") || n.EndsWith(".BuildModeState")) types.Add(new ComponentType(type));
        }
        Plugin.Logger.LogInfo("kinds of menus: " + string.Join(" ", types.Select(t => t.ToString())));
        var b = new EntityQueryBuilder(Allocator.Temp);
        foreach (var t in types) b.AddAny(t);
        return menus = em.CreateEntityQuery(ref b);
    }

    /// While somebody else has the game's own menus or builds, player 1's buttons must not find that: no wheel opens over a menu.
    public static void Veil(EntityManager em, bool on) {
        if (on) {
            if (veiled.Count > 0) return;
            var q = Menus(em);
            if (q.IsEmpty) return;
            foreach (var e in q.ToEntityArray(Allocator.Temp)) veiled.Add(e);
            em.AddComponent(q, Ecs.Type<Disabled>());
        } else {
            foreach (var e in veiled) if (em.Exists(e)) em.RemoveComponent(e, Ecs.Type<Disabled>());
            veiled.Clear();
        }
    }
    private static readonly List<Entity> veiled = new();

    private readonly List<Entity> away = new();
    private readonly List<RectTransform> ownPlaces = new();
    private UICanvasBase ground;
    private Il2CppSystem.Collections.Generic.List<Context> ownContexts;
    private EventSystem ownSelection;
    private HUDElementType ownHidden;
    private bool lent;

    /// Within the player's turn: from here on the game's one of everything is this guest's.
    public void Lend(EntityManager em) {
        if (lent) return;
        lent = true; now = this;
        var off = Ecs.Type<Disabled>();
        away.Clear();
        var q = Menus(em);
        if (!q.IsEmpty) { foreach (var e in q.ToEntityArray(Allocator.Temp)) away.Add(e); em.AddComponent(q, off); }
        foreach (var e in mine) if (em.Exists(e)) em.RemoveComponent(e, off);
        Swap(em, otherSigns, signs, false);
        originals = world.m_SystemLookup; world.m_SystemLookup = lookup;
        ownContexts = Pads.System._InputContexts; Pads.System._InputContexts = contexts;
        ownSelection = EventSystem.current; EventSystem.current = selection;
        ownHidden = HUDElementController._HiddenElementTypes; HUDElementController._HiddenElementTypes = hidden;
        ground = Turn.Ui.UI?.CanvasBase; ownPlaces.Clear();
        if (ground != null && banner != null) { ownBanner = ground.InputReminderBanner; ground.InputReminderBanner = banner; }
        if (ground != null) for (int i = 0; i < places.Length; i++) { ownPlaces.Add(places[i].get(ground)); places[i].set(ground, homes[i]); }
    }
    public void TakeBack(EntityManager em) {
        if (!lent) return;
        lent = false; now = null;
        if (ground != null && banner != null) ground.InputReminderBanner = ownBanner;
        if (ground != null) for (int i = 0; i < places.Length; i++) places[i].set(ground, ownPlaces[i]);
        hidden = HUDElementController._HiddenElementTypes; HUDElementController._HiddenElementTypes = ownHidden;
        if (ownSelection != null) EventSystem.current = ownSelection;
        Pads.System._InputContexts = ownContexts;
        world.m_SystemLookup = originals;
        var off = Ecs.Type<Disabled>();
        var q = Menus(em);
        mine.Clear();
        if (!q.IsEmpty) { foreach (var e in q.ToEntityArray(Allocator.Temp)) mine.Add(e); em.AddComponent(q, off); }
        foreach (var e in away) if (em.Exists(e)) em.RemoveComponent(e, off);
        Swap(em, signs, otherSigns, true);
    }

    public void Unlist(List<IInputContext> who) {
        var own = Pads.System._InputContexts; Pads.System._InputContexts = contexts;
        try { foreach (var i in who) if (Pads.System.IsContextRegistered(i)) Pads.System.RemoveInputContext(i); } finally { Pads.System._InputContexts = own; }
    }

    // ---- frame by frame ----

    private static readonly ButtonInputAction[] openers = { ButtonInputAction.CharacterMenu, ButtonInputAction.MapMenu, ButtonInputAction.VBloodMenu, ButtonInputAction.ClanMenu,
        ButtonInputAction.SpellBookMenu, ButtonInputAction.EmotesMenu, ButtonInputAction.VampirePowersMenu };
    public bool Active => IsOpen || OptionsOf == player || Time.frameCount < until || popups.AnyPopupOpened;
    public void Wake() => until = Math.Max(until, Time.frameCount + 15);
    private bool open;

    /// Opens or closes something for its player, in their turn.
    public void Do(Action act) { Wake(); Turn.Take(player, Hud.Of(player)?.Components, act); }
    /// The system of a kind that fills somebody's menus.
    public static T MapperOf<T>(Player p) where T : ComponentSystemBase {
        if (p.Slot == 0) return Session.World.GetExistingSystemManaged<T>();
        if (Of(p) is { } s) foreach (var m in s.made) if (m.TryCast<T>() is { } t) return t;
        return null;
    }
    /// What somebody has open, in their own menus.
    public static HUDMenuType TypeOf(Player p) => p == null ? HUDMenuType.None : p.Slot == 0 ? global::SplitScreen.Client.Menus.Type : Of(p)?.Type ?? HUDMenuType.None;
    /// Whose menu a system fills; null for the game's own.
    public static Player OwnerOf(ComponentSystemBase system) { foreach (var s in all) foreach (var m in s.made) if (m.Pointer == system.Pointer) return s.player; return null; }

    public static void Tick() {
        foreach (var p in Session.Players) if (p != null && p.Slot > 0 && p.Controls != null && p.HasPosition && Of(p) == null && Turn.Ui.UI?.CanvasBase is { } c) new MenuSet(p, c);
        foreach (var s in all) if (Hud.Of(s.player) is { } h && h != s.joined) s.Join(h);
        if (Session.InGame) Plugin.Try("uses", global::SplitScreen.Client.Menus.WakeUsers);
        foreach (var s in all) Plugin.Try("menu set", s.Step);
        Plugin.Try("popups of player 1", PlaceFirst);
        Plugin.Try("options", PlaceOptions);
    }
    private void Step() {
        if (player.Controls == null || !player.HasPosition) return;
        // The line with the buttons goes away in the moment after a menu has closed.
        if (IsOpen || popups.AnyPopupOpened) open = true; else if (open) { open = false; until = Time.frameCount + 90; }
        if (global::SplitScreen.Client.Menus.Owner != player && !player.Dead && !player.Down && !Panel.IsOpen(player) && player.Controls.Down.Overlaps(openers)) Wake();
        if (selection.sendNavigationEvents != (OptionsOf == player)) selection.sendNavigationEvents = OptionsOf == player; // the only page that is walked through with Unity's own means
        if (!Active) { Hud.PlaceOwn(this, player); return; } // the line with the buttons of their wheel is in it as well
        // What opens and closes them runs at the start of a frame.
        Turn.Take(player, Hud.Of(player)?.Components, () => Events.Catch(player, opener.Update));
        Hud.PlaceOwn(this, player);
        PlacePopups(Hud.AreaOf(player));
    }
    /// With the game's own UI systems, after player 1's.
    public static void Update() { foreach (var s in all) if (s.Active && s.player.HasPosition) Plugin.Try("menus of player " + (s.player.Slot + 1), s.Fill); }
    private void Fill() {
        Turn.Take(player, Hud.Of(player)?.Components, () => {
            Pads.ShowButtons(true);
            SwapState();
            try {
                HUDElementController.Clear();
                Events.Catch(player, () => { Plugin.Try("popups", popups.Update); foreach (var s in screens) Plugin.Try(s.GetIl2CppType().Name, s.Update); foreach (var s in listeners) Plugin.Try(s.GetIl2CppType().Name, s.Update); if (walker != null && OptionsOf == player) Plugin.Try("walker", walker.Update); });
                hiding = HUDElementController.HiddenElementTypes;
            } finally { SwapState(); Pads.ShowButtons(false); }
        });
        Hud.Of(player)?.Hide(hiding);
    }
    private HUDElementType hiding;

    // ---- buttons ----

    private const int Room = 256;
    private static readonly string[] listFields = { "_InputsUp", "_InputsDown", "_InputsPressed" };
    private IntPtr[] lists;
    private static readonly uint StateSize = Size();
    private static uint Size() { uint align = 0; return (uint)IL2CPP.il2cpp_class_value_size(Il2CppClassPointerStore<InputState>.NativeClassPtr, ref align); }
    private readonly IntPtr state = Marshal.AllocHGlobal((int)StateSize);
    private static IntPtr Field(InputActionSystem s, string name) => s.Pointer + (int)IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(Il2CppClassPointerStore<InputActionSystem>.NativeClassPtr, name));
    private readonly HashSet<ButtonInputAction> before = new();
    private readonly Il2CppSystem.Collections.Generic.HashSet<ButtonInputAction> active = new();

    private unsafe void SwapState() {
        if (lists == null) return;
        byte* a = (byte*)Field(Pads.System, "<TopMostInputState>k__BackingField"), b = (byte*)state;
        for (int i = 0; i < StateSize; i++) (a[i], b[i]) = (b[i], a[i]);
    }
    /// The game's input step once more for each guest with a menu: their buttons, and only those who listen for them.
    public static void Listen(InputActionSystem s) { foreach (var m in all) if (m.player.Controls != null) { if (m.Active) m.Pass(s); else { m.before.Clear(); m.before.UnionWith(m.player.Controls.Held); } } }
    private unsafe void Pass(InputActionSystem s) {
        var fields = listFields.Select(n => Field(s, n)).ToArray();
        if (lists == null) {
            lists = new IntPtr[3];
            for (int i = 0; i < 3; i++) {
                lists[i] = Marshal.AllocHGlobal(64);
                System.Buffer.MemoryCopy((void*)*(IntPtr*)fields[i], (void*)lists[i], 64, 24);
                *(IntPtr*)lists[i] = Marshal.AllocHGlobal(Room * 4);
                *(int*)(lists[i] + 8) = 0; *(int*)(lists[i] + 12) = Room;
            }
            for (int i = 0; i < StateSize; i++) ((byte*)state)[i] = 0;
        }
        player.Controls.Read();
        var held = Panel.IsOpen(player) || player.Pad != null && player.Pad.selectButton.isPressed && player.Pad.startButton.isPressed ? new HashSet<ButtonInputAction>() : player.Controls.Held;
        var (begun, ended, later) = (new Il2CppSystem.Collections.Generic.HashSet<ButtonInputAction>(), new Il2CppSystem.Collections.Generic.HashSet<ButtonInputAction>(), new Il2CppSystem.Collections.Generic.HashSet<ButtonInputAction>());
        active.Clear(); foreach (var b in before) active.Add(b);
        foreach (var b in held) if (!before.Contains(b) && b != ButtonInputAction.BuildMenu) begun.Add(b);
        foreach (var b in before) if (!held.Contains(b)) ended.Add(b);
        before.Clear(); before.UnionWith(held);
        var (oActive, oBegun, oEnded, oLater) = (s._ActiveInputActions, s._PerformedInputActions, s._CancelledInputActions, s._CancelledNextFrameInputActions);
        var (oAnalog, oValues, oType, oTrue) = (s._AnalogInputActions, s._AnalogValues, s._ControllerType, s._TrueControllerType);
        var (oBlocked, oUnblocked, oChanged, oTouched) = (s._ControllerTypeSwitchingBlocked, s._ControllerTypeSwitchingUnblockedSinceLastUpdate, s.OnChangeTrueControllerType, InputActionSystem._WasGamepadButtonPressedThisFrame);
        var own = stackalloc IntPtr[3];
        Passing = true;
        SwapState();
        try {
            for (int i = 0; i < 3; i++) { own[i] = *(IntPtr*)fields[i]; *(IntPtr*)fields[i] = lists[i]; }
            s._ActiveInputActions = active; s._PerformedInputActions = begun; s._CancelledInputActions = ended; s._CancelledNextFrameInputActions = later;
            s._AnalogInputActions = player.Controls.Analog;
            s._AnalogValues = new Il2CppStructArray<float>(oValues.Length);
            s._ControllerType = s._TrueControllerType = ControllerType.Gamepad;
            s._ControllerTypeSwitchingBlocked = true; s.OnChangeTrueControllerType = null;
            Turn.Take(player, Hud.Of(player)?.Components, () => Events.Catch(player, s.OnUpdate));
        } finally {
            SwapState();
            Passing = false;
            for (int i = 0; i < 3; i++) *(IntPtr*)fields[i] = own[i];
            s._ActiveInputActions = oActive; s._PerformedInputActions = oBegun; s._CancelledInputActions = oEnded; s._CancelledNextFrameInputActions = oLater;
            s._AnalogInputActions = oAnalog; s._AnalogValues = oValues; s._ControllerType = oType; s._TrueControllerType = oTrue;
            s._ControllerTypeSwitchingBlocked = oBlocked; s._ControllerTypeSwitchingUnblockedSinceLastUpdate = oUnblocked; s.OnChangeTrueControllerType = oChanged;
            InputActionSystem._WasGamepadButtonPressedThisFrame = oTouched;
        }
    }
    public static bool Passing;

    // ---- the end ----

    public static void Forget(Player p) {
        var s = Of(p);
        if (s == null) return;
        if (OptionsOf == p) Plugin.Try("options", () => page.OnClick_BackButton());
        all.Remove(s);
        if (s.world != null && s.world.IsCreated) {
            var em = s.world.EntityManager;
            foreach (var x in s.made) Plugin.Try("menu system", () => s.world.DestroySystemManaged(x));
            Plugin.Try("popups", () => { foreach (var c in s.Popups) if (c != null) UnityEngine.Object.Destroy(c.gameObject); if (s.walker != null) s.popups.World.DestroySystemManaged(s.walker); s.popups.World.DestroySystemManaged(s.popups); });
            foreach (var e in s.mine.Concat(s.created).Concat(s.signs)) if (em.Exists(e)) em.DestroyEntity(e);
        }
        if (s.canvas != null) UnityEngine.Object.Destroy(s.canvas);
        if (s.selection != null) UnityEngine.Object.Destroy(s.selection.gameObject);
    }
    public static void Patch(HarmonyLib.Harmony h) {
        h.Patch(HarmonyLib.AccessTools.Method(typeof(PopupHelper), nameof(PopupHelper.GetGenericPopupSystem)), postfix: new HarmonyLib.HarmonyMethod(typeof(MenuSet), nameof(OwnPopups)));
        // These look for it when Unity starts them, which is outside of anybody's turn.
        foreach (var t in new[] { typeof(EscapeMenuView), typeof(OptionsMenu), typeof(OptionsMenu_Base), typeof(OptionsPanel_Graphics), typeof(RebindingMenu) })
            foreach (string name in new[] { "Start", "OnDestroy", "Update" })
                // Not OptionsMenu_Base.OnDestroy: the compiler has put it together with that of a system, which would come here as well and end the game.
                if ((name == "Start" || t == typeof(OptionsMenu) || name == "OnDestroy" && t == typeof(RebindingMenu)) && HarmonyLib.AccessTools.DeclaredMethod(t, name) is { } m)
                    h.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(MenuSet), nameof(BeforeStart)), finalizer: new HarmonyLib.HarmonyMethod(typeof(MenuSet), nameof(AfterStart)));
        h.Patch(HarmonyLib.AccessTools.Method(typeof(EscapeMenuView), nameof(EscapeMenuView.OnButtonClick_Options)), prefix: new HarmonyLib.HarmonyMethod(typeof(MenuSet), nameof(BeforeOptions)));
    }
    private static void BeforeStart(MonoBehaviour __instance, out (MenuSet now, Il2CppSystem.Collections.Generic.List<Context> contexts, EventSystem selection) __state) {
        __state = (now, null, null);
        now = Around(__instance) ?? now;
        if (__instance.TryCast<EscapeMenuView>() != null) return;
        if (__instance.TryCast<OptionsMenu>() is { } o) page = o;
        if (asked is not { } s) return;
        // It goes a few frames after it was closed. When its player has left by then, it still has to be taken off their list: the game doesn't look whether it is on it.
        __state.contexts = Pads.System._InputContexts; Pads.System._InputContexts = s.contexts;
        if (!all.Contains(s)) return;
        now = s; __state.selection = EventSystem.current; EventSystem.current = s.selection;
    }
    private static void AfterStart((MenuSet now, Il2CppSystem.Collections.Generic.List<Context> contexts, EventSystem selection) __state) {
        now = __state.now;
        if (__state.contexts != null) Pads.System._InputContexts = __state.contexts;
        if (__state.selection != null) EventSystem.current = __state.selection;
    }

    // The page with the options is the main menu's, so it isn't in anybody's menus. It listens to whoever asked for it, and is in their part of the screen.
    private static MenuSet asked;
    private static OptionsMenu page;
    private static void BeforeOptions() => asked = now;
    public static Player OptionsOf => page == null || !Session.InGame ? null : asked != null && all.Contains(asked) ? asked.player : Session.Players[0];
    private static void PlaceOptions() {
        if (page == null || page.transform.parent == null) return;
        var of = OptionsOf;
        Fit(page.transform.parent, of != null && Session.Count > 1 ? Hud.AreaOf(of) : new Rect(0, 0, 1, 1));
    }
    /// Whose menus something on the screen belongs to; null for player 1's.
    public static MenuSet Around(Component c) { var root = c.transform.root; foreach (var s in all) if (s.canvas != null && s.canvas.transform.root.Pointer == root.Pointer) return s; return null; }
    public static void Install() { asked = null; page = null; all.Clear(); veiled.Clear(); menusOf = null; }
}
