using System;
using System.Collections.Generic;
using ProjectM;
using ProjectM.Network;
using ProjectM.Shared;
using ProjectM.UI;
using Stunlock.Core;
using Stunlock.Localization;
using TMPro;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;
using NetworkId = ProjectM.Network.NetworkId;

namespace SplitScreen.Client;

/// Somebody's things, what they can make by hand, and the chest or workbench they use: the simple menu, which everybody can have open at
/// the same time. Guests get it instead of the game's own when the players chose so, and anybody gets it while another has the game's.
public class Bag {
    private static readonly Dictionary<Player, Bag> open = new();
    private static readonly HashSet<Entity> taken = new(); // uses of a chest that a bag was opened for
    private static EntityQuery interacting;
    public static bool IsOpen(Player p) => p != null && open.ContainsKey(p);
    public static bool Took(Entity use) => taken.Contains(use);

    private enum Part { Worn, Own, Chest, Result, Craft }
    private enum Kind { Own, Chest, Work, Refine }
    private const int Columns = 9;
    private const float Cell = 58, Wide = 590, High = 640;
    private static readonly (EquipmentType type, string picture)[] worn = {
        (EquipmentType.Headgear, "EquipmentSlot_Head"), (EquipmentType.Chest, "EquipmentSlot_Chest"), (EquipmentType.Legs, "EquipmentSlot_Legs"), (EquipmentType.Footgear, "EquipmentSlot_Feet"),
        (EquipmentType.Gloves, "EquipmentSlot_Gloves"), (EquipmentType.Cloak, "EquipmentSlot_Cloak"), (EquipmentType.MagicSource, "EquipmentSlot_MagicItem"), (EquipmentType.Bag, "EquipmentSlot_Bags") };

    private class Place {
        public Part Part; public int Index; public Vector2 At;
        public Image Frame, Picture; public TextMeshProUGUI Number;
        public PrefabGUID Shown; public bool Filled;
        public PrefabGUID Recipe;
    }

    private readonly Player player;
    private readonly RectTransform frame;
    private Entity chest; private NetworkId chestId; // or a workbench, or a furnace and such
    private readonly Kind kind;
    private bool Two => kind is Kind.Chest or Kind.Refine;
    private RectTransform window, focus;
    private readonly List<Place> places = new();
    private TextMeshProUGUI about, hints;
    private bool crafting;
    private int at;
    private Place moving;
    private float nextMove, nextLook;
    private int own, held, made; // how many places they had when this was drawn

    private static EntityManager Em => Session.World.EntityManager;
    private static GameDataSystem Data => Session.World.GetExistingSystemManaged<GameDataSystem>();

    private Bag(Player p, Entity chest) {
        player = p; this.chest = chest;
        if (chest != Entity.Null) { chestId = Em.GetComponentData<NetworkId>(chest); kind = KindOf(chest); crafting = kind == Kind.Work; }
        frame = Hud.NewFrame(Look.Canvas);
        Build();
    }

    private static Kind KindOf(Entity e) => Em.HasComponent<Refinementstation>(e) ? Kind.Refine : Em.HasBuffer<WorkstationRecipesBuffer>(e) && Em.HasBuffer<QueuedWorkstationCraftAction>(e) ? Kind.Work : Kind.Chest;

    /// The game's own menus are somebody else's just now.
    private static bool Busy(Player p) => (Menus.IsOpen || Menus.Owner != null) && Menus.Viewer != p;

