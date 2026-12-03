using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Alta.Intelligence;
using Alta.Networking;
using Runeworks;
using UnityEngine;

namespace Heimdall;

// "The Bifrost": a long bridge of rainbow glass high over the town, a temporary place for admins. Opening it on a player
// takes everyone and everything near them up to it; once nobody has been on it for a while, it's taken away. Every game
// draws it (a placed Runeworks effect) and the server has its own floor and walls, so creatures and items stay on it too.
internal static class Hall
{
    private const string Key = "heimdall:bifrost";
    // How long it stays with nobody in it, and at least how long it stays after opening (arrivals take a moment).
    private const float EmptySeconds = 20f, OpenSeconds = 45f;
    // Runeworks' bifrost-bridge at its normal size, running north and south (yaw 0).
    private const float HalfWidth = 4f, HalfLength = 60f, WallHeight = 2.5f;
    // Without an admin or a keeper on it: it waits SettleSeconds after opening, counts a keeper for KeepSeconds after
    // their last call, then warns and sends everyone back WarnSeconds later.
    private const float SettleSeconds = 10f, KeepSeconds = 6f, WarnSeconds = 15f;
    private static float _openedAt, _emptySince = -1f, _nextCheck, _keptAt = -100f, _warnedAt = -1f;
    private static GameObject _floor;
    private static readonly Collider[] Found = new Collider[256];

    public static Vector3? Centre { get; private set; }

    // Where each player was (by user id) when the Bifrost last took them up, to send them back.
    public static readonly Dictionary<int, Vector3> Before = new();

    // A bridge left over from before a restart is gone.
    public static void Start() => Fx.Unplace(Key);

    // Opens it (if it isn't) and returns where its floor is.
    public static Vector3 Open()
    {
        // Already open: it counts as opened again, so it can't close on its empty time before the new arrivals land.
        if (Centre is { } open)
        {
            _openedAt = Time.realtimeSinceStartup;
            _emptySince = -1f;
            return open;
        }
        var at = Above();
        _where = at;
        Fx.Place(Key, "bifrost-bridge", at);
        _floor = Colliders(at);
        Centre = at;
        _openedAt = Time.realtimeSinceStartup;
        _emptySince = _warnedAt = -1f;
        _keptAt = -100f;
        Core.Log.Msg($"The Bifrost is open at {at.x:F0}, {at.y:F0}, {at.z:F0}.");
        return at;
    }

