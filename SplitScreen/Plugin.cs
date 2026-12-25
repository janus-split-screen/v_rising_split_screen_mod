using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace SplitScreen;

/// The same file runs in both halves of a private game: the client, and the server that the client starts.
[BepInPlugin("splitscreen", "Split Screen", Version)]
public class Plugin : BasePlugin {
    public const string Version = "0.3.4";
    public static ManualLogSource Logger;
    public static Harmony Patches;

    public override void Load() {
        Logger = Log;
        Patches = new Harmony("splitscreen");
        Options.Bind(Config);
        bool server = Application.productName.Contains("Server");
        // A server only takes part when the client with this mod started it on this computer. Any other server stays as it is.
        if (server && !Link.ConnectToClient()) { Log.LogInfo("Not started by a split screen game: doing nothing."); return; }
        if (!server) Link.ListenForServer();
        ClassInjector.RegisterTypeInIl2Cpp<Ticker>();
        var go = new GameObject("SplitScreen") { hideFlags = HideFlags.HideAndDontSave };
        UnityEngine.Object.DontDestroyOnLoad(go);
        Ticker.OnTick = server ? Server.Guests.Tick : Client.Session.Tick;
        go.AddComponent<Ticker>();
        if (server) Server.Guests.Init(); else Client.Session.Init();
    }

    private static string last;
    /// One bad frame must not stop the game, nor fill the log.
    public static void Try(string what, Action a) {
        try { a(); } catch (Exception e) { Report(what, e); }
    }
    public static void Report(string what, Exception e) {
        string s = what + ": " + e;
        if (s != last) Logger.LogError(last = s);
    }

    public class Ticker : MonoBehaviour {
        public static Action OnTick;
        public Ticker(IntPtr p) : base(p) { }
        private void Update() => Try("tick", OnTick);
    }
}