    /// Uses of a chest and so on that get this menu are marked as seen to, before the game opens its own for them.
    public static void Meet() {
        if (interacting.IsEmpty || !Session.InGame) return;
        var em = Em;
        foreach (var e in interacting.ToEntityArray(Allocator.Temp)) {
            if (taken.Contains(e)) continue;
            var go = em.GetComponentData<GoToHUDMenu>(e);
            var by = em.GetComponentData<EntityOwner>(e).Owner;
            foreach (var p in Session.Players) {
                if (p == null || !p.HasPosition || p.Character != by) continue;
                if (p.Slot > 0) break;
                bool busy = Busy(p);
                if (!busy) break;
                var with = em.HasComponent<SpellTarget>(e) ? em.GetComponentData<SpellTarget>(e).Target._Entity : p.Target;
                bool can = em.Alive(with) && em.HasComponent<NetworkId>(with) && go.MenuType is HUDMenuType.ContainerMenu or HUDMenuType.WorkstationMenu or HUDMenuType.RefinementstationMenu;
                if (can && KindOf(with) == Kind.Chest) can = go.MenuType == HUDMenuType.ContainerMenu && InventoryOf(with) != Entity.Null;
                if (!busy && go.MenuType != HUDMenuType.ContainerMenu) break; // chosen for its simplicity, not for want of the other
                if (!can) { if (busy) { Notices.Say((Menus.Viewer?.Title ?? "Another player") + " is in a menu. This one opens after that", p, 3); if (p.Slot == 0) { go.IsHandled = true; em.SetComponentData(e, go); taken.Add(e); } } break; }
                go.IsHandled = true; em.SetComponentData(e, go);
                taken.Add(e);
                Open(p, with);
                break;
            }
        }
    }

    public static void Install(World w) {
        foreach (var b in open.Values) if (b.frame != null) UnityEngine.Object.Destroy(b.frame.gameObject);
        open.Clear(); taken.Clear();
        interacting = w.EntityManager.Query(Ecs.Type<GoToHUDMenu>(), Ecs.Type<EntityOwner>());
    }
    private static void Open(Player p, Entity chest) {
        Close(p);
        open[p] = new Bag(p, chest);
        if (chest == Entity.Null) Events.Send(p, new CharacterMenuOpenedEvent()); // the journal counts it
        if (p.Slot == 0) Pads.Block(true);
        p.Controls?.Ignore();
    }
    public static void Close(Player p) {
        if (p == null || !open.Remove(p, out var b)) return;
        UnityEngine.Object.Destroy(b.frame.gameObject);
        if (b.chest != Entity.Null) Events.Send(p, new StopInteractingWithObjectEvent { Target = b.chestId });
        p.Controls?.Ignore();
    }

    public static void Tick() {
        var em = Em;
        foreach (var p in new List<Player>(open.Keys)) {
            var b = open[p];
            if (Session.Players[p.Slot] != p || !p.HasPosition || p.State != State.Playing || p.Down || p.Dead || Panel.IsOpen(p) ||
                b.chest != Entity.Null && (!em.Alive(b.chest) || math.distance(em.GetComponentData<Unity.Transforms.Translation>(b.chest).Value, p.Position) > 8)) Close(p);
        }
        taken.RemoveWhere(e => !em.Exists(e));
        Meet();
        foreach (var p in Session.Players) {
            if (p == null || p.Slot > 0 && (p.Controls == null || p.Pad == null)) continue;
            if (open.TryGetValue(p, out var bag)) bag.Read();
            else if (p.Slot == 0 && Busy(p) && !Panel.IsOpen(p) && Menus.Owner != p && p.HasPosition && !p.Down && !p.Dead && Asked(p)) Open(p, Entity.Null);
            if (IsOpen(p)) p.Controls?.Ignore();
        }
        foreach (var b in open.Values) {
            Hud.Place(b.frame, Hud.AreaOf(b.player), b.Two ? 2 * Wide + 40 : 1330);
            if (Time.unscaledTime < b.nextLook) continue;
            b.nextLook = Time.unscaledTime + 0.1f;
            b.Fill();
        }
    }

    private static bool Asked(Player p) {
        if (p.Slot > 0) return p.Controls.Down.Contains(ButtonInputAction.CharacterMenu);
        if (p.Pad != null && p.Pad.selectButton.isPressed) return false; // the help menu
        foreach (var kv in Pads.System._ButtonInputActions) if (kv.Value == ButtonInputAction.CharacterMenu && kv.Key.WasPressedThisFrame()) return true;
        return false;
    }

    // ---- what there is ----

