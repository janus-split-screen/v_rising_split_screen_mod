using System.IO;
using HarmonyLib;
using ProjectM;
using ProjectM.Network;
using Stunlock.Network;
using Stunlock.Network.Steam;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace SplitScreen.Server;

public class Guest {
    public int Slot;
    public ulong PlatformId;
    public string Name;
    public NetConnectionId Connection;
    public Entity User;
    public int UserIndex = -1;     // in this world, for good
    public int ConnectedIndex = -1; // among those who are connected now; the bits in the masks go by this
    public bool New, Placed, Clan;
    public NetworkId Target, Hovered;
    public int TargetAbility;
    public bool WasAsleep;
    public float PlacedAt;         // a new character's; for a while after, they are put back beside player 1 when the game moves them away
    public float Born, Awake;
    public AbilityTypeEnum Queued = AbilityTypeEnum.None;
    public float QueuedUntil, NextCast, NextInterrupt;
    public int Tries;
    public float NextTry;
    public float2 Move, Aim;
    public float AimLength;
    public SyncedButtonInputAction Held, Pressed, Before;
    public float3 Facing = new(0, 0, 1);
    public int Frame = 1;
    public float3 ToldPlace; public float JumpedAt = -100;
    public float3 LastAt, Arrived, Stood; public float LandUntil;
    public float ToldBlood = -1, ToldAt; public int ToldRegion;
}

/// Players 2 to 4. For the server they are users like any other, with a character that is saved in the world, but made the
/// way it makes users for bots: there is no network connection behind them.
public static class Guests {
    public static readonly Guest[] All = new Guest[4]; // by slot; 0 is player 1 and stays empty
    public static World World;
    /// Player 1, the only one with a network connection.
    public static int Host, HostConnected;
    private static bool ready;

    public static void Init() {
        Plugin.Patches.Patch(AccessTools.Method(typeof(ServerBootstrapSystem), nameof(ServerBootstrapSystem.SendPacketToUser)), prefix: new HarmonyMethod(typeof(Guests), nameof(SendPacket)));
        Plugin.Patches.Patch(AccessTools.Method(typeof(Stunlock.Network.ServerNetworkLayer), "GetLatency"), prefix: new HarmonyMethod(typeof(Guests), nameof(Latency)));
        Events.Init();
        Told.Init();
        Reach.Init();
        GuestInput.Init();
        Kills.Init();
    }

    public static void Tick() {
        if (World == null || !World.IsCreated) { World = Ecs.Find("Server"); ready = false; if (World == null) return; }
        if (!ready) {
            var s = World.GetExistingSystemManaged<ServerBootstrapSystem>();
            if (s == null || !s.ServerIsInitialized) return;
            ready = Reach.Install(World);
            if (!ready) { World = null; return; }
            Link.Send(Msg.Ready);
        }
        Events.Tick();
        Link.Receive(Handle);
        FindHost();
        foreach (var g in All) if (g != null) Plugin.Try("guest", () => Update(g));
        Plugin.Try("progress", Progress.Send);
        Plugin.Try("trail", Cheats.Tick);
        Plugin.Try("together", Together.Tick);
        Plugin.Try("bones", Bones.Tick);
    }

    private static void Handle(Msg type, BinaryReader r) {
        int slot = r.ReadByte();
        if (type == Msg.Cheat) { Cheats.Do(slot, (Cheat)r.ReadByte(), r.ReadByte()); return; }
        if (slot < 0 || slot >= All.Length || slot == 0 && type is not (Msg.Event or Msg.Looks or Msg.Wake)) return;
        switch (type) {
            case Msg.Join: Join(slot, r.ReadString(), r.ReadUInt64()); break;
            case Msg.Leave: Leave(slot); break;
            case Msg.Looks: if (slot == 0 || All[slot] != null) Looks(slot == 0 ? Character(Host) : Character(All[slot].UserIndex), slot, r); break;
            case Msg.Event: if (slot == 0) Event(UserOf(Host), r); else if (All[slot]?.Connection != null) Event(All[slot].User, r); break;
            case Msg.Wake: GuestInput.WakeUntil[slot] = UnityEngine.Time.unscaledTime + 0.35f; break;
            case Msg.Input: if (All[slot] != null) GuestInput.Take(All[slot], r); break;
        }
    }

