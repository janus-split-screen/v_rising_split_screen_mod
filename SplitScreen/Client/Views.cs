using System.Collections.Generic;
using HarmonyLib;
using ProjectM;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace SplitScreen.Client;

/// One picture on the screen: player 1's is the game's own camera, the others are copies of it.
/// Players who are close together share the view of the first of them.
public class View {
    public readonly Player Owner;
    public readonly List<Player> Watching = new(); // who shares this view, the owner included
    public Camera Camera;
    public float Yaw;                              // degrees
    public int Step;                               // the game's steps of camera height
    public Vector3 Middle;                         // what it looks at: the middle of those who watch
    public float Pitch, Distance;
    public bool Shown => Camera != null && Camera.enabled;
    private bool placed;
    private Behind behind;

    public View(Player owner) { Owner = owner; }

    public void Create(Camera source) {
        var go = Object.Instantiate(source.gameObject);
        go.name = "SplitScreenCamera" + (Owner.Slot + 1);
        Object.DontDestroyOnLoad(go);
        var ears = go.GetComponent<AudioListener>();
        if (ears != null) Object.DestroyImmediate(ears);
        Camera = go.GetComponent<Camera>();
        Camera.depth = source.depth + Owner.Slot;
        placed = false;
    }

    public void Aim(Vector3 middle, float pitch, float distance, float dt) {
        float ease = 1 - Mathf.Exp(-10 * dt);
        if (!placed || (middle - Middle).sqrMagnitude > 900) { Middle = middle; behind.Settle(middle, Watching.Count); Pitch = pitch; Distance = distance; placed = true; }
        Middle = behind.Follow(Middle, middle, Watching.Count, dt);
        Pitch = Mathf.Lerp(Pitch, pitch, ease * 0.5f);
        Distance = Mathf.Lerp(Distance, distance, ease * 0.5f);
    }
    public void Apply() {
        var turn = Quaternion.Euler(Pitch, Yaw, 0);
        Camera.transform.SetPositionAndRotation(Middle - turn * Vector3.forward * Distance, turn);
    }
    public void Remove() { if (Camera != null && Owner.Slot > 0) Object.Destroy(Camera.gameObject); Camera = null; }
}

/// A camera has to go exactly with whom it looks at: if it eased after them, frames of uneven length would make them tremble on the
/// screen. Only a jump, as when somebody joins or leaves the view, is caught up with little by little.
public struct Behind {
    private Vector3 last, late;
    private int count;
    public void Settle(Vector3 at, int watching) { last = at; late = Vector3.zero; count = watching; }
    public Vector3 Follow(Vector3 now, Vector3 to, int watching, float dt) {
        if (watching != count || (to - last).magnitude > 0.3f + 40 * dt) late = now - to;
        count = watching; last = to;
        late *= Mathf.Exp(-8 * dt);
        if (late.sqrMagnitude < 1e-6f) late = Vector3.zero;
        return to + late;
    }
}

public static class Views {
    private const float LookAtHeight = 1.24f;
    // How far apart two players may be in a shared view, to the side and in depth, before it splits, and how near they must
    // come before it joins again.
    // The camera backs away as they part, so that this much still fits. In half the width of the screen it is less.
    private static readonly Vector2 split = new(36, 21), join = new(30, 17), splitNarrow = new(22, 15), joinNarrow = new(17, 11);
    private const float Farthest = 36;
    private static readonly (float pitch, float distance)[] steps = { (48, 14), (52, 17), (56, 20) };

    public static readonly List<View> Shown = new();
    public static Camera Main;

