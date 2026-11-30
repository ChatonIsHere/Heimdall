using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Alta.Intelligence;
using Alta.Networking;
using Runeworks;
using UnityEngine;

namespace Heimdall;

// "The Bifrost": a hall of rainbow glass high over the town, a temporary place for admins. Opening it on a player takes
// everyone and everything near them up to it; once nobody has been in it for a while, it's taken away. Every game draws
// it (a placed Runeworks effect) and the server has its own floor and walls, so creatures and items stay on it too.
internal static class Hall
{
    private const string Key = "heimdall:bifrost";
    // How long it stays with nobody in it, and at least how long it stays after opening (arrivals take a moment).
    private const float EmptySeconds = 20f, OpenSeconds = 45f;
    // The radius of Runeworks' bifrost-hall at its normal size; wall pieces round it.
    public const float Radius = 9f;
    private const int Walls = 32;
    private static float _openedAt, _emptySince = -1f, _nextCheck;
    private static GameObject _floor;
    private static readonly Collider[] Found = new Collider[256];

    public static Vector3? Centre { get; private set; }

    // A hall left over from before a restart is gone.
    public static void Start() => Fx.Unplace(Key);

    // Opens it (if it isn't) and returns where its floor is.
    public static Vector3 Open()
    {
        if (Centre is { } open) return open;
        var at = Above();
        Fx.Place(Key, "bifrost-hall", at);
        _floor = Colliders(at);
        Centre = at;
        _openedAt = Time.realtimeSinceStartup;
        _emptySince = -1f;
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
        bool lift = Config.BifrostLift > 0f;
        Effects.Column(here, (Effects.RiseMs + Effects.LowerMs) / 1000f + 1f, radius / 2f);
        Effects.Scorch(here, radius / 2f);
        // Players are read now, on the ground, and carried up the column; the rest follow when they go.
        var players = Player.AllPlayers.OfType<Player>().Where(p => p.PlayerController != null && Inside(p.PlayerController.PlayerFeetPosition, here, radius)).ToList();
        Effects.Leave(players);
        if (lift) foreach (var p in players) Effects.Carry(p, up: true);
        await Task.Delay(lift ? Effects.RiseMs + 100 : 500);
        var things = Things(here, radius);
        foreach (var p in players)
            if (p.PlayerController != null) p.PlayerController.ForceTeleportTo(centre + Flat(p.PlayerController.PlayerFeetPosition - here) + Vector3.up);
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
        Effects.AfterTeleport(players, scorch: false, floor: centre.y);
        var names = string.Join(", ", players.Select(p => p.UserInfo.Username));
        return ($"Took {(names.Length > 0 ? names : "nobody")}{(things.Count > 0 ? $" and {things.Count} other thing(s)" : "")} up the Bifrost.", players);
    }

    public static bool IsHall(Vector3? at) => at != null && Centre != null && (at.Value - Centre.Value).sqrMagnitude < 1f;

    // Every couple of seconds: closes it once it's been empty long enough.
    public static void Tick()
    {
        if (Centre is not { } c || Time.realtimeSinceStartup < _nextCheck) return;
        _nextCheck = Time.realtimeSinceStartup + 2f;
        float now = Time.realtimeSinceStartup;
        bool someone = Player.AllPlayers.OfType<Player>().Any(p => p?.PlayerController != null && Inside(p.PlayerController.PlayerFeetPosition, c, Radius + 3f, 15f));
        if (someone || now - _openedAt < OpenSeconds)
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

    // The server's floor and walls, the same as the ones each game draws, for creatures and items.
    private static GameObject Colliders(Vector3 at)
    {
        // On "Ground", like the hall each game draws, so things rest on it.
        int ground = LayerMask.NameToLayer("Ground");
        var root = new GameObject("Heimdall Bifrost hall") { layer = ground >= 0 ? ground : 0 };
        root.transform.position = at;
        var floor = root.AddComponent<BoxCollider>();
        floor.size = new Vector3(2f * Radius, 0.4f, 2f * Radius);
        floor.center = new Vector3(0f, -0.2f, 0f);
        float width = 2f * Radius * Mathf.Sin(Mathf.PI / Walls) * 1.1f;
        for (int i = 0; i < Walls; i++)
        {
            float a = 2f * Mathf.PI * i / Walls;
            var wall = new GameObject("wall") { layer = root.layer };
            wall.transform.SetParent(root.transform, false);
            wall.transform.localPosition = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (Radius - 0.2f) + Vector3.up * 1.25f;
            wall.transform.localRotation = Quaternion.Euler(0f, -a * Mathf.Rad2Deg + 90f, 0f);
            wall.AddComponent<BoxCollider>().size = new Vector3(width, 2.5f, 0.3f);
        }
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
                if (Inside(t.position, centre, radius) && seen.Add(t)) list.Add((t, agent.Rigidbody, agent.GetComponentInParent<NetworkEntity>(), Flat(t.position - centre)));
                continue;
            }
            var body = c.attachedRigidbody;
            if (body == null || body.isKinematic) continue;
            var pickup = body.GetComponentInParent<Pickup>();
            var top = pickup?.CraftingPart?.GetTopLevel()?.Pickup ?? pickup;
            if (top == null || top.Entity == null || top.IsInteractedWith || top.IsDocked || top.Rigidbody == null) continue;
            if (Inside(top.transform.position, centre, radius) && seen.Add(top.transform))
                list.Add((top.transform, top.Rigidbody, top.Entity, Flat(top.transform.position - centre)));
        }
        return list;
    }

    private static bool Inside(Vector3 p, Vector3 centre, float radius, float height = 4f) =>
        Mathf.Abs(p.y - centre.y) <= height && new Vector2(p.x - centre.x, p.z - centre.z).sqrMagnitude <= radius * radius;

    // Sideways only, and kept inside the hall's walls.
    private static Vector3 Flat(Vector3 d) => Vector3.ClampMagnitude(new Vector3(d.x, 0f, d.z), Radius - 1.5f);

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
