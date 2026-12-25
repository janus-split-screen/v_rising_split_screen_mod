using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;

namespace SplitScreen;

public enum Msg : byte { Hello, Join, Leave, Input, Cheat, Joined, Left, Event, Progress, Ready, Looks, Told, Own, Cooling, Wake }
public enum Cheat : byte { GoTo, BringAll, Revive, Unstick }

/// The connection between the two halves of the mod. It only exists on this computer (loopback), and the server half
/// finds it through an environment variable that only the server started by this client gets.
public static class Link {
    private const string Variable = "SPLITSCREEN_LINK";
    private static readonly ConcurrentQueue<byte[]> received = new();
    private static TcpClient peer;
    private static Stream stream;
    private static readonly object sending = new();
    public static bool Connected => stream != null;
    /// The server has loaded its world and takes connections.
    public static bool ServerReady { get; private set; }

    public static void ListenForServer() {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        Environment.SetEnvironmentVariable(Variable, ((IPEndPoint)l.LocalEndpoint).Port + ":" + token);
        Background(() => {
            while (true) {
                var c = l.AcceptTcpClient();
                c.ReceiveTimeout = 3000;
                try {
                    var first = Read(c.GetStream());
                    if (first[0] != (byte)Msg.Hello || System.Text.Encoding.ASCII.GetString(first, 1, first.Length - 1) != token) { c.Close(); continue; }
                } catch { c.Close(); continue; }
                c.ReceiveTimeout = 0;
                Use(c);
                Plugin.Logger.LogInfo("The server half of the mod has connected.");
            }
        });
    }

    public static bool ConnectToClient() {
        var v = Environment.GetEnvironmentVariable(Variable)?.Split(':');
        if (v?.Length != 2) return false;
        try {
            var c = new TcpClient();
            c.Connect(IPAddress.Loopback, int.Parse(v[0]));
            Use(c);
            Send(Msg.Hello, w => w.Write(System.Text.Encoding.ASCII.GetBytes(v[1])));
            return true;
        } catch (Exception e) { Plugin.Logger.LogWarning("No connection to the client: " + e.Message); return false; }
    }

    private static void Use(TcpClient c) {
        c.NoDelay = true;
        var old = peer;
        peer = c;
        stream = c.GetStream();
        old?.Close();
        received.Clear();
        ServerReady = false;
        Background(() => {
            var s = c.GetStream();
            try { while (true) { var b = Read(s); if (b[0] == (byte)Msg.Ready) ServerReady = true; else received.Enqueue(b); } }
            catch { if (peer == c) { stream = null; ServerReady = false; } }
        });
    }
    private static void Background(Action a) => new Thread(() => { try { a(); } catch (Exception e) { Plugin.Logger.LogWarning("link: " + e.Message); } }) { IsBackground = true }.Start();

    private static byte[] Read(Stream s) {
        var head = new byte[2];
        Fill(s, head);
        var b = new byte[head[0] | head[1] << 8];
        if (b.Length == 0) throw new IOException("empty message");
        Fill(s, b);
        return b;
    }
    private static void Fill(Stream s, byte[] b) {
        for (int n = 0; n < b.Length;) { int r = s.Read(b, n, b.Length - n); if (r <= 0) throw new EndOfStreamException(); n += r; }
    }

    public static void Send(Msg type, Action<BinaryWriter> write = null) {
        var s = stream;
        if (s == null) return;
        var m = new MemoryStream();
        var w = new BinaryWriter(m);
        w.Write((ushort)0);
        w.Write((byte)type);
        write?.Invoke(w);
        var b = m.ToArray();
        b[0] = (byte)(b.Length - 2); b[1] = (byte)(b.Length - 2 >> 8);
        try { lock (sending) s.Write(b, 0, b.Length); } catch { stream = null; }
    }

    public static void Receive(Action<Msg, BinaryReader> handle) {
        while (received.TryDequeue(out var b)) {
            var r = new BinaryReader(new MemoryStream(b));
            var type = (Msg)r.ReadByte();
            Plugin.Try("message " + type, () => handle(type, r));
        }
    }
}