    public static void Init() {
        Plugin.Patches.Patch(AccessTools.Method(typeof(HybridCameraSystem), "OnUpdate"), postfix: new HarmonyMethod(typeof(Views), nameof(AfterGameCamera)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(HDRenderPipeline), "UpdateShaderVariablesGlobalCB"), prefix: new HarmonyMethod(typeof(Views), nameof(BeforeView)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(CharacterCreationCamera), "Update"), prefix: new HarmonyMethod(typeof(Views), nameof(ToMirror)));
        foreach (var name in new[] { "OnStartRunning", "OnUpdate" })
            Plugin.Patches.Patch(AccessTools.Method(typeof(ProjectM.UI.CharacterCreationMenuMapper), name), prefix: new HarmonyMethod(typeof(Views), nameof(BeforeScene)), postfix: new HarmonyMethod(typeof(Views), nameof(AfterScene)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(ProjectM.UI.CharacterCreationMenuMapper), "ToggleLight"), prefix: new HarmonyMethod(typeof(Views), nameof(KeepSun)));
    }

    public static void Tick() {
        if (Main == null) foreach (var c in Camera.allCameras) if (c.name == "CameraParent") Main = c;
        if (Main == null) return;
        foreach (var p in Session.Players) if (p != null) {
            p.View ??= new View(p);
            if (p.Slot == 0) p.View.Camera = Main;
        }
        Group();
        int widest = 0;
        for (int i = 1; i < Shown.Count; i++) if (Shown[i].Watching.Count > Shown[widest].Watching.Count) widest = i;
        for (int i = 0; i < Shown.Count; i++) {
            var v = Shown[i];
            if (v.Camera == null) { v.Create(Main); Effects.See(v.Camera, v.Owner.Slot); v.Yaw = MainYaw; v.Step = 0; }
            // Of three, the one with the most players has the upper half for itself.
            var rect = Shown.Count != 3 ? Place(i, Shown.Count) : i == widest ? new Rect(0, 0.5f, 1, 0.5f) : new Rect(i - (i > widest ? 1 : 0) == 0 ? 0 : 0.5f, 0, 0.5f, 0.5f);
            if (v.Camera.rect != rect) v.Camera.rect = rect;
            if (!v.Camera.enabled) v.Camera.enabled = true;
        }
        foreach (var p in Session.Players) if (p != null && p.Slot > 0 && p.View.Camera != null && !Shown.Contains(p.View) && p.View.Camera.enabled) p.View.Camera.enabled = false;
        Turn();
    }

    /// The view that a player looks at.
    public static View Of(Player p) {
        foreach (var v in Shown) if (v.Watching.Contains(p)) return v;
        return null;
    }

    private static void Group() {
        var before = new Dictionary<Player, View>();
        foreach (var v in Shown) foreach (var p in v.Watching) before[p] = v;
        Shown.Clear();
        foreach (var p in Session.Players) {
            if (p == null || !p.HasPosition) continue;
            View into = null;
            if (Options.Merge) foreach (var v in Shown) {
                if (Menus.IsOpen && (p == Menus.Viewer || v.Watching.Contains(Menus.Viewer))) continue; // a menu would cover the others
                if (Alone(p) || v.Watching.Exists(Alone)) continue;
                bool together = before.TryGetValue(p, out var b) && b == v;
                bool narrow = Session.Count > 2;
                if (Fits(v, p, together ? narrow ? splitNarrow : split : narrow ? joinNarrow : join)) { into = v; break; }
            }
            if (into == null) {
                into = p.View;
                // Whoever leaves a shared view goes on with the same turn and height.
                if (before.TryGetValue(p, out var old) && old != into) { into.Yaw = old.Owner.Slot == 0 ? MainYaw : old.Yaw; into.Step = old.Step; }
                into.Watching.Clear();
                Shown.Add(into);
            }
            into.Watching.Add(p);
        }
    }
    /// What fills their part of the screen: menus, the screen of the dead, and the dark while they go through a gate.
    private static bool Alone(Player p) => p.Dead || Blackout.Of(p) > 0 || Panel.IsOpen(p) || MenuSet.Open(p) || MenuSet.OptionsOf == p;
    private static bool Fits(View v, Player p, Vector2 room) {
        var turn = quaternion.RotateY(-math.radians(v.Owner.Slot == 0 ? MainYaw : v.Yaw));
        foreach (var q in v.Watching) {
            var d = math.abs(math.mul(turn, p.Position - q.Position));
            if (d.x > room.x || d.z > room.y || d.y > 8) return false;
        }
        return true;
    }

