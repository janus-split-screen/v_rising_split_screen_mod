using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace SplitScreenHarness;

/// Development only. Does nothing unless $VRSS_BOX is set. Takes commands from that folder, because the test game has no
/// network to the outside: x.req holds "client" or "server" and the path of a compiled snippet, whose static Run() is called
/// in that program, and x.res gets the answer. Run may return a value, or an IEnumerator that goes on one step each frame
/// and ends with Harness.Reply.
[BepInPlugin("splitscreen.harness", "Split Screen Harness", "0.1.0")]
public class Harness : BasePlugin {
    public static Harness Instance;
    public static string Box, Side;
    public static readonly Dictionary<string, object> Keep = new(); // for snippets that go on from each other
    private static Action<string> replyTo;
    private static IEnumerator running;
    private static float next;

    public override void Load() {
        Box = Environment.GetEnvironmentVariable("VRSS_BOX");
        if (string.IsNullOrEmpty(Box)) return;
        Side = Application.productName.Contains("Server") ? "server" : "client";
        Instance = this;
        Application.runInBackground = true;
        ClassInjector.RegisterTypeInIl2Cpp<Pump>();
        var go = new GameObject("SplitScreenHarness") { hideFlags = HideFlags.HideAndDontSave };
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.AddComponent<Pump>();
        Log.LogInfo(Side + " harness listening in " + Box);
    }

    public static void Reply(object o) { var r = replyTo; replyTo = null; running = null; r?.Invoke(o?.ToString()); }

    public class Pump : MonoBehaviour {
        public Pump(IntPtr p) : base(p) { }
        private void Update() {
            if (running != null) { Step(); return; }
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.05f;
            var found = Directory.GetFiles(Box, "*." + Side);
            if (found.Length == 0) return;
            string line = File.ReadAllText(found[0]).Trim(), res = Path.ChangeExtension(found[0], ".res");
            File.Delete(found[0]);
            replyTo = r => { File.WriteAllText(res + ".tmp", r ?? "null"); File.Move(res + ".tmp", res, true); };
            try {
                var asm = Assembly.Load(File.ReadAllBytes("Z:" + line.Replace('/', '\\')));
                var run = asm.GetTypes().Select(t => t.GetMethod("Run", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)).First(m => m != null);
                var r = run.Invoke(null, null);
                if (r is IEnumerator e) running = e; else Reply(r);
            } catch (Exception e) { Reply("EXCEPTION " + (e.InnerException ?? e)); }
        }
        private static void Step() {
            try { if (!running.MoveNext()) Reply("done"); }
            catch (Exception e) { Reply("EXCEPTION " + e); }
        }
    }
}