    // Opens it on a player: players, creatures and loose items within BifrostRadius of them go up, each keeping its
    // place. Returns what to say and the players taken.
    public static async Task<(string text, List<Player> taken)> Take(Player target)
    {
        var pc = target.PlayerController;
        if (pc == null) return ($"{target.UserInfo.Username} has no body.", new List<Player>());
        var centre = Open();
        var here = pc.PlayerFeetPosition;
        float radius = Config.BifrostRadius;
        bool lift = Config.BifrostLift > 0f && !IsOn(here);
        Effects.Column(here, (Effects.BuildMs + Effects.RiseMs) / 1000f + 1f, radius / 2f);
        Effects.Scorch(here, radius / 2f);
        // Players are read now and float up off the ground, then appear on the bridge; the rest follow when they go.
        var players = Player.AllPlayers.OfType<Player>().Where(p => p.PlayerController != null && Inside(p.PlayerController.PlayerFeetPosition, here, radius)).ToList();
        foreach (var p in players) Before[p.UserInfo.Identifier] = p.PlayerController.PlayerFeetPosition + Vector3.up * 0.2f;
        Effects.Leave(players);
        // The column first, then up off the ground a second later.
        await Task.Delay(Effects.BuildMs);
        if (lift) foreach (var p in players) Effects.Carry(p, up: true);
        await Task.Delay(lift ? Effects.RiseMs + 100 : 500);
        var things = Things(here, radius);
        foreach (var p in players)
            if (p.PlayerController != null) p.PlayerController.ForceTeleportTo(centre + OnBridge(p.PlayerController.PlayerFeetPosition - here) + Vector3.up);
        foreach (var (root, body, entity, offset) in things)
        {
            if (root == null) continue;
            var to = centre + offset + Vector3.up * 0.5f;
            root.position = to;
            if (body != null)
            {
                body.position = to;
                body.velocity = Vector3.zero;
            }
            entity?.ForcePositionSync();
        }
        Effects.AfterTeleport(players);
        // Their games can aim from up here to go down.
        foreach (var p in players)
            Wire.SendTo(p, new Frame { Kind = (uint)FrameKind.Bridge, On = true, Text = centre.y.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) });
        var names = string.Join(", ", players.Select(p => p.UserInfo.Username));
        return ($"Took {(names.Length > 0 ? names : "nobody")}{(things.Count > 0 ? $" and {things.Count} other thing(s)" : "")} up to the Bifrost bridge.", players);
    }

    // From the bridge, pointed and pulled the trigger: everyone on the bridge near them goes, each keeping their place,
    // down to that spot ("x y z"), or each back to where the Bifrost took them from ("back"). Players only: things
    // would drop through ground the server hasn't loaded.
    public static async void Down(Player p, string text)
    {
        var pc = p.PlayerController;
        if (pc == null || !IsOn(pc.PlayerFeetPosition)) return;
        var here = pc.PlayerFeetPosition;
        var group = Player.AllPlayers.OfType<Player>()
            .Where(q => q.PlayerController != null && IsOn(q.PlayerController.PlayerFeetPosition) && Inside(q.PlayerController.PlayerFeetPosition, here, Config.BifrostRadius))
            .ToList();
        var to = new Dictionary<Player, Vector3>();
        if (text == "back")
        {
            foreach (var q in group)
                if (Before.TryGetValue(q.UserInfo.Identifier, out var from)) to[q] = from;
        }
        else
        {
            var parts = (text ?? "").Split(' ');
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (parts.Length != 3 || !float.TryParse(parts[0], System.Globalization.NumberStyles.Float, inv, out float x)
                || !float.TryParse(parts[1], System.Globalization.NumberStyles.Float, inv, out float y)
                || !float.TryParse(parts[2], System.Globalization.NumberStyles.Float, inv, out float z)) return;
            var spot = new Vector3(x, y + 0.2f, z);
            foreach (var q in group) to[q] = spot + Vector3.ClampMagnitude(Vector3.ProjectOnPlane(q.PlayerController.PlayerFeetPosition - here, Vector3.up), Config.BifrostRadius);
        }
        if (to.Count == 0) return;
        Core.Log.Msg($"{p.UserInfo.Username} took {string.Join(", ", to.Keys.Select(q => q.UserInfo.Username))} down the Bifrost{(text == "back" ? " back where they were" : "")}.");
        var going = to.Keys.ToList();
        Spawned.Moved(p, going);
        await Effects.BeforeTeleport(going, q => to.TryGetValue(q, out var d) ? d : null);
        foreach (var kv in to)
            if (kv.Key.PlayerController != null) kv.Key.PlayerController.ForceTeleportTo(kv.Value);
    }

    // For other mods (Mjolnir's Hofund): "closed", or "open x y z halfWidth halfLength".
    public static string Status()
    {
        if (Centre is not { } c) return "closed";
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return string.Format(inv, "open {0:F2} {1:F2} {2:F2} {3:F2} {4:F2}", c.x, c.y, c.z, HalfWidth, HalfLength);
    }

    private static List<Player> OnBridgeNow() =>
        Player.AllPlayers.OfType<Player>().Where(p => p?.PlayerController != null && IsOn(p.PlayerController.PlayerFeetPosition)).ToList();

    // Everyone on the bridge down to the point: the first on it, the rest in rings 1.5 m apart within spread, each on the ground.
    public static string Send(Vector3 point, float spread)
    {
        if (Centre == null) return "the Bifrost isn't open";
        var going = OnBridgeNow();
        if (going.Count == 0) return "nobody on the bridge";
        var spots = new List<Vector3> { point };
        for (float r = 1.5f; r <= Mathf.Max(spread, 1.5f); r += 1.5f)
        {
            int n = Mathf.FloorToInt(2f * Mathf.PI * r / 1.5f);
            for (int i = 0; i < n; i++) spots.Add(point + Quaternion.Euler(0f, 360f * i / n, 0f) * Vector3.forward * r);
        }
        var to = new Dictionary<Player, Vector3>();
        for (int i = 0; i < going.Count; i++)
        {
            var s = spots[i % spots.Count];
            float y = Spot.Ground(new Vector3(s.x, point.y + 1.5f, s.z), out float g) ? g : point.y;
            to[going[i]] = new Vector3(s.x, y + 0.2f, s.z);
        }
        return Go(to, "down the Bifrost");
    }

    // Everyone on the bridge back where the Bifrost took them from (the ground below, for anyone it didn't take).
    public static string Back()
    {
        if (Centre == null) return "the Bifrost isn't open";
        var going = OnBridgeNow();
        if (going.Count == 0) return "nobody on the bridge";
        var to = going.ToDictionary(p => p, p => Before.TryGetValue(p.UserInfo.Identifier, out var from) ? from : Below(p.PlayerController.PlayerFeetPosition));
        return Go(to, "back down the Bifrost");
    }

    private static string Go(Dictionary<Player, Vector3> to, string how)
    {
        var names = string.Join(", ", to.Keys.Select(p => p.UserInfo.Username));
        Core.Log.Msg($"Sent {names} {how}.");
        Teleport(to);
        return $"Sent {names} {how}.";
    }

    private static async void Teleport(Dictionary<Player, Vector3> to)
    {
        await Effects.BeforeTeleport(to.Keys.ToList(), p => to.TryGetValue(p, out var d) ? d : null);
        foreach (var kv in to)
            if (kv.Key.PlayerController != null) kv.Key.PlayerController.ForceTeleportTo(kv.Value);
    }

    private static Vector3 Below(Vector3 feet)
    {
        float y = Spot.Ground(feet - Vector3.up * 20f, out float g) ? g : feet.y - Config.BifrostHeight;
        return new Vector3(feet.x, y + 0.5f, feet.z);
    }

    // A keeper (a Hofund holder, from Mjolnir) is on the bridge: it doesn't send people back while one keeps calling.
    public static string Keep(Player p)
    {
        if (Centre == null) return "the Bifrost isn't open";
        if (p.PlayerController == null || !IsOn(p.PlayerController.PlayerFeetPosition)) return $"{p.UserInfo.Username} isn't on the bridge";
        _keptAt = Time.realtimeSinceStartup;
        return $"{p.UserInfo.Username} keeps the Bifrost";
    }

    // With nobody to keep it (no admin, no keeper lately) the bridge warns, then sends everyone back.
    private static void Unkept(List<Player> on, float now)
    {
        bool unkept = on.Count > 0 && now - _openedAt >= SettleSeconds && now - _keptAt > KeepSeconds && !on.Any(Access.Allowed);
        if (!unkept)
        {
            _warnedAt = -1f;
            return;
        }
        if (_warnedAt < 0f)
        {
            _warnedAt = now;
            Announce.Say(on, $"The Bifrost has no keeper. In {WarnSeconds:F0} seconds it sends you back.");
        }
        else if (now - _warnedAt >= WarnSeconds)
        {
            // Counted as kept for a moment, so nobody is warned again while they're still going.
            _warnedAt = -1f;
            _keptAt = now;
            Back();
        }
    }

    // On the open bridge (or just off its edges).
    public static bool IsOn(Vector3 feet) => Centre is { } c && OnIt(feet, c);

    public static bool IsHall(Vector3? at) => at != null && Centre != null && (at.Value - Centre.Value).sqrMagnitude < 1f;

    // Every couple of seconds: closes it once it's been empty long enough, or, while it's closed, puts anyone found where
    // it was (they left on it and came back) down on the ground.
    public static void Tick()
    {
        if (Time.realtimeSinceStartup < _nextCheck) return;
        _nextCheck = Time.realtimeSinceStartup + 2f;
        if (Centre is not { } c)
        {
            Stranded();
            return;
        }
        float now = Time.realtimeSinceStartup;
        var on = OnBridgeNow();
        Unkept(on, now);
        if (on.Count > 0 || now - _openedAt < OpenSeconds)
        {
            _emptySince = -1f;
            return;
        }
        if (_emptySince < 0f) _emptySince = now;
        else if (now - _emptySince >= EmptySeconds) Close("nobody was in it");
    }

    public static void Close(string why)
    {
        if (Centre == null) return;
        Fx.Unplace(Key);
        if (_floor != null) Object.Destroy(_floor);
        _floor = null;
        Centre = null;
        Core.Log.Msg($"The Bifrost closed: {why}.");
    }

    private static Vector3? _where;

    private static void Stranded()
    {
        if (!Player.AllPlayers.OfType<Player>().Any(p => p?.PlayerController != null)) return;
        _where ??= Above();
        foreach (var p in Player.AllPlayers.OfType<Player>())
        {
            var pc = p?.PlayerController;
            if (pc == null || !OnIt(pc.PlayerFeetPosition, _where.Value)) continue;
            pc.ForceTeleportTo(Below(pc.PlayerFeetPosition));
            Core.Log.Msg($"Put {p.UserInfo.Username} down from where the Bifrost was.");
        }
    }

    // The server's floor and walls, the same as the ones each game draws, for creatures and items.
    private static GameObject Colliders(Vector3 at)
    {
        // On "Ground", like the bridge each game draws, so things rest on it.
        int ground = LayerMask.NameToLayer("Ground");
        var root = new GameObject("Heimdall Bifrost bridge") { layer = ground >= 0 ? ground : 0 };
        root.transform.position = at;
        void Box(Vector3 centre, Vector3 size)
        {
            var box = root.AddComponent<BoxCollider>();
            box.center = centre;
            box.size = size;
        }
        Box(new Vector3(0f, -0.2f, 0f), new Vector3(2f * HalfWidth, 0.4f, 2f * HalfLength));
        Box(new Vector3(-HalfWidth + 0.15f, WallHeight / 2f, 0f), new Vector3(0.3f, WallHeight, 2f * HalfLength));
        Box(new Vector3(HalfWidth - 0.15f, WallHeight / 2f, 0f), new Vector3(0.3f, WallHeight, 2f * HalfLength));
        Box(new Vector3(0f, WallHeight / 2f, -HalfLength + 0.15f), new Vector3(2f * HalfWidth, WallHeight, 0.3f));
        Box(new Vector3(0f, WallHeight / 2f, HalfLength - 0.15f), new Vector3(2f * HalfWidth, WallHeight, 0.3f));
        return root;
    }

    // Creatures and loose items (not held, docked or fixed) in the circle, with where each is from its middle.
    private static List<(Transform root, Rigidbody body, NetworkEntity entity, Vector3 offset)> Things(Vector3 centre, float radius)
    {
        var list = new List<(Transform, Rigidbody, NetworkEntity, Vector3)>();
        var seen = new HashSet<Transform>();
        int n = Physics.OverlapSphereNonAlloc(centre, radius + 1f, Found, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = Found[i];
            Found[i] = null;
            if (c == null || c.GetComponentInParent<PlayerController>() != null) continue;
            var agent = c.GetComponentInParent<Agent>();
            if (agent != null)
            {
                var t = agent.Rigidbody != null ? agent.Rigidbody.transform : agent.transform;
                if (Inside(t.position, centre, radius) && seen.Add(t)) list.Add((t, agent.Rigidbody, agent.GetComponentInParent<NetworkEntity>(), OnBridge(t.position - centre)));
                continue;
            }
            var body = c.attachedRigidbody;
            if (body == null || body.isKinematic) continue;
            var pickup = body.GetComponentInParent<Pickup>();
            var top = pickup?.CraftingPart?.GetTopLevel()?.Pickup ?? pickup;
            if (top == null || top.Entity == null || top.IsInteractedWith || top.IsDocked || top.Rigidbody == null) continue;
            if (Inside(top.transform.position, centre, radius) && seen.Add(top.transform))
                list.Add((top.transform, top.Rigidbody, top.Entity, OnBridge(top.transform.position - centre)));
        }
        return list;
    }

    private static bool Inside(Vector3 p, Vector3 centre, float radius, float height = 4f) =>
        Mathf.Abs(p.y - centre.y) <= height && new Vector2(p.x - centre.x, p.z - centre.z).sqrMagnitude <= radius * radius;

    // Sideways only, and kept inside the bridge's walls.
    private static Vector3 OnBridge(Vector3 d) =>
        new(Mathf.Clamp(d.x, 1f - HalfWidth, HalfWidth - 1f), 0f, Mathf.Clamp(d.z, 2f - HalfLength, HalfLength - 2f));

    // On the bridge, or just off its edges (falling off counts as gone once they're well below it).
    private static bool OnIt(Vector3 p, Vector3 c) =>
        Mathf.Abs(p.y - c.y) <= 15f && Mathf.Abs(p.x - c.x) <= HalfWidth + 3f && Mathf.Abs(p.z - c.z) <= HalfLength + 3f;

    // Over the town (the first spawn area named for one, else the first spawn area), BifrostHeight above the ground.
    private static Vector3 Above()
    {
        var spawns = Places.All().Where(p => p.Kind == PlaceKind.SpawnArea).ToList();
        var town = spawns.FirstOrDefault(p => p.Name.IndexOf("town", System.StringComparison.OrdinalIgnoreCase) >= 0) ?? spawns.FirstOrDefault();
        var at = town?.Position ?? Vector3.zero;
        float ground = Spot.Ground(at + Vector3.up * 50f, out float y) ? y : at.y;
        return new Vector3(at.x, ground + Config.BifrostHeight, at.z);
    }
}