    private static void Event(Entity user, BinaryReader r) { // player 1's come this way too, from the mod's own menu
        var type = TypeManager.GetTypeIndexFromStableTypeHash(r.ReadUInt64());
        if (type == TypeIndex.Null) { Plugin.Logger.LogWarning("an event of an unknown type"); return; }
        Events.Raise(user, ComponentType.FromTypeIndex(type), r.ReadBytes(r.ReadUInt16()));
    }

    private static bool Here(ulong id) {
        var em = World.EntityManager;
        foreach (var e in em.Query(Ecs.Type<User>(), Ecs.Type<ConnectedUser>()).ToEntityArray(Allocator.Temp)) if (em.GetComponentData<User>(e).PlatformId == id) return true;
        foreach (var g in All) if (g != null && g.PlatformId == id) return true;
        return false;
    }

    private static void Join(int slot, string name, ulong id) {
        if (All[slot] != null) return;
        var s = World.GetExistingSystemManaged<ServerBootstrapSystem>();
        // Without a number from a launcher it is the seat's, and not that of any real account: those start at 76561197960265728.
        if (id == 0 || Here(id)) id = 9_000_000_000_000_000UL + (ulong)slot;
        var g = new Guest { Slot = slot, Name = name, PlatformId = id };
        if (!s.TryAuthenticate(g.PlatformId, default, 1, 10, true, Il2CppSystem.Guid.NewGuid(), out _, out var why, out _, out _)) {
            Plugin.Logger.LogError($"The server refused player {slot + 1}: {why}");
            Link.Send(Msg.Left, w => { w.Write((byte)slot); w.Write("The server refused: " + why); });
            return;
        }
        All[slot] = g; // a new user's entity only exists after the next tick; Update goes on from here
    }

    private static void Connect(Guest g) {
        var em = World.EntityManager;
        foreach (var e in em.Query(Ecs.Type<User>()).ToEntityArray(Allocator.Temp)) if (em.GetComponentData<User>(e).PlatformId == g.PlatformId) g.User = e;
        if (!em.Alive(g.User)) return;
        var s = World.GetExistingSystemManaged<ServerBootstrapSystem>();
        g.Connection = new SteamNetConnectionId(new Steamworks.HSteamNetConnection(900000u + (uint)g.Slot)).Cast<NetConnectionId>();
        var nowhere = ConnectAddress.CreateSteamIPv4("127.0.0.1", 9999);
        var user = em.GetComponentData<User>(g.User);
        g.UserIndex = user.Index;
        s.ApproveClient(g.Connection, 0, g.PlatformId, "", false, false, ref user, g.User, nowhere, nowhere);
        s.OnUserConnected(g.Connection);
        g.ConnectedIndex = em.GetComponentData<ConnectedUser>(g.User).UserIndex;
        g.New = !em.Alive(em.GetComponentData<User>(g.User).LocalCharacter._Entity);
        g.Placed = !g.New;
        if (g.New) Create(g);
        Plugin.Logger.LogInfo($"Player {g.Slot + 1} joined as {g.Name}, user {g.UserIndex}, {(g.New ? "new" : "known")}");
        Link.Send(Msg.Joined, w => { w.Write((byte)g.Slot); w.Write(g.UserIndex); w.Write(g.New); });
    }

    /// The game allows letters and digits, and each name once in a world.
    private static void Create(Guest g) {
        string name = "";
        foreach (char c in g.Name) if (char.IsLetterOrDigit(c) && name.Length < 16) name += c;
        if (name.Length < 2) name = "Player" + (g.Slot + 1);
        if (g.Tries > 0) name += (char)('A' + g.Tries - 1);
        g.Tries++; g.NextTry = UnityEngine.Time.unscaledTime + 4;
        Events.Raise(g.User, new CreateCharacterEvent { Name = new FixedString64Bytes(name), GenderIndex = (byte)(g.Slot % 2) });
    }

    /// The starting crypts lie in a row far in the south-west, outside the map.
    private static bool InCrypt(float3 at) => at.z < -3060 && at.x < -1900;