    private static Entity InventoryOf(Entity owner) {
        if (!Em.Alive(owner) || !Em.HasBuffer<InventoryInstanceElement>(owner)) return Entity.Null;
        var all = Em.GetBuffer<InventoryInstanceElement>(owner);
        for (int i = 0; i < all.Length; i++) {
            var e = all[i].ExternalInventoryEntity._Entity;
            if (Em.Alive(e) && Em.HasBuffer<InventoryBuffer>(e)) return e;
        }
        return Entity.Null;
    }
    private Entity Inventory(Part part) {
        if (part == Part.Own || !Em.Alive(chest)) return InventoryOf(player.Character);
        if (kind != Kind.Refine) return InventoryOf(chest);
        var s = Em.GetComponentData<Refinementstation>(chest);
        var e = (part == Part.Result ? s.OutputInventoryEntity : s.InputInventoryEntity)._Entity;
        return Em.Alive(e) && Em.HasBuffer<InventoryBuffer>(e) ? e : InventoryOf(e);
    }
    private Entity Maker => kind == Kind.Work ? chest : player.User;
    private NetworkId IdOf(Part part) => Em.GetComponentData<NetworkId>(Inventory(part));
    private int Size(Part part) { var e = Inventory(part); return e == Entity.Null ? 0 : Em.GetBuffer<InventoryBuffer>(e).Length; }

    private (PrefabGUID item, int amount) Holds(Place p) {
        if (p.Part == Part.Worn) return (Em.GetComponentData<Equipment>(player.Character).GetEquipmentItemId(worn[p.Index].type), 1);
        if (p.Part == Part.Craft) {
            var made = Output(p.Recipe);
            return (made.Guid, made.Amount);
        }
        var e = Inventory(p.Part);
        if (e == Entity.Null) return default;
        var all = Em.GetBuffer<InventoryBuffer>(e);
        return p.Index < all.Length ? (all[p.Index].ItemType, all[p.Index].Amount) : default;
    }
    private static Entity Recipe(PrefabGUID id) => Data.RecipeHashLookupMap.TryGetValue(id, out var r) ? r.Entity : Entity.Null;
    private static RecipeOutputBuffer Output(PrefabGUID id) {
        var r = Recipe(id);
        if (r == Entity.Null || !Em.HasBuffer<RecipeOutputBuffer>(r)) return default;
        var all = Em.GetBuffer<RecipeOutputBuffer>(r);
        return all.Length > 0 ? all[0] : default;
    }
    private int Count(PrefabGUID item) {
        var e = Inventory(Part.Own); int n = 0;
        if (e == Entity.Null) return 0;
        var all = Em.GetBuffer<InventoryBuffer>(e);
        for (int i = 0; i < all.Length; i++) if (all[i].ItemType == item) n += all[i].Amount;
        return n;
    }
    private static ProgressionDependencySystem Rules => Session.World.GetExistingSystemManaged<ProgressionDependencySystem>();
    /// The same question the server asks before it makes something.
    private bool Unlocked(PrefabGUID id) {
        if (!Data.RecipeHashLookupMap.TryGetValue(id, out var r)) return false;
        var names = Session.World.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabLookupMap;
        if (ProgressionUtility.AlwaysUnlocked(ref r, Em, Rules.Dependencies, ref names)) return true;
        var e = Em.GetComponentData<ProgressionMapper>(player.User).ProgressionEntity._Entity;
        if (!Em.Alive(e)) return false;
        var all = Em.GetBuffer<UnlockedRecipeElement>(e);
        for (int i = 0; i < all.Length; i++) if (all[i].UnlockedRecipe == id) return true;
        return false;
    }
    /// Some things belong to extra content that not everybody has bought.
    private bool Owns(PrefabGUID id) =>
        Data.RecipeHashLookupMap.TryGetValue(id, out var r) && ProgressionUtility.UserOwnsRequiredContent(ref r, Em.GetComponentData<User>(player.User).UserContent, Rules.UserContentDependencies);
    /// What is missing is red; null when there is no such recipe.
    private string Needs(PrefabGUID id, out bool enough) {
        enough = true;
        var r = Recipe(id);
        if (r == Entity.Null) return null;
        var all = Em.GetBuffer<RecipeRequirementBuffer>(r); string s = "";
        for (int i = 0; i < all.Length; i++) {
            int have = Count(all[i].Guid); bool ok = have >= all[i].Amount;
            enough &= ok;
            s += (i > 0 ? "     " : "") + (ok ? "" : "<color=#d05050>") + $"{Name(all[i].Guid)} {have}/{all[i].Amount}" + (ok ? "" : "</color>");
        }
        return s;
    }
    private static ManagedItemData About(PrefabGUID item) => Data.ManagedDataRegistry.GetOrDefaultWithoutLogging<ManagedItemData>(item);
    private static string Name(PrefabGUID item) { var d = About(item); return d == null ? "?" : Localization.Get(d.Name, false); }
    private static bool Wearable(PrefabGUID item) =>
        Data.ItemHashLookupMap.TryGetValue(item, out var d) && Em.Alive(d.Entity) && Em.HasComponent<EquippableData>(d.Entity);