    public static float MainYaw => Main == null ? 0 : mainLooks ? mainYaw : Main.transform.eulerAngles.y;

    // The right stick turns the camera while the game's camera button is held, as it does for player 1.
    private static void Turn() {
        foreach (var p in Session.Players) {
            if (p?.Controls == null) continue;
            var v = Of(p);
            if (v == null) continue;
            var c = p.Controls;
            if (c.Held.Contains(ButtonInputAction.RotateCamera) && math.abs(c.Aim.x) > 0.15f) {
                float turn = c.Aim.x * math.abs(c.Aim.x) * 200 * Time.deltaTime;
                if (v.Owner.Slot == 0) TurnMain(turn); else v.Yaw += turn;
            }
            if (c.Down.Contains(ButtonInputAction.CameraStepPitchUp)) v.Step = math.min(v.Step + 1, steps.Length - 1);
            if (c.Down.Contains(ButtonInputAction.CameraStepPitchDown)) v.Step = math.max(v.Step - 1, 0);
        }
    }
    private static void TurnMain(float degrees) {
        var em = Session.World.EntityManager;
        foreach (var e in em.Query(Ecs.Type<TopdownCameraState>()).ToEntityArray(Unity.Collections.Allocator.Temp)) {
            var s = em.GetComponentData<TopdownCameraState>(e);
            s.Yaw += YawUnit * degrees;
            em.SetComponentData(e, s);
        }
    }
    private static float YawUnit => Mathf.Deg2Rad;

    /// How far apart those who share a view are: to the side, and in depth.
    private static float2 Extent(View v, float yaw, out Vector3 middle) {
        var turn = quaternion.RotateY(-math.radians(yaw));
        float3 lo = float.MaxValue, hi = float.MinValue;
        foreach (var p in v.Watching) { var at = math.mul(turn, p.Position); lo = math.min(lo, at); hi = math.max(hi, at); }
        middle = math.mul(quaternion.RotateY(math.radians(yaw)), (lo + hi) / 2);
        return (hi - lo).xz;
    }
    /// What a shared view looks at. The ground is seen at an angle and the bars cover the lower edge, so there is less room in front than
    /// behind: the middle of the picture is nearer to whoever stands in front.
    private static Vector3 MiddleOf(View v, float yaw) {
        float deep = Extent(v, yaw, out var middle).y;
        return middle + Vector3.up * LookAtHeight - Quaternion.Euler(0, yaw, 0) * Vector3.forward * (deep * 0.2f);
    }
    /// How much further than usual a shared view has to be away for everybody to be in it, with some room around them.
    private static float Spread(View v, float yaw, float usual) {
        var size = Extent(v, yaw, out _);
        float across = Mathf.Tan(mainFov * Mathf.Deg2Rad / 2) * (v.Camera != null ? v.Camera.aspect : 1.78f);
        float need = math.max((size.x / 2 + 3) / across + size.y * 0.2f, size.y * 1.22f + 3);
        return math.clamp(need, usual, math.max(usual, Farthest)) - usual;
    }
    /// Where everybody is now. The list was made at the start of the frame, and since then the game has moved them: a camera that goes by
    /// it is behind by one frame, and as frames are never equally long, whom it follows would tremble on the screen.
    private static void Refresh() {
        var em = Session.World.EntityManager;
        foreach (var p in Session.Players) if (p != null && p.HasPosition && em.Alive(p.Character)) p.Position = em.GetComponentData<Unity.Transforms.Translation>(p.Character).Value;
    }