    private static void Leave(int slot) {
        var g = All[slot];
        if (g == null) return;
        All[slot] = null;
        if (g.Connection != null) World.GetExistingSystemManaged<ServerBootstrapSystem>().OnUserDisconnected(g.Connection, ConnectionStatusChangeReason.Unknown, "");
        Plugin.Logger.LogInfo($"Player {slot + 1} left");
        Link.Send(Msg.Left, w => { w.Write((byte)slot); w.Write(""); });
    }

    private static void Update(Guest g) {
        if (g.Connection == null) { Connect(g); return; }
        var em = World.EntityManager;
        if (g.Placed) {
            if (g.PlacedAt > 0 && UnityEngine.Time.unscaledTime > g.PlacedAt + 30) g.PlacedAt = 0;
            if (g.PlacedAt > 0 && (int)(UnityEngine.Time.unscaledTime * 2) % 2 == 0) {
                var mine = em.GetComponentData<User>(g.User).LocalCharacter._Entity; var theirs = Character(Host);
                // Something of the game's own, such as the end of a coffin's rising, can still have put them back.
                // Whoever just runs ahead doesn't jump, and leaving by the crypt's door is a jump that they want.
                bool jumped = false;
                if (em.Alive(mine)) { var at = em.GetComponentData<Translation>(mine).Value; jumped = math.distance(at.xz, g.Stood.xz) > 25 && InCrypt(at); g.Stood = at; }
                if (jumped && em.Alive(theirs) && math.distance(g.Stood, em.GetComponentData<Translation>(theirs).Value) > 30) { g.Placed = false; g.Awake = 0; g.PlacedAt = 0; Plugin.Logger.LogInfo($"Player {g.Slot + 1} was moved away by the game: placing again"); return; }
            }
            if (!g.Clan) g.Clan = Clan.Share(g);
            Follow(g);
            return;
        }
        // A new character wakes up in a starting crypt of its own. Friends on one couch start together.
        var me = em.GetComponentData<User>(g.User).LocalCharacter._Entity;
        var host = Character(Host);
        if (!em.Alive(me) && UnityEngine.Time.unscaledTime > g.NextTry && g.Tries < 20) Create(g);
        if (!em.Alive(me) || !em.Alive(host) || !em.HasComponent<Translation>(me)) return;
        if (g.Born == 0) g.Born = UnityEngine.Time.unscaledTime;
        Acknowledge(g);
        float age = UnityEngine.Time.unscaledTime - g.Born;
        bool asleep = Asleep(me), hidden = Hidden(me);
        if (asleep || hidden) { g.WasAsleep = true; g.Awake = 0; }
        // A new character waits unseen until it is put in its coffin; player 1's game asks for that by itself.
        if (hidden && !asleep && (int)(age * 2) % 2 == 0) g.Pressed |= SyncedButtonInputAction.Respawn;
        // In a new world player 1 rises from a coffin too: they are only placed once both stand.
        if (asleep || hidden || !g.WasAsleep && age < 20 || ClimbingOut(me) || Asleep(host) || ClimbingOut(host)) {
            g.Awake = 0; // they wake when they press the button that the game shows them
            return;
        }
        if (g.Awake == 0) g.Awake = UnityEngine.Time.unscaledTime;
        if (UnityEngine.Time.unscaledTime - g.Awake < 0.5f) return;
        // Whoever comes when the others have long left the starting area goes through it like any new vampire. The help menu takes them
        // to the others when they'd rather not.
        var user = UserOf(Host);
        var region = em.HasComponent<ProjectM.Terrain.CurrentWorldRegion>(user) ? em.GetComponentData<ProjectM.Terrain.CurrentWorldRegion>(user).LastValidRegion : default;
        bool together = region is ProjectM.Terrain.WorldRegionType.None or ProjectM.Terrain.WorldRegionType.StartCave;
        if (together) Move(me, em.GetComponentData<Translation>(host).Value + new float3(1.5f * g.Slot, 0, -1.5f));
        g.Placed = true;
        g.PlacedAt = together ? UnityEngine.Time.unscaledTime : 0;
        g.Stood = em.GetComponentData<Translation>(together ? host : me).Value;
        Plugin.Logger.LogInfo($"Player {g.Slot + 1} is up after {age:0.0} s");
    }