    // ---- what it looks like ----

    private void Build() {
        if (window != null) UnityEngine.Object.Destroy(window.gameObject);
        places.Clear(); moving = null;
        own = Size(Part.Own); held = kind != Kind.Own ? Size(Part.Chest) : 0; made = kind == Kind.Refine ? Size(Part.Result) : 0;
        window = Look.Box(frame, null, default, default, Color.clear);
        float x = Two ? -Wide / 2 - 8 : 0;
        Window(x, Two ? player.Title : kind == Kind.Work ? "Workbench" : $"{Tab("LB")}   {Title("Equipment", !crafting)}     {Title("Crafting", crafting)}   {Tab("RB")}");
        float top = High / 2 - 110;
        if (crafting) {
            var can = new List<PrefabGUID>(); // as in the game's own, only what is known
            var all = Em.GetBuffer<WorkstationRecipesBuffer>(Maker);
            for (int i = 0; i < all.Length; i++) if (Owns(all[i].RecipeGuid) && Unlocked(all[i].RecipeGuid)) can.Add(all[i].RecipeGuid);
            Grid(Part.Craft, can.Count, x, top);
            for (int i = 0; i < can.Count; i++) places[i].Recipe = can[i];
            if (kind == Kind.Work) { // what is finished stays in the bench
                float under = -High / 2 + 116 + ((held + Columns - 1) / Columns) * Cell;
                Look.Write(window, "Finished", new Vector2(x, under + 6), new Vector2(Wide - 40, 26), 18, Look.Quiet, TextAlignmentOptions.Center);
                Grid(Part.Chest, held, x, under - Cell / 2 - 10);
            }
        }
        else {
            for (int i = 0; i < worn.Length; i++) Add(Part.Worn, i, new Vector2(x + (i - (worn.Length - 1) / 2f) * Cell, top), worn[i].picture);
            Grid(Part.Own, own, x, top - Cell - 16);
        }
        if (Two) {
            Window(-x, kind == Kind.Refine ? "What goes in, and what comes out" : "Container");
            Grid(Part.Chest, held, -x, top);
            Grid(Part.Result, made, -x, top - ((held + Columns - 1) / Columns) * Cell - 40);
            if (fresh && held > 0) at = places.FindIndex(p => p.Part == Part.Chest);
            fresh = false;
        }
        focus = Look.Box(window, "ItemFrame_Hover", default, new Vector2(Cell + 8, Cell + 8), new Color(1, 0.85f, 0.5f));
        about = Look.Write(window, "", new Vector2(x, -High / 2 + 76), new Vector2(Wide - 40, 56), 19, Look.Text, TextAlignmentOptions.Center);
        hints = Look.Write(window, "", new Vector2(x, -High / 2 + 28), new Vector2(Wide - 30, 30), 17, Look.Quiet, TextAlignmentOptions.Center);
        at = Mathf.Clamp(at, 0, places.Count - 1);
        Fill();
    }
    private bool fresh = true;
    private string Sign(string button) => player.Pad != null ? Look.Sign(player.Pad, button) : button switch { "A" => "Enter", "B" => "Esc", "X" => "X", "Y" => "M", "LB" => "Q", _ => "E" };
    private string Tab(string button) => Sign(button);
    private static string Title(string text, bool chosen) => chosen ? text : $"<color=#70747c>{text}</color>";
    private void Window(float x, string title) {
        Look.Box(window, "Window_Box", new Vector2(x, 0), new Vector2(Wide, High), Color.white);
        Look.Box(window, null, new Vector2(x, 0), new Vector2(Wide - 12, High - 12), new Color(0.012f, 0.02f, 0.03f, 0.94f));
        Look.Write(window, title, new Vector2(x, High / 2 - 34), new Vector2(Wide - 40, 40), 25, Look.Head, TextAlignmentOptions.Center);
        Look.Box(window, "Divider_Big_02", new Vector2(x, High / 2 - 62), new Vector2(Wide - 60, 10), Color.white);
    }
    private void Grid(Part part, int count, float x, float top) {
        for (int i = 0; i < count; i++) Add(part, i, new Vector2(x + (i % Columns - (Columns - 1) / 2f) * Cell, top - i / Columns * Cell), null);
    }
    private void Add(Part part, int index, Vector2 where, string picture) {
        var p = new Place { Part = part, Index = index, At = where };
        p.Frame = Look.Box(window, "ItemFrame_Normal", where, new Vector2(Cell - 4, Cell - 4), Color.white).GetComponent<Image>();
        if (picture != null) Look.Box(window, picture, where, new Vector2(Cell - 18, Cell - 18), new Color(1, 1, 1, 0.35f));
        p.Picture = Look.Box(window, null, where, new Vector2(Cell - 12, Cell - 12), Color.white).GetComponent<Image>();
        p.Picture.enabled = false;
        p.Number = Look.Write(window, "", where + new Vector2(-4, -Cell / 2 + 13), new Vector2(Cell - 8, 18), 15, Color.white, TextAlignmentOptions.Right);
        places.Add(p);
    }

