using ProjectM;
using ProjectM.Sequencer;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace SplitScreen.Client;

/// The colours at the edge of the screen when a player is hurt, down or short of blood. The game's are for player 1 and would
/// fill every view, so they go on a layer that only player 1's camera sees, and each guest gets the same ones on a layer of their own.
public static class Effects {
    private const int First = 28; // layers without a name in the game
    private static readonly string[] names = { "LowHealthEffect Settings", "Wounded Settings", "LowBloodEffect Settings" };
    private static readonly Volume[,] volumes = new Volume[4, 3];
    private static readonly VolumeProfile[] profiles = new VolumeProfile[3];
    private static FullscreenEffectSystem system;
    private static float next;
    private static VolumeProfile moon;

    public static void Install(Unity.Entities.World w) { system = w.GetExistingSystemManaged<FullscreenEffectSystem>(); next = 0; }

    public static void See(Camera camera, int slot) {
        var data = camera.GetComponent<HDAdditionalCameraData>();
        if (data == null) return;
        data.volumeLayerMask = MaskOf(data.volumeLayerMask, slot);
    }
    public static int MaskOf(int mask, int slot) {
        for (int i = 0; i < 4; i++) mask &= ~(1 << (First + i));
        return mask | 1 << (First + slot);
    }

    public static void Tick() {
        if (Time.unscaledTime > next && system != null) {
            next = Time.unscaledTime + 1;
            if (Views.Main != null) See(Views.Main, 0);
            for (int i = 0; i < 3; i++) if (profiles[i] == null) foreach (var v in Resources.FindObjectsOfTypeAll<VolumeProfile>()) if (v.name == names[i]) profiles[i] = v;
        }
        // The blood moon is everybody's. The game uses these volumes for one effect after another.
        if (system != null) foreach (var v in system._Volumes) {
            if (v == null) continue;
            var profile = v.sharedProfile;
            if (moon == null && profile != null && profile.name.StartsWith("BloodMoon")) moon = profile;
            int layer = moon != null && profile == moon ? 0 : First;
            if (v.gameObject.layer != layer) v.gameObject.layer = layer;
        }
        var em = Session.World.EntityManager;
        for (int slot = 1; slot < 4; slot++) {
            var p = Session.Players[slot];
            bool here = p != null && p.HasPosition && p.State == State.Playing;
            float part = 1, low = 0.3f; bool thirsty = false;
            if (here && em.HasComponent<Health>(p.Character)) { var h = em.GetComponentData<Health>(p.Character); part = h.Value / Mathf.Max(1, h.MaxHealth._Value); }
            if (here && em.HasComponent<HealthConstants>(p.Character)) low = em.GetComponentData<HealthConstants>(p.Character).LowHealthFactor;
            if (here && em.HasComponent<Blood>(p.Character)) { var b = em.GetComponentData<Blood>(p.Character); thirsty = b.Value <= b.MaxBlood._Value * b.LowBloodSequenceStartFactor; }
            Show(slot, 0, here && !p.Dead && part < low ? 0.9f : 0);
            Show(slot, 1, here && p.Down ? 1 : 0);
            Show(slot, 2, here && !p.Dead && thirsty ? 1 : 0);
        }
    }

    private static void Show(int slot, int what, float weight) {
        var v = volumes[slot, what];
        if (v == null) {
            if (weight <= 0 || profiles[what] == null) return;
            var go = new GameObject("SplitScreenEffect" + (slot + 1)) { layer = First + slot };
            Object.DontDestroyOnLoad(go);
            v = volumes[slot, what] = go.AddComponent<Volume>();
            v.isGlobal = true; v.priority = 10 + what; v.weight = 0; v.sharedProfile = profiles[what];
        }
        v.weight = Mathf.MoveTowards(v.weight, weight, Time.unscaledDeltaTime * 3);
        v.enabled = v.weight > 0;
    }
}