    /// The ground of a region nobody has been to yet is loaded when somebody gets there. Player 1's game waits for it behind a loading
    /// screen; a guest would slowly sink meanwhile. So after a jump to another place they stay at the height at which they arrived, until
    /// they walk away. Landing does the same in the client, which loads its own ground.
    private static void Land(Guest g) {
        var em = World.EntityManager;
        var body = em.GetComponentData<User>(g.User).LocalCharacter._Entity;
        if (!em.Alive(body) || !em.HasComponent<Translation>(body)) return;
        var at = em.GetComponentData<Translation>(body).Value;
        float now = UnityEngine.Time.unscaledTime;
        if (math.distance(at.xz, g.LastAt.xz) > 25) { g.Arrived = at; g.LandUntil = now + 8; }
        g.LastAt = at;
        if (now > g.LandUntil) return;
        if (math.distance(at.xz, g.Arrived.xz) > 2) { g.LandUntil = 0; return; }
        if (at.y > g.Arrived.y) g.Arrived.y = at.y;
        if (at.y > g.Arrived.y - 0.05f) return;
        g.Arrived = new float3(at.x, g.Arrived.y, at.z);
        Move(body, g.Arrived);
    }

    /// What the server only sends to the player whose it is: how much blood they have. The rest of a player reaches everybody. And the
    /// region they are in, which a client finds out for its own player only.
    private static void Own(Guest g) {
        var em = World.EntityManager;
        var body = em.GetComponentData<User>(g.User).LocalCharacter._Entity;
        if (!em.Alive(body) || !em.HasComponent<Blood>(body)) return;
        float blood = em.GetComponentData<Blood>(body).Value;
        var region = em.HasComponent<ProjectM.Terrain.CurrentWorldRegion>(g.User) ? em.GetComponentData<ProjectM.Terrain.CurrentWorldRegion>(g.User) : default;
        float now = UnityEngine.Time.unscaledTime;
        // After a jump to another place their client needs the height too: see Landing.
        var at = em.GetComponentData<Translation>(body).Value;
        if (math.distance(at.xz, g.ToldPlace.xz) > 25) g.JumpedAt = now;
        bool landing = now < g.JumpedAt + 30 && math.any(math.abs(at - g.ToldPlace) > 0.1f);
        bool changed = math.abs(blood - g.ToldBlood) >= 0.5f || (blood <= 0) != (g.ToldBlood <= 0) || (int)region.CurrentRegion != g.ToldRegion;
        if (!landing && now < g.ToldAt + (changed ? 0.1f : 2)) return;
        g.ToldBlood = blood; g.ToldRegion = (int)region.CurrentRegion; g.ToldAt = now; g.ToldPlace = at;
        Link.Send(Msg.Own, w => { w.Write((byte)g.Slot); w.Write(blood); w.Write((int)region.CurrentRegion); w.Write((int)region.LastValidRegion); w.Write(at.x); w.Write(at.y); w.Write(at.z); });
    }

    /// What the server keeps about a player from what their client answers, and a guest has none.
    private static void Follow(Guest g) {
        var em = World.EntityManager;
        var host = UserOf(Host);
        if (!em.Alive(host)) return;
        Land(g);
        Own(g);
        Acknowledge(g);
    }

    private static void Acknowledge(Guest g) {
        var em = World.EntityManager;
        var host = UserOf(Host);
        if (!em.Alive(host)) return;
        var mine = em.GetComponentData<User>(g.User); var theirs = em.GetComponentData<User>(host);
        var body = mine.LocalCharacter._Entity;
        // After a death, and before they have ever been up, they stay unseen until their client has got a picture of the world from after it; the server gives up waiting after 30 s.
        // Friends on one couch wake up in the same crypt. In a new world they may be waiting before it is known which one is player 1's.
        var crypt = theirs.CryptSpawnIndex;
        bool same = !crypt.hasValue || mine.CryptSpawnIndex.hasValue && mine.CryptSpawnIndex.value == crypt.value;
        bool ready = same && (crypt.hasValue || g.Placed || UnityEngine.Time.unscaledTime > g.Born + 6);
        int seen = ready && em.Alive(body) && (Hidden(body) || Asleep(body)) ? theirs.LastFullyAckedFrame : -1;
        if (seen == mine.LastFullyAckedFrame && same) return;
        mine.LastFullyAckedFrame = seen;
        if (!same) mine.CryptSpawnIndex = crypt;
        em.SetComponentData(g.User, mine);
    }

