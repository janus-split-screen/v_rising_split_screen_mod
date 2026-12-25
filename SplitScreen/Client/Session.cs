using System.IO;
using ProjectM;
using ProjectM.Network;
using ProjectM.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SplitScreen.Client;

public enum State { Joining, Playing, Away } // Away: the controller is gone, the character waits

public class Player {
    public int Slot;           // 0 is player 1, whom the game itself looks after
    public string Name;
    public Gamepad Pad;
    public State State;
    public int UserIndex = -1;
    public Entity User, Character;
    public float3 Position;
    public bool HasPosition;
    public FixedString64Bytes CharacterName;
    public Controls Controls;  // guests only
    public View View;
    public float3 Facing = new(0, 0, 1);
    public float3 Reach = new(0, 0, 4); // where they point while building, from where they stand
    public Entity Target;      // what they would use now
    public NetworkId TargetId;
    public Stunlock.Core.PrefabGUID TargetAbility;
    public float Blood = -1; public (int now, int last) Region; // as their server knows them
    public byte[] Pick;        // what they look at (see Aiming)
    public Vector3 Told, Landed; public float Afloat, LandedAt = -100;
    public bool Rising; public float NextAsk; // has asked to live again
    public bool Down, Dead, Asleep; // Asleep: in a coffin, waiting to wake up
    public bool BigMap; public Vector2? MapHome; // their minimap is large just now; where it was
    public float UpSince;
    public bool Newcomer;           // hasn't been told yet how to skip the start of the game
    public bool Slept; public float NewSince; // a new character lies in a coffin a while after it is made
    public bool NewLooks;           // a new character, made for them: they get the character screen to choose its looks
    public float LooksAfter, LooksAsked;
    public float AskedUntil;   // a second press until then is a yes
    public Unity.Entities.Entity DownBy; // the buff that does it
    public string Title => CharacterName.Length > 0 ? CharacterName.ToString() : string.IsNullOrEmpty(Name) ? "Player " + (Slot + 1) : Name;
}

/// Who plays, on the client.
public static class Session {
    public static readonly Player[] Players = new Player[4];
    public static World World;
    public static bool InGame;
    private static EntityQuery users, characters;

    public static int Count { get { int n = 0; foreach (var p in Players) if (p != null) n++; return n; } }

    public static void Init() { Launch.Init(); Waiting.Init(); Pads.Init(); Sight.Init(); Views.Init(); Menus.Init(); Beginning.Init(); Moods.Init(); Ground.Init(); Landing.Init(); Fade.Init(); Numbers.Init(); Sound.Init(); }

    public static void Tick() {
        // Everybody plays on while the window isn't the one in front; the game's own sound option still decides about the sound.
        if (!Application.runInBackground) Application.runInBackground = true;
        Plugin.Try("pads", Pads.Tick);
        Plugin.Try("launch", Launch.Tick);
        Plugin.Try("notices", Notices.Tick);
        Plugin.Try("loading", Loading.Tick);
        if (World == null || !World.IsCreated) {
            if (World != null) { for (int i = 0; i < 4; i++) Drop(i); World = null; InGame = false; Plugin.Try("questions", () => Hud.PlaceQuestions(new Rect(0, 0, 1, 1), true)); }
            World = Ecs.Find("Client_0");
            if (World == null) return;
            users = World.EntityManager.Query(Ecs.Type<User>());
            characters = World.EntityManager.Query(Ecs.Type<PlayerCharacter>(), Ecs.Type<Translation>());
            Sight.Install(World);
            Events.Install(World);
            Told.Install(World);
            Hud.Install(World);
            Moods.Install();
            Ground.Install(World);
            Fade.Install(World);
            Interact.Install(World);
            Menus.Install(World);
            Bag.Install(World);
            Effects.Install(World);
        }
        Turn.End();
        Link.Receive(Handle);
        Follow();
        InGame = Players[0] != null && Players[0].HasPosition && Link.Connected;
        Plugin.Try("beginning", Beginning.Tick);
        Plugin.Try("blackout", Blackout.Tick);
        if (!InGame) return;
        foreach (var p in Players) p?.Controls?.Read();
        Plugin.Try("progress", Progress.Keep);
        Plugin.Try("zones", Turn.Tick);
        Plugin.Try("mirror", Mirror.Tick);
        Plugin.Try("panel", Panel.Tick);
        Plugin.Try("bag", Bag.Tick);
        Plugin.Try("menu sets", MenuSet.Tick);
        Plugin.Try("menus", Menus.Tick);
        Plugin.Try("views", Views.Tick);
        Plugin.Try("interact", Interact.Tick);
        Plugin.Try("life", Life.Tick);
        Plugin.Try("own", Told.Keep);
        Plugin.Try("send", SendInput);
        Plugin.Try("hud", Hud.Tick);
        Plugin.Try("big map", BigMap.Tick);
        Plugin.Try("sight", Sight.Tick);
        Plugin.Try("effects", Effects.Tick);
    }

