using System;
using System.Collections.Generic;
using HarmonyLib;
using ProjectM;
using ProjectM.Presentation;
using Unity.Collections;
using Unity.Entities;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplitScreen.Client;

/// Trees and walls between the camera and a character become see-through. The game prepares a small volume texture for this, in the
/// space of its camera. Every other view gets its own, made by another copy of the game's system.
public static class Fade {
    private class Maker { public FadeOutObstaclesUploadDataSystem System; public Matrix4x4 View, Projection; }
    private const int Most = 16;
    private static readonly Dictionary<Player, Maker> makers = new();
    private static EntityQuery data, characters;
    private static bool second;
    private static Matrix4x4 view, projection;
    private static RenderTexture texture;

    public static void Init() =>
        Plugin.Patches.Patch(AccessTools.Method(typeof(FadeOutObstaclesUploadDataSystem), "OnUpdate"), postfix: new HarmonyMethod(typeof(Fade), nameof(After)));
    public static void Install(World w) {
        makers.Clear();
        data = w.EntityManager.SystemQuery<CurrentFadingShaderDataSingleton>();
        characters = w.EntityManager.Query(Ecs.Type<FadeOutObstacles>(), Ecs.Type<Translation>());
        texture = null;
    }
    public static void Forget(Player p) {
        if (makers.Remove(p, out var m) && Session.World != null && Session.World.IsCreated) Session.World.DestroySystemManaged(m.System);
    }

    private static unsafe void After(FadeOutObstaclesUploadDataSystem __instance) {
        if (second || !Session.InGame || !__instance.World.Equals(Session.World) || Views.Shown.Count < 2 || data.IsEmpty) { if (!second) texture = null; return; }
        second = true;
        try {
            var em = Session.World.EntityManager;
            var e = data.ToEntityArray(Allocator.Temp)[0];
            var d = (byte*)em.GetComponentDataRawRW(e, Ecs.Type<CurrentFadingShaderDataSingleton>().TypeIndex);
            // A list of points (pointer, length), how many of them count, where the camera is, then four matrices: view, projection, and back.
            var points = *(Vector4**)d;
            int* count = (int*)(d + 16);
            var at = (Vector3*)(d + 20);
            var matrices = (Matrix4x4*)(d + 32);
            texture = __instance._SDFRenderTexture; view = matrices[0]; projection = matrices[1];
            var (oldCount, oldAt) = (*count, *at);
            var oldMatrices = new Matrix4x4[4]; var oldPoints = new Vector4[Most];
            for (int i = 0; i < 4; i++) oldMatrices[i] = matrices[i];
            for (int i = 0; i < Most; i++) oldPoints[i] = points[i];
            var all = characters.ToEntityArray(Allocator.Temp);
            var places = characters.ToComponentDataArray<Translation>(Allocator.Temp);
            foreach (var v in Views.Shown) {
                var p = v.Owner;
                if (p.Slot == 0 || v.Camera == null) continue;
                if (!makers.TryGetValue(p, out var m)) m = makers[p] = new Maker { System = Session.World.CreateSystemManaged<FadeOutObstaclesUploadDataSystem>() };
                int n = 0;
                foreach (var q in v.Watching) points[n++] = new Vector4(q.Position.x, q.Position.y + 1, q.Position.z, 1);
                for (int i = 0; i < all.Length && n < Most; i++) {
                    Vector3 here = places[i].Value;
                    if ((here - v.Middle).sqrMagnitude > 400 || !em.GetComponentData<FadeOutObstacles>(all[i]).Enabled._Value || v.Watching.Exists(q => q.Character == all[i])) continue;
                    points[n++] = new Vector4(here.x, here.y + 1, here.z, 1);
                }
                *count = n; *at = v.Camera.transform.position;
                m.View = matrices[0] = v.Camera.worldToCameraMatrix; m.Projection = matrices[1] = v.Camera.projectionMatrix;
                matrices[2] = m.View.inverse; matrices[3] = m.Projection.inverse;
                m.System.Update();
            }
            *count = oldCount; *at = oldAt;
            for (int i = 0; i < 4; i++) matrices[i] = oldMatrices[i];
            for (int i = 0; i < Most; i++) points[i] = oldPoints[i];
        } catch (Exception x) { Plugin.Logger.LogError("fade: " + x); }
        finally { second = false; }
    }

    /// What is drawn from here on is this view.
    public static void Show(View v, CommandBuffer cmd) {
        if (texture == null) return;
        Maker m = null;
        if (v.Owner.Slot > 0 && !makers.TryGetValue(v.Owner, out m)) return;
        cmd.SetGlobalTexture(FadingShaderIDs.FadingTextureID, m == null ? texture : m.System._SDFRenderTexture);
        cmd.SetGlobalMatrix(FadingShaderIDs.FadingViewMatrixID, m?.View ?? view);
        cmd.SetGlobalMatrix(FadingShaderIDs.FadingProjectionMatrixID, m?.Projection ?? projection);
    }
}