    internal static bool Asleep(Entity e) {
        var em = World.EntityManager;
        if (!em.HasComponent<BuffBuffer>(e)) return false;
        var buffs = em.GetBuffer<BuffBuffer>(e);
        for (int i = 0; i < buffs.Length; i++) if (em.Exists(buffs[i].Entity) && em.HasComponent(buffs[i].Entity, Ecs.Type<SpawnSleepingBuff>())) return true;
        return false;
    }

    internal static bool Hidden(Entity e) => HasBuff(e, "HideCharacterBuff");
    internal static bool HasBuff(Entity e, string name) {
        var em = World.EntityManager;
        if (!em.HasComponent<BuffBuffer>(e)) return false;
        var names = World.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabLookupMap;
        var buffs = em.GetBuffer<BuffBuffer>(e);
        for (int i = 0; i < buffs.Length; i++) if (names.GetName(buffs[i].PrefabGuid) == name) return true;
        return false;
    }

    internal static bool ClimbingOut(Entity e) {
        var em = World.EntityManager;
        var names = World.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabLookupMap;
        var buffs = em.GetBuffer<BuffBuffer>(e);
        for (int i = 0; i < buffs.Length; i++) if (names.GetName(buffs[i].PrefabGuid).StartsWith("AB_Interact_TombCoffinSpawn")) return true;
        return false;
    }

    public static void Move(Entity e, float3 to) {
        var em = World.EntityManager;
        em.SetComponentData(e, new Translation { Value = to });
        em.SetComponentData(e, new LastTranslation { Value = to });
    }

    public static Entity UserOf(int userIndex) {
        var em = World.EntityManager;
        foreach (var e in em.Query(Ecs.Type<User>()).ToEntityArray(Allocator.Temp)) if (em.GetComponentData<User>(e).Index == userIndex) return e;
        return Entity.Null;
    }
    // What a guest chose on the character screen. At a mirror the game checks the mirror; a guest's looks are set as they are.
    private static void Looks(Entity me, int slot, BinaryReader r) {
        var em = World.EntityManager;
        var looks = new CustomizationFeatures {
            GenderIndex = r.ReadByte(), SkintoneIndex = r.ReadByte(), FaceIndex = r.ReadByte(), EyeColorIndex = r.ReadByte(),
            HairStyleIndex = r.ReadByte(), HairColorIndex = r.ReadByte(), FeaturesIndex = r.ReadByte(), AccessoriesIndex = r.ReadByte(),
        };
        if (!em.Alive(me) || !em.HasComponent<CustomizationFeatures>(me)) return;
        em.SetComponentData(me, looks); // the model follows, the body type too
        Plugin.Logger.LogInfo($"Player {slot + 1} chose their looks");
    }

    public static Entity Character(int userIndex) {
        var u = UserOf(userIndex);
        return u == Entity.Null ? u : World.EntityManager.GetComponentData<User>(u).LocalCharacter._Entity;
    }

    private static void FindHost() {
        var em = World.EntityManager;
        foreach (var e in em.Query(Ecs.Type<User>(), Ecs.Type<ConnectedUser>()).ToEntityArray(Allocator.Temp)) {
            var u = em.GetComponentData<User>(e);
            if (!IsGuest(u.Index)) { Host = u.Index; HostConnected = em.GetComponentData<ConnectedUser>(e).UserIndex; }
        }
    }

    public static bool IsGuest(int userIndex) {
        foreach (var g in All) if (g != null && g.UserIndex == userIndex) return true;
        return false;
    }

    private static bool Latency(NetConnectionId netConnectionId, ref float __result) {
        foreach (var g in All) if (g?.Connection != null && netConnectionId != null && g.Connection.Equals(netConnectionId)) { __result = 0; return false; }
        return true;
    }

    // Nobody is at the other end.
    private static bool SendPacket(int userIndex, bool isConnectedUserIndex, ref StunNetSendResult __result) {
        bool guest = false;
        foreach (var g in All) if (g != null && userIndex >= 0 && userIndex == (isConnectedUserIndex ? g.ConnectedIndex : g.UserIndex)) guest = true;
        if (!guest) return true;
        __result = StunNetSendResult.Sent;
        return false;
    }
}