    private void Fill() {
        if (Size(Part.Own) != own || kind != Kind.Own && Size(Part.Chest) != held || kind == Kind.Refine && Size(Part.Result) != made) { Build(); return; }
        for (int i = 0; i < places.Count; i++) {
            var p = places[i];
            var (item, amount) = Holds(p);
            p.Filled = item.GuidHash != 0;
            if (item != p.Shown) {
                p.Shown = item;
                p.Picture.sprite = p.Filled ? About(item)?.Icon : null;
                p.Picture.enabled = p.Picture.sprite != null;
            }
            string n = amount > 1 ? amount.ToString() : "";
            if (p.Number.text != n) p.Number.text = n;
            bool enough = true;
            if (p.Part == Part.Craft) Needs(p.Recipe, out enough);
            p.Picture.color = p == moving ? new Color(1, 1, 1, 0.4f) : enough ? Color.white : new Color(0.45f, 0.45f, 0.45f, 1);
        }
        Mark();
    }

    private void Mark() {
        for (int i = 0; i < places.Count; i++) places[i].Frame.color = places[i] == moving ? new Color(0.5f, 0.8f, 1) : Color.white;
        focus.gameObject.SetActive(places.Count > 0);
        if (places.Count == 0) return;
        var p = places[at];
        focus.anchoredPosition = p.At;
        string text = p.Filled ? Name(p.Shown) : "", a = null, x = null, y = null;
        if (p.Part == Part.Craft) {
            var id = p.Recipe;
            string needs = Needs(id, out bool enough);
            text += "\n" + needs;
            var making = Making(out int waiting, out var first);
            if (waiting > 0) { text = $"Making {Name(Output(first).Guid)}{(waiting > 1 ? $" and {waiting - 1} more" : "")}: {making * 100:0}%\n" + needs; x = "Cancel"; }
            if (enough) a = "Make";
        } else if (moving != null) { a = "Put here"; text = Name(moving.Shown); }
        else if (p.Filled) {
            a = p.Part == Part.Worn ? "Take off" : p.Part is Part.Chest or Part.Result ? "Take" : Two ? "Put in" : Wearable(p.Shown) ? "Wear" : "Use";
            if (p.Part == Part.Own || p.Part == Part.Chest && Two) y = "Move";
            x = kind == Kind.Own ? "Drop" : null;
        }
        if ((Two || p.Part == Part.Chest) && moving == null) x = p.Part is Part.Chest or Part.Result ? "Take all" : "Put in what matches";
        about.text = text;
        string s = "";
        void Hint(string button, string what) { if (what != null) s += (s == "" ? "" : "    ") + Sign(button) + " " + what; }
        Hint("A", a); Hint("X", x); Hint("Y", y); Hint("B", moving != null ? "Cancel" : "Close");
        hints.text = s;
    }
    private float Making(out int waiting, out PrefabGUID first) {
        waiting = 0; first = default;
        if (!Em.HasBuffer<QueuedWorkstationCraftAction>(Maker)) return 0;
        var all = Em.GetBuffer<QueuedWorkstationCraftAction>(Maker);
        waiting = all.Length;
        if (waiting == 0) return 0;
        first = all[0].RecipeGuid;
        return Data.RecipeHashLookupMap.TryGetValue(first, out var r) && r.CraftDuration > 0 ? Mathf.Clamp01(all[0].ProgressTime / r.CraftDuration) : 0;
    }

