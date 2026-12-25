using System.Collections.Generic;
using BepInEx.Configuration;

namespace SplitScreen;

/// One thing that the players can choose. A launcher may set it for one session only; what is chosen in the game is kept.
public class Option {
    public readonly string Name, Label;
    private readonly bool standard;
    private ConfigEntry<bool> entry;
    private bool? session;
    public Option(string name, bool value, string label) { Name = name; standard = value; Label = label; Options.All.Add(this); }
    public void Bind(ConfigFile file) => entry = file.Bind("Split Screen", Name, standard, Label);
    public bool Value => session ?? entry?.Value ?? standard;
    public void Choose(bool v) { session = null; if (entry != null) entry.Value = v; }
    public void ForSession(bool v) => session = v;
    public static implicit operator bool(Option o) => o.Value;
}

public static class Options {
    public static readonly List<Option> All = new();
    public static readonly Option Merge = new("MergeViews", true, "Share one view while close together");
    public static readonly Option Stacked = new("ViewsAboveEachOther", false, "Two views above each other");
    public static readonly Option Helper = new("HelpMenuTravel", true, "Travel and revive in this menu");
    public static readonly Option Notices = new("JoinNotice", true, "Tell how to join");
    public static readonly Option KeyboardOnly = new("Player1KeyboardOnly", false, "Player 1 uses only keyboard and mouse");
    public static void Bind(ConfigFile file) { foreach (var o in All) o.Bind(file); }
}