    private static void Follow() {
        var em = World.EntityManager;
        foreach (var e in users.ToEntityArray(Allocator.Temp)) {
            var u = em.GetComponentData<User>(e);
            if (em.HasComponent(e, Ecs.Type<LocalUser>())) {
                Players[0] ??= new Player { State = State.Playing };
                Players[0].UserIndex = u.Index;
            }
            foreach (var p in Players) {
                if (p == null || p.UserIndex != u.Index) continue;
                p.User = e; p.CharacterName = u.CharacterName;
            }
        }
        // The link from the user to the character isn't always resolved on the client; the one back is.
        foreach (var p in Players) if (p != null) p.HasPosition = false;
        foreach (var e in characters.ToEntityArray(Allocator.Temp)) {
            var c = em.GetComponentData<PlayerCharacter>(e);
            foreach (var p in Players) {
                if (p == null || p.User == Entity.Null || c.UserEntity != p.User && (c.UserEntity != Entity.Null || !c.Name.Equals(p.CharacterName))) continue;
                p.Character = e;
                p.HasPosition = true;
                p.Position = em.GetComponentData<Translation>(e).Value;
            }
        }
    }

    public static Player OfPad(Gamepad pad) {
        foreach (var p in Players) if (p?.Pad != null && p.Pad.deviceId == pad.deviceId) return p;
        return null;
    }

    /// With a slot, when a launcher says who it is; otherwise whoever is away, or the next one.
    public static void Join(Gamepad pad, int slot = 0) {
        if (!InGame) return;
        foreach (var p in Players) if (p != null && p.Slot > 0 && p.State == State.Away && (slot == 0 || slot == p.Slot)) { p.Pad = pad; p.Controls = new Controls(pad); p.Controls.Ignore(); p.State = State.Playing; Notices.Drop(p.Title + "'s"); Notices.Say(p.Title + " is back"); return; }
        for (int i = 1; i < 4; i++) {
            if (Players[i] != null || slot > 0 && i != slot) continue;
            var p = Players[i] = new Player { Slot = i, Name = Launch.NameOf(i), Pad = pad, State = State.Joining, Controls = new Controls(pad) };
            p.Controls.Ignore();
            Link.Send(Msg.Join, w => { w.Write((byte)p.Slot); w.Write(p.Name); w.Write(Launch.IdOf(p.Slot)); });
            return;
        }
    }
    public static void Leave(int slot) { Launch.Left(slot); Link.Send(Msg.Leave, w => w.Write((byte)slot)); }