    // ---- what the buttons do ----

    private void Read() {
        var g = player.Pad; var k = player.Slot == 0 ? UnityEngine.InputSystem.Keyboard.current : null;
        Vector2 d = default;
        if (g != null) {
            d = g.leftStick.ReadValue();
            if (g.dpad.up.isPressed) d = Vector2.up; else if (g.dpad.down.isPressed) d = Vector2.down; else if (g.dpad.left.isPressed) d = Vector2.left; else if (g.dpad.right.isPressed) d = Vector2.right;
        }
        if (k != null) { if (k.upArrowKey.isPressed || k.wKey.isPressed) d = Vector2.up; else if (k.downArrowKey.isPressed || k.sKey.isPressed) d = Vector2.down; else if (k.leftArrowKey.isPressed || k.aKey.isPressed) d = Vector2.left; else if (k.rightArrowKey.isPressed || k.dKey.isPressed) d = Vector2.right; }
        if (d.magnitude < 0.5f) nextMove = 0;
        else if (Time.unscaledTime >= nextMove) {
            nextMove = Time.unscaledTime + (nextMove == 0 ? 0.32f : 0.1f);
            Step(Mathf.Abs(d.x) > Mathf.Abs(d.y) ? new Vector2(Mathf.Sign(d.x), 0) : new Vector2(0, Mathf.Sign(d.y)));
        }
        bool a = g != null && g.buttonSouth.wasPressedThisFrame || k != null && k.enterKey.wasPressedThisFrame;
        bool b = g != null && g.buttonEast.wasPressedThisFrame || k != null && k.escapeKey.wasPressedThisFrame;
        bool x = g != null && g.buttonWest.wasPressedThisFrame || k != null && k.xKey.wasPressedThisFrame;
        bool y = g != null && g.buttonNorth.wasPressedThisFrame || k != null && k.mKey.wasPressedThisFrame;
        bool side = g != null && (g.leftShoulder.wasPressedThisFrame || g.rightShoulder.wasPressedThisFrame) || k != null && (k.qKey.wasPressedThisFrame || k.eKey.wasPressedThisFrame);
        bool shut = g != null && g.startButton.wasPressedThisFrame && !g.selectButton.isPressed || k != null && k.tabKey.wasPressedThisFrame;
        if (b && moving != null) { moving = null; Fill(); }
        else if (b || shut) Close(player);
        else if (kind == Kind.Own && side) { crafting = !crafting; at = 0; Build(); }
        else if (places.Count == 0) return;
        else if (a) { Choose(places[at]); nextLook = 0; }
        else if (x) { Other(places[at]); nextLook = 0; }
        else if (y && moving == null && places[at].Filled && (places[at].Part == Part.Own || places[at].Part == Part.Chest && Two)) { moving = places[at]; Fill(); }
    }
    /// To the nearest place that way.
    private void Step(Vector2 way) {
        int best = -1; float least = float.MaxValue;
        var from = places.Count > 0 ? places[at].At : default;
        for (int i = 0; i < places.Count; i++) {
            var d = places[i].At - from;
            float along = Vector2.Dot(d, way), aside = Mathf.Abs(way.x != 0 ? d.y : d.x);
            if (along < 1 || way.x != 0 && aside > Cell * 0.6f) continue;
            float far = along + aside * 3;
            if (far < least) { least = far; best = i; }
        }
        if (best >= 0) { at = best; Mark(); }
    }