    private static Vector3 shift;
    private static Behind behind;
    private static float back, mainPitch = 48, mainDistance = 14, mainYaw, mainFov = 40;
    private static int mainMask = 1, lookMask = 1;
    private static bool mainLooks;
    // Each character screen has a scene of its own to look at. They are made in the same place, so a guest's is moved aside.
    private static readonly HashSet<System.IntPtr> aside = new(), theirs = new();
    private static CharacterCreationCamera MirrorOf(Player p) {
        if (MenuSet.TypeOf(p) != ProjectM.UI.HUDMenuType.CharacterCreationMenu) return null;
        var scene = MenuSet.MapperOf<ProjectM.UI.CharacterCreationMenuMapper>(p)?._CustomizationBrowser;
        if (scene == null || !scene.gameObject.activeInHierarchy) return null;
        var root = scene.transform.root;
        if (p.Slot > 0 && aside.Add(scene.Pointer)) root.position += new Vector3(500 * p.Slot, 0, 0);
        return root.GetComponentInChildren<CharacterCreationCamera>();
    }
    /// Those who shared a look at their characters' coffins start with the same direction as player 1.
    public static void Align() { foreach (var p in Session.Players) if (p?.View != null && p.Slot > 0) { p.View.Yaw = mainYaw; p.View.Step = 0; } }
    /// The game sends its camera there and changes what light it sees. That is player 1's: even for a part of each frame it leaves
    /// their view, and everybody's in it, without light.
    private static bool ToMirror(CharacterCreationCamera __instance) {
        if (!Session.InGame) { theirs.Add(__instance.Pointer); return true; }
        // The first one was there before the world: it has already taken the camera, and knows what it was like.
        if (theirs.Remove(__instance.Pointer)) { mainMask = __instance._OriginalLayerMask; if (Main != null) Main.GetComponent<HDAdditionalCameraData>().volumeLayerMask = mainMask; }
        else __instance._OriginalLayerMask = mainMask; // what it gives the game's camera back at the end
        if (__instance.PostProcessVolume != null) lookMask = 1 << __instance.PostProcessVolume.gameObject.layer;
        return false;
    }
    /// A character screen takes the scene that is already there. While somebody's is being made, those of the others are out of sight.
    private static void BeforeScene(ProjectM.UI.CharacterCreationMenuMapper __instance, out List<GameObject> __state) {
        __state = null;
        if (!Session.InGame || __instance._CustomizationBrowser != null) return;
        foreach (var b in Object.FindObjectsOfType<ProjectM.CustomizationBrowser>()) { (__state ??= new()).Add(b.transform.root.gameObject); b.transform.root.gameObject.SetActive(false); }
    }
    private static void AfterScene(List<GameObject> __state) { if (__state != null) foreach (var o in __state) if (o != null) o.SetActive(true); }
    private static bool KeepSun(bool __0) => __0 || !Session.InGame; // the character screen switches it off; each view has its own strength of it anyway
    /// The game has just put its camera at player 1; a shared view looks at the middle of those who share it instead.
    private static void AfterGameCamera() {
        if (!Session.InGame || Main == null || Shown.Count == 0) return;
        Refresh();
        float dt = Time.deltaTime, ease = 1 - Mathf.Exp(-8 * dt);
        // Making a character: the model and its scene are far outside the world, and only the camera of that player goes there.
        var mainData = Main.GetComponent<HDAdditionalCameraData>();
        if (mainLooks) { mainLooks = false; mainData.volumeLayerMask = mainMask; Main.fieldOfView = mainFov; }
        if (!Beginning.Early) mainMask = mainData.volumeLayerMask.value;
        mainFov = Main.fieldOfView;
        foreach (var v in Shown) {
            CharacterCreationCamera mirror = null;
            foreach (var p in v.Watching) mirror ??= MirrorOf(p);
            if (mirror != null && v.Camera != null) {
                v.Camera.transform.SetPositionAndRotation(mirror.transform.position, mirror.transform.rotation);
                // As wide as on the whole screen, so the model stands where the menu leaves room for it.
                v.Camera.fieldOfView = Mathf.Atan(Mathf.Tan(mainFov * Mathf.Deg2Rad / 2) * (Screen.width / (float)Screen.height) / Mathf.Max(0.1f, v.Camera.aspect)) * 2 * Mathf.Rad2Deg;
                var seen = v.Camera.GetComponent<HDAdditionalCameraData>();
                if (seen.volumeLayerMask.value != lookMask) seen.volumeLayerMask = lookMask;
                if (v.Owner.Slot == 0) { mainLooks = true; Bars.Moved(); }
                continue;
            }
            if (v.Camera != null && v.Owner.Slot > 0) {
                if (!Mathf.Approximately(v.Camera.fieldOfView, mainFov)) v.Camera.fieldOfView = mainFov;
                var data = v.Camera.GetComponent<HDAdditionalCameraData>();
                int mask = Effects.MaskOf(mainMask, v.Owner.Slot);
                if (data.volumeLayerMask.value != mask) data.volumeLayerMask = mask;
            }
            if (v.Owner.Slot == 0) {
                var own = (Vector3)v.Owner.Position + Vector3.up * LookAtHeight;
                bool shared = v.Watching.Count > 1;
                var t = Main.transform;
                shift = behind.Follow(shift, shared ? MiddleOf(v, t.eulerAngles.y) - own : Vector3.zero, v.Watching.Count, dt);
                v.Middle = own + shift; v.Yaw = mainYaw = t.eulerAngles.y; v.Pitch = t.eulerAngles.x;
                mainPitch = v.Pitch; mainDistance = Vector3.Distance(t.position, own);
                back = Mathf.Lerp(back, shared ? Spread(v, mainYaw, mainDistance) : 0, ease);
                if (shift.sqrMagnitude > 1e-4f || back > 0.01f) { t.position += shift - t.forward * back; Bars.Moved(); }
                if (Mirror.Pose(v.Owner, Main.aspect, mainFov, out var from, out var turned)) { t.SetPositionAndRotation(from, turned); Bars.Moved(); }
                continue;
            }
            if (v.Camera == null) continue;
            // The lowest step is whatever height the game's camera has for player 1.
            var (pitch, distance) = v.Step == 0 ? (mainPitch, mainDistance) : steps[v.Step];
            v.Aim(MiddleOf(v, v.Yaw), pitch, distance + (v.Watching.Count > 1 ? Spread(v, v.Yaw, distance) : 0), dt);
            v.Apply();
            if (Mirror.Pose(v.Owner, v.Camera.aspect, mainFov, out var close, out var turn)) v.Camera.transform.SetPositionAndRotation(close, turn);
        }
    }

