using ProjectM.Network;
using ProjectM.UI;
using Stunlock.Core;

namespace SplitScreen.Client;

/// What a player has looked at already, for the marks at everything new, and the V Blood they have just beaten. The game keeps one
/// such record for its player; a guest has their own, which takes that one's place in their turn.
public static class Seen {
    private class Record { public UIHighlightHelper Views; public PrefabGUID Beaten; public string Session; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Record> all = new();
    private static UIHighlightHelper own;
    private static PrefabGUID ownBeaten;
    private static Record lent;
    private static bool swapped;

    private static string FileOf(Player p, string session) => session + "-" + (Launch.IdOf(p.Slot) is var id && id != 0 ? id.ToString() : "player" + (p.Slot + 1));

    public static void Lend(Player p) {
        own = UIHighlightHelper.Instance; ownBeaten = UIHighlightHelper.NewKilledVBlood;
        var r = lent = all.GetOrCreateValue(p);
        UIHighlightHelper.NewKilledVBlood = r.Beaten;
        swapped = own != null && !string.IsNullOrEmpty(own._SessionId); // otherwise nothing has asked for player 1's yet
        if (!swapped) return;
        if (r.Views == null || r.Session != own._SessionId) {
            r.Session = own._SessionId;
            r.Views = UIHighlightHelper.Load(FileOf(p, r.Session));
            r.Views._SessionId = r.Session; // by which the menus ask for it
        }
        UIHighlightHelper.Instance = r.Views;
    }

    public static void TakeBack(Player p) {
        if (lent == null) return;
        var r = lent; lent = null;
        r.Beaten = UIHighlightHelper.NewKilledVBlood;
        UIHighlightHelper.NewKilledVBlood = ownBeaten;
        if (!swapped) return;
        UIHighlightHelper.Instance = own;
        if (!r.Views._IsDirty) return;
        r.Views._SessionId = FileOf(p, r.Session);
        try { r.Views.SaveIfDirty(); } finally { r.Views._SessionId = r.Session; }
    }
}