    private int Free(Part part) {
        var all = Em.GetBuffer<InventoryBuffer>(Inventory(part));
        for (int i = part == Part.Own ? 8 : 0; i < all.Length; i++) if (all[i].ItemType.GuidHash == 0) return i; // the first eight are the action bar
        for (int i = 0; i < all.Length; i++) if (all[i].ItemType.GuidHash == 0) return i;
        return -1;
    }
    private void Choose(Place p) {
        if (moving != null) {
            if (p.Part is Part.Own or Part.Chest) {
                if (p != moving) Events.Send(player, new MoveItemBetweenInventoriesEvent { FromInventory = IdOf(moving.Part), FromSlot = moving.Index, ToInventory = IdOf(p.Part), ToSlot = p.Index });
                moving = null;
            }
            return;
        }
        if (!p.Filled) return;
        switch (p.Part) {
            case Part.Worn:
                int free = Free(Part.Own);
                if (free < 0) Notices.Say("No room for it", player, 3);
                else Events.Send(player, new UnequipItemEvent { EquipmentType = worn[p.Index].type, ToInventory = IdOf(Part.Own), ToSlotIndex = free });
                break;
            case Part.Craft:
                var id = p.Recipe;
                Needs(id, out bool enough);
                if (enough) {
                    if (kind == Kind.Work) Events.Send(player, new StartCraftItemEvent { Workstation = chestId, RecipeId = id });
                    else Events.Send(player, new StartCharacterCraftItemEvent { RecipeId = id });
                }
                break;
            case Part.Chest or Part.Result: Give(p, Part.Own); break;
            case Part.Own:
                if (Two) Give(p, Part.Chest);
                else if (Wearable(p.Shown)) Events.Send(player, new EquipItemEvent { SlotIndex = p.Index });
                else Events.Send(player, new UseItemEvent { SlotIndex = p.Index });
                break;
        }
    }
    // The server finds the place when none is named, and adds to a heap that is there already.
    private void Give(Place p, Part to) =>
        Events.Send(player, new MoveItemBetweenInventoriesEvent { FromInventory = IdOf(p.Part), FromSlot = p.Index, ToInventory = IdOf(to), ToSlot = -1 });
    private void Other(Place p) {
        if (moving != null) return;
        if (p.Part == Part.Craft) {
            Making(out int waiting, out var first);
            if (waiting > 0 && kind == Kind.Work) Events.Send(player, new StopCraftItemEvent { Workstation = chestId, RecipeGuid = first });
            else if (waiting > 0) Events.Send(player, new StopCharacterCraftItemEvent { RecipeGuid = first });
        } else if (kind != Kind.Own) {
            if (p.Part is Part.Chest or Part.Result) Events.Send(player, new MoveAllItemsBetweenInventoriesEvent { FromInventory = IdOf(p.Part), ToInventory = IdOf(Part.Own) });
            else Events.Send(player, new SmartMergeItemsBetweenInventoriesEvent { FromInventory = IdOf(Part.Own), ToInventory = IdOf(Part.Chest) });
        } else if (p.Filled && p.Part == Part.Own) Events.Send(player, new DropInventoryItemEvent { Inventory = IdOf(Part.Own), SlotIndex = p.Index });
        else if (p.Filled && p.Part == Part.Worn) Events.Send(player, new DropEquippedItemEvent { EquipmentType = worn[p.Index].type });
    }
}
