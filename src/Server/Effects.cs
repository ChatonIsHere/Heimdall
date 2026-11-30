using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Runeworks;
using UnityEngine;

namespace Heimdall;

// Runeworks effects (drawn by every player's Runeworks client): a small puff where a given item appears, the
// teleport and kill flourishes, a blessing for heals and feeds, smoke for kicks, and marks only the speaker sees (who
// they point at, places they save or ask about).
internal static class Effects
{

    // Where a given item appears (the hand it went into, or in front of them).
    public static void Puff(Vector3 at)
    {
        if (Config.ItemEffect.Length > 0) Fx.Play(Config.ItemEffect, at, new FxOptions { Scale = 0.35f });
    }

    private static List<(Player player, Vector3 feet)> Bodies(IEnumerable<Player> who) =>
        who.Where(p => p?.PlayerController != null).Select(p => (p, p.PlayerController.PlayerFeetPosition)).ToList();


    // The Bifrost: a column of swirling rainbow.
    internal static void Column(Vector3 at, float seconds, float scale = 1f) =>
        Fx.Play("bifrost", at, new FxOptions { Duration = seconds, Scale = scale });

    // How long the Bifrost takes to carry someone up, and to lower them at the other end.
    internal const int RiseMs = 1500, LowerMs = 1500;

    // floor: lower them onto this height (the Bifrost hall), not wherever they are when the message lands.
    internal static void Carry(Player p, bool up, float? floor = null) => Wire.SendTo(p, new Frame
    {
        Kind = (uint)FrameKind.Lift, Id = (uint)(up ? RiseMs : LowerMs), On = up,
        Text = Config.BifrostLift.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + (floor is { } y ? " " + y.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""),
    });

    // Where the beam touched down, the Bifrost's mark stays burnt into the ground for half a minute.
    internal static void Scorch(Vector3 at, float scale = 1f) =>
        Fx.Play("bifrost-scorch", at, new FxOptions { Duration = 30f, Silent = true, Delay = 0.15f, Scale = scale });

    // A kill comes with lightning, a kick or ban with a puff of smoke where they stood: on each of them, then the
    // command a moment later.
    public static async Task BeforeCommand(string command)
    {
        var m = Regex.Match(command ?? "", @"^\s*player\s+(kill|kick|ban)\s+(\S+)", RegexOptions.IgnoreCase);
        if (!m.Success) return;
        var names = m.Groups[2].Value.Trim('"', '\'');
        var players = names == "*" ? World.Online.ToList()
            : names.Split(',').Select(n => World.Find(n)).Where(p => p != null).Distinct().ToList();
        var bodies = Bodies(players);
        if (bodies.Count == 0) return;
        bool kill = m.Groups[1].Value.Equals("kill", StringComparison.OrdinalIgnoreCase);
        foreach (var (_, feet) in bodies) Fx.Play(kill ? "lightning" : "smoke-puff", feet);
        await Task.Delay(kill ? 500 : 300);
    }

    // Healed or fed: a little holy light on each.
    public static void Blessed(IEnumerable<Player> who)
    {
        foreach (var (_, feet) in Bodies(who)) Fx.Play("holy-light", feet, new FxOptions { Scale = 0.6f });
    }

    private static readonly Color Gold = new(1f, 0.82f, 0.35f, 1f);

    // Rings under players only the speaker sees, following them: who "that guy" is (numbered when there are several,
    // matching the choices offered).
    public static void Mark(Player speaker, IList<Player> targets, bool numbered)
    {
        for (int i = 0; i < targets.Count && i < 9; i++)
            if (targets[i]?.PlayerController != null)
                Fx.PlayFor(speaker, "marker", Vector3.zero, new FxOptions
                {
                    FollowPlayer = targets[i], Pattern = numbered ? (i + 1).ToString() : "", Duration = numbered ? 20f : 4f,
                });
    }

    private static string Key(string place) => "heimdall:place:" + place.Trim().ToLowerInvariant();

    // A saved place: a compass circle drawn for the speaker, and, marked, one that stays there for everyone.
    public static void Saved(Player speaker, string name, Vector3 at, bool mark)
    {
        Fx.PlayFor(speaker, "rune-circle", at, new FxOptions { Pattern = "compass", Color = Gold, Duration = 3f });
        if (mark) Fx.Place(Key(name), "rune-circle", at, new FxOptions { Pattern = "compass", Color = new Color(1f, 0.82f, 0.35f, 0.6f), Scale = 0.7f });
    }

    public static void Forgotten(string name) => Fx.Unplace(Key(name));

    // Where the places are: a thin beam over each within 500 m, for the speaker alone, for 15 s.
    public static int ShowPlaces(Player speaker, IEnumerable<Place> places)
    {
        if (World.Feet(speaker) is not { } me) return 0;
        int n = 0;
        foreach (var p in places.Where(p => Vector3.Distance(p.Position, me) < 500f).OrderBy(p => Vector3.Distance(p.Position, me)).Take(25))
        {
            Fx.PlayFor(speaker, "sky-beam", p.Position, new FxOptions { Color = Gold, Scale = 0.6f, Duration = 15f, Silent = true });
            n++;
        }
        return n;
    }

    // Where they last stood before the move, for AfterTeleport to see who has gone.
    private static readonly Dictionary<Player, Vector3> Leaving = new();

    // Before the move: the Bifrost comes down on each of them, burning its mark into the ground, and carries them up
    // into the sky; then they go.
    // Where each is now, so AfterTeleport can tell when they've gone (BeforeTeleport does this itself).
    internal static void Leave(IEnumerable<Player> who)
    {
        Leaving.Clear();
        foreach (var (player, feet) in Bodies(who)) Leaving[player] = feet;
    }

    public static async Task BeforeTeleport(IEnumerable<Player> who)
    {
        var bodies = Bodies(who);
        if (bodies.Count == 0) return;
        Leaving.Clear();
        bool lift = Config.BifrostLift > 0f;
        foreach (var (player, feet) in bodies)
        {
            Leaving[player] = feet;
            Column(feet, lift ? RiseMs / 1000f + 1f : 1.6f);
            Scorch(feet);
            if (lift) Carry(player, up: true);
        }
        await Task.Delay(lift ? RiseMs + 100 : 500);
    }

    // After it: once each player's game has put them at the other end, the Bifrost comes down there, lowers them out of
    // the sky and burns its mark too.
    public static async void AfterTeleport(IEnumerable<Player> who, bool scorch = true, float? floor = null)
    {
        var waiting = who.Where(p => p != null).Distinct().ToList();
        for (float waited = 0f; waiting.Count > 0 && waited < 8f; waited += 0.1f)
        {
            await Task.Delay(100);
            foreach (var p in waiting.ToList())
            {
                var body = p.PlayerController;
                if (body == null) { waiting.Remove(p); continue; }
                var feet = body.PlayerFeetPosition;
                // Gone sideways, or far up or down: being carried up the column doesn't count.
                if (Leaving.TryGetValue(p, out var from) && new Vector2(feet.x - from.x, feet.z - from.z).sqrMagnitude < 9f
                    && Mathf.Abs(feet.y - from.y) < 50f) continue;
                waiting.Remove(p);
                Core.Guard("arrival", () =>
                {
                    bool lift = Config.BifrostLift > 0f;
                    Column(feet, lift ? LowerMs / 1000f + 0.8f : 1.6f);
                    if (scorch) Scorch(feet);
                    if (lift) Carry(p, up: false, floor);
                });
            }
        }
    }
}
