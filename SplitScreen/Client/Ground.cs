using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Unity.Collections;
using ProjectM;
using ProjectM.Terrain;
using Terrain.Systems;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace SplitScreen.Client;

/// What lies on the ground (paths, leaves, snow, grass) is only prepared for what the game's camera sees. The two systems for it run once
/// more for every place that others look at, with the camera's record lent to that place. Views that are near each other count as
/// one place, seen by a camera wide enough for them all: the grass of a piece of land can only be sorted out for one camera.
public static class Ground {
    private struct Eye { public Vector3 At; public Quaternion Turn; public float Wide, Aspect; }
    private const float Near = 60;
    private static EntityQuery cameras;
    private static bool second;
    private static readonly List<Eye> eyes = new();
    private static Eye own;
    private static byte[] ownRecord;
    private static readonly float4[] ownPlanes = new float4[6];

    public static void Init() {
        foreach (var (type, name) in new[] { (typeof(UpdateSurfaceTextureSystem), nameof(AfterSurface)), (typeof(FluffRenderingSystem), nameof(AfterGrass)) })
            Plugin.Patches.Patch(AccessTools.Method(type, "OnUpdate"), prefix: new HarmonyMethod(typeof(Ground), nameof(Before)), postfix: new HarmonyMethod(typeof(Ground), name));
    }
    public static void Install(World w) {
        cameras = w.EntityManager.Query(Ecs.Type<HybridCameraData>());
        Plugin.Try("room for grass", () => MakeRoom(w));
    }

    private static bool Needed => Session.InGame && Views.Main != null && Views.Shown.Count > 1 && !cameras.IsEmpty;

    private static void FindPlaces() {
        eyes.Clear();
        var groups = new List<List<View>>();
        foreach (var v in Views.Shown) {
            if (v.Camera == null) continue;
            var g = groups.Find(l => l.Exists(o => (o.Middle - v.Middle).sqrMagnitude < Near * Near));
            if (g == null) groups.Add(g = new());
            g.Add(v);
        }
        foreach (var g in groups) {
            var c = g[0].Camera;
            var e = new Eye { At = c.transform.position, Turn = c.transform.rotation, Wide = c.fieldOfView, Aspect = c.aspect };
            if (g.Count > 1) {
                var middle = Vector3.zero;
                foreach (var v in g) middle += v.Camera.transform.position / g.Count;
                float spread = 0;
                foreach (var v in g) spread = Mathf.Max(spread, (v.Camera.transform.position - middle).magnitude);
                e = new Eye { At = middle + Vector3.up * (spread * 0.5f + 5), Turn = Quaternion.Euler(80, 0, 0), Wide = 120, Aspect = 1.5f };
            }
            eyes.Add(e);
        }
    }

    private static unsafe void Lend(Eye e) {
        var t = Views.Main.transform;
        t.SetPositionAndRotation(e.At, e.Turn);
        Views.Main.fieldOfView = e.Wide; Views.Main.aspect = e.Aspect;
        var em = Session.World.EntityManager;
        var it = cameras.GetSingletonEntity();
        var now = new byte[ownRecord.Length];
        fixed (byte* p = now) Bars.Fill(p, Views.Main);
        em.PutBytes(it, Ecs.Type<HybridCameraData>(), now);
        var planes = em.GetBuffer<HybridCameraFrustumPlanes>(it);
        var from = GeometryUtility.CalculateFrustumPlanes(Views.Main);
        for (int i = 0; i < 6 && i < planes.Length; i++) planes[i] = new HybridCameraFrustumPlanes { Plane = new float4(from[i].normal, from[i].distance) };
    }
    private static bool lent;
    private static void Before() {
        if (second || !Needed) return;
        Plugin.Try("ground", () => {
            var t = Views.Main.transform;
            own = new Eye { At = t.position, Turn = t.rotation, Wide = Views.Main.fieldOfView };
            ownRecord = Session.World.EntityManager.Bytes(cameras.GetSingletonEntity(), Ecs.Type<HybridCameraData>());
            var planes = Session.World.EntityManager.GetBuffer<HybridCameraFrustumPlanes>(cameras.GetSingletonEntity());
            for (int i = 0; i < 6 && i < planes.Length; i++) ownPlanes[i] = planes[i].Plane;
            FindPlaces();
            lent = true;
            Lend(eyes[0]);
        });
    }
    private static void AfterSurface(UpdateSurfaceTextureSystem __instance) => After(__instance.OnUpdate);
    private static void AfterGrass(FluffRenderingSystem __instance) => After(__instance.OnUpdate);
    private static unsafe void After(Action again) {
        if (second || !lent) return;
        lent = false; second = true;
        try { for (int i = 1; i < eyes.Count; i++) { Lend(eyes[i]); again(); } }
        catch (Exception e) { Plugin.Logger.LogError("ground: " + e); }
        finally {
            second = false;
            Views.Main.transform.SetPositionAndRotation(own.At, own.Turn);
            Views.Main.fieldOfView = own.Wide; Views.Main.ResetAspect();
            Session.World.EntityManager.PutBytes(cameras.GetSingletonEntity(), Ecs.Type<HybridCameraData>(), ownRecord);
            var planes = Session.World.EntityManager.GetBuffer<HybridCameraFrustumPlanes>(cameras.GetSingletonEntity());
            for (int i = 0; i < 6 && i < planes.Length; i++) planes[i] = new HybridCameraFrustumPlanes { Plane = ownPlanes[i] };
        }
    }

    // There is room for the grass of as many pieces of land as one player has around them.
    private const int Room = 24;
    private static unsafe IntPtr Longer(IntPtr array) {
        var type = IL2CPP.il2cpp_class_get_element_class(IL2CPP.il2cpp_object_get_class(array));
        int size = IL2CPP.il2cpp_array_element_size(IL2CPP.il2cpp_object_get_class(array)), count = (int)IL2CPP.il2cpp_array_length(array);
        var longer = IL2CPP.il2cpp_array_new(type, Room);
        Buffer.MemoryCopy((void*)(array + 0x20), (void*)(longer + 0x20), Room * size, count * size);
        return longer;
    }
    private static void MakeRoom(World w) {
        var grass = w.GetExistingSystemManaged<FluffRenderingSystem>();
        int had = grass._WorkingDatas.Length;
        if (had < Room) {
            grass._WorkingDatas = new Il2CppReferenceArray<WorkingData>(Longer(grass._WorkingDatas.Pointer));
            unsafe {
                var field = (NativeArray<bool>*)(grass.Pointer + (int)IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(Il2CppClassPointerStore<FluffRenderingSystem>.NativeClassPtr, "_ChunkVisibilities")));
                *field = new NativeArray<bool>(Room, Allocator.Persistent);
            }
            var free = grass._FreePoolIndices;
            for (int i = had; i < Room; i++) free.Enqueue(i);
        }
        var mask = w.GetExistingSystemManaged<FluffRenderingMaskSystem>();
        had = mask.FluffMaskWorkingData.Length;
        if (had < Room) {
            mask.FluffMaskWorkingData = new Il2CppReferenceArray<FluffMaskWorkingData>(Longer(mask.FluffMaskWorkingData.Pointer));
            var free = mask._FreePoolIndices;
            for (int i = had; i < Room; i++) free.Enqueue(i);
        }
        Plugin.Logger.LogInfo("room for grass: " + had + " to " + Room);
    }
}