    private static readonly int losPosition = Shader.PropertyToID("g_LoSTexturePlayerPosition"), losOn = Shader.PropertyToID("g_LoSTextureOn");
    /// The light and the darkness around a player are drawn around the one whose view it is.
    private static void BeforeView(HDCamera hdCamera, CommandBuffer cmd) {
        Moods.Show(hdCamera);
        if (Shown.Count < 2) return;
        foreach (var v in Shown) {
            if (v.Camera == null || v.Camera.Pointer != hdCamera.camera.Pointer) continue;
            var at = v.Watching.Count > 1 ? v.Middle : (Vector3)v.Owner.Position;
            cmd.SetGlobalVector(losPosition, new Vector4(at.x, v.Owner.Position.y + 2, at.z, 0));
            cmd.SetGlobalFloat(losOn, v.Owner.Slot == 0 ? 1 : 0);
            Fade.Show(v, cmd);
            return;
        }
    }

    public static Rect Place(int i, int n) => n switch {
        1 => new Rect(0, 0, 1, 1),
        2 => Options.Stacked ? new Rect(0, i == 0 ? 0.5f : 0, 1, 0.5f) : new Rect(i * 0.5f, 0, 0.5f, 1),
        _ => new Rect(i % 2 * 0.5f, i < 2 ? 0.5f : 0, 0.5f, 0.5f),
    };
}
