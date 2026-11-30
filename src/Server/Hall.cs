using System.Linq;
using Runeworks;
using UnityEngine;

namespace Heimdall;

// "The Bifrost": a hall of rainbow glass high over the town, a temporary place for admins to gather. Heimdall opens
// it and carries players up to it; once nobody has been in it for a while, it's taken away. It's a placed Runeworks
// effect, so every player's game draws it (from above only) and can stand on it.
internal static class Hall
{
    private const string Key = "heimdall:bifrost";
    // How long it stays with nobody in it, and at least how long it stays after opening (arrivals take a moment).
    private const float EmptySeconds = 20f, OpenSeconds = 45f;
    // The radius of Runeworks' bifrost-hall at its normal size.
    public const float Radius = 9f;
    private static float _openedAt, _emptySince = -1f, _nextCheck;

    public static Vector3? Centre { get; private set; }

    // A hall left over from before a restart is gone.
    public static void Start() => Fx.Unplace(Key);

    // Opens it (if it isn't) and returns where its floor is.
    public static Vector3 Open()
    {
        if (Centre is { } open) return open;
        var at = Above();
        Fx.Place(Key, "bifrost-hall", at);
        Centre = at;
        _openedAt = Time.realtimeSinceStartup;
        _emptySince = -1f;
        Core.Log.Msg($"The Bifrost is open at {at.x:F0}, {at.y:F0}, {at.z:F0}.");
        return at;
    }

    public static bool IsHall(Vector3? at) => at != null && Centre != null && (at.Value - Centre.Value).sqrMagnitude < 1f;

    // Every couple of seconds: closes it once it's been empty long enough.
    public static void Tick()
    {
        if (Centre is not { } c || Time.realtimeSinceStartup < _nextCheck) return;
        _nextCheck = Time.realtimeSinceStartup + 2f;
        float now = Time.realtimeSinceStartup;
        bool someone = Player.AllPlayers.OfType<Player>().Any(p => p?.PlayerController != null && In(p.PlayerController.PlayerFeetPosition, c));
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
        Centre = null;
        Core.Log.Msg($"The Bifrost closed: {why}.");
    }

    private static bool In(Vector3 feet, Vector3 c) =>
        new Vector2(feet.x - c.x, feet.z - c.z).sqrMagnitude <= (Radius + 3f) * (Radius + 3f) && Mathf.Abs(feet.y - c.y) < 15f;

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