    private static void Handle(Msg type, BinaryReader r) {
        int slot = r.ReadByte();
        var p = Players[slot];
        switch (type) {
            case Msg.Joined: if (p != null) { p.UserIndex = r.ReadInt32(); p.State = State.Playing; p.Newcomer = p.NewLooks = r.ReadBoolean(); Notices.Say(p.Title + " has joined"); } break;
            case Msg.Told: Told.Take(slot, r); break;
            case Msg.Own: if (p != null) { p.Blood = r.ReadSingle(); p.Region = (r.ReadInt32(), r.ReadInt32()); Landing.Take(p, new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle())); } break;
            case Msg.Cooling: if (p != null && p.HasPosition) Numbers.Cooling(p, r.ReadSingle()); break;
            case Msg.Progress: Progress.Take(slot, r); break;
            case Msg.Left: { string why = r.ReadString(); if (p != null) Notices.Say(p.Title + " has left" + (why == "" ? "" : ": " + why)); Drop(slot); break; }
        }
    }
    private static void Drop(int slot) {
        var p = Players[slot];
        if (p == null) return;
        Players[slot] = null;
        p.Controls?.Dispose();
        p.View?.Remove();
        Progress.Forget(slot);
        Hud.Forget(p);
        Sight.Forget(p);
        Aims.Forget(p);
        Fade.Forget(p);
        Pads.Assign();
    }

    private static void SendInput() {
        foreach (var p in Players) {
            if (p?.Controls == null || p.State != State.Playing) continue;
            var c = p.Controls;
            if (Hud.Of(p)?.Wheel.Open == true) { c.Aim = default; c.Buttons = 0; }
            if (Menus.Owner == p && Menus.Building && !c.Held.Contains(ButtonInputAction.RotateCamera)) {
                var to = math.mul(quaternion.RotateY(math.radians(Views.Of(p)?.Yaw ?? 0)), new float3(c.Aim.x, 0, c.Aim.y));
                // As for player 1 the stick moves the spot over the ground, and it stays there when the stick is let go.
                if (math.length(to) > 0.2f) { p.Reach += to * 18 * UnityEngine.Time.deltaTime; if (math.length(p.Reach) > 14) p.Reach = math.normalize(p.Reach) * 14; }
            }
            if (Menus.Owner == p || MenuSet.Open(p)) { if (Menus.Owner != p || !Menus.Building) c.Move = default; c.Aim = default; c.Buttons = 0; } // the controller works the menu; who builds walks about
            // The stick's up is up on the screen, whichever way the camera is turned.
            var turn = quaternion.RotateY(math.radians(Views.Of(p)?.Yaw ?? 0));
            var move = math.mul(turn, new float3(c.Move.x, 0, c.Move.y)).xz;
            if (c.Held.Contains(ButtonInputAction.RotateCamera)) c.Aim = default; // the stick turns the camera now
            var aim = math.mul(turn, new float3(c.Aim.x, 0, c.Aim.y)).xz;
            if (math.lengthsq(aim) < 0.04f) aim = move;
            if (math.lengthsq(aim) > 0.04f) p.Facing = math.normalize(new float3(aim.x, 0, aim.y));
            // In a coffin the button that the game names wakes them, as it does player 1.
            if (p.Asleep && !MenuSet.Open(p) && !Beginning.Waits(p) && (c.Down.Contains(ButtonInputAction.Interact))) c.Buttons |= SyncedButtonInputAction.Respawn;
            float far = math.lengthsq(c.Aim) < 0.04f ? 5f : math.length(c.Aim) * 10f; // about what the game's own aiming gives player 1
            NetworkId hovered = default;
            bool busy = Menus.Owner == p || MenuSet.Open(p) || Hud.Of(p)?.Wheel.Open == true || Bag.IsOpen(p) || Panel.IsOpen(p);
            p.Pick = null;
            if (!p.Dead && !p.Asleep && !(Menus.Owner == p && Menus.Building)) Plugin.Try("aiming", () => {
                if (!Aiming.Update(p, !busy, out var i)) return;
                if (math.lengthsq(i.AimDirection) > 0.01f) { aim = i.AimDirection.xz; p.Facing = i.AimDirection; }
                far = i.AimLength; hovered = i.HoveredEntityNetworkId;
            });
            var buttons = Aims.Step(p, Meant(p, c.Buttons), busy);
            Link.Send(Msg.Input, w => {
                w.Write((byte)p.Slot);
                w.Write(move.x); w.Write(move.y); w.Write(aim.x); w.Write(aim.y);
                w.Write(far); w.Write(Ecs.Raw(hovered));
                w.Write((ushort)buttons);
                w.Write(Ecs.Raw(p.TargetId)); w.Write(p.TargetAbility._Value);
            });
        }
    }

    /// On a horse and in some forms an ability is on another button than its own (see GuestHud.Remap): what the pressed ones stand for then.
    private static SyncedButtonInputAction Meant(Player p, SyncedButtonInputAction pressed) {
        var em = World.EntityManager;
        if (pressed == 0 || !em.HasComponent<AbilityBar_Client>(p.Character)) return pressed;
        var map = em.GetComponentData<AbilityBar_Client>(p.Character).ActionRemappings;
        if (map.Count == 0) return pressed;
        var all = new[] { map._Remap0, map._Remap1, map._Remap2, map._Remap3, map._Remap4, map._Remap5, map._Remap6, map._Remap7 };
        var result = pressed;
        for (int i = 0; i < map.Count && i < all.Length; i++) result &= ~(Button(all[i].From) | Button(all[i].To));
        for (int i = 0; i < map.Count && i < all.Length; i++) if ((pressed & Button(all[i].To)) != 0) result |= Button(all[i].From);
        return result;
    }
    private static SyncedButtonInputAction Button(AbilityButtonInputAction a) => a == AbilityButtonInputAction.None ? 0 : ((ButtonInputAction)(int)a).ToSyncedButtonInputAction();
}
