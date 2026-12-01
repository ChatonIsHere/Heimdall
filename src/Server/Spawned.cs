using System.Collections.Generic;
using System.Linq;
using Alta.Networking;
using UnityEngine;

namespace Heimdall;

// What Heimdall made and who it moved, for "undo that" and "clear up": only its own things, never the world's.
// In memory: a restart forgets it.
internal static class Spawned
{
    public sealed class Action
    {
        public List<NetworkEntity> Made = new();
        public Dictionary<Player, Vector3> From = new();
    }

    // Each speaker's last action, by user id.
    private static readonly Dictionary<int, Action> Last = new();
    private static readonly HashSet<NetworkEntity> Ours = new();

    public static void Made(Player speaker, IEnumerable<NetworkEntity> made)
    {
        var list = made.Where(e => e != null).ToList();
        if (list.Count == 0) return;
        Ours.UnionWith(list);
        Last[speaker.UserInfo.Identifier] = new Action { Made = list };
    }

    public static void Moved(Player speaker, IEnumerable<Player> who) =>
        Last[speaker.UserInfo.Identifier] = new Action
        {
            From = who.Where(p => p?.PlayerController != null).ToDictionary(p => p, p => p.PlayerController.PlayerFeetPosition + Vector3.up * 0.2f),
        };

    // The speaker's last action, taken off the list (null if there's none).
    public static Action Take(Player speaker)
    {
        if (!Last.TryGetValue(speaker.UserInfo.Identifier, out var a)) return null;
        Last.Remove(speaker.UserInfo.Identifier);
        return a;
    }

    // Removes them; returns how many were still there.
    public static int Remove(IEnumerable<NetworkEntity> things)
    {
        int n = 0;
        foreach (var e in things.ToList())
        {
            Ours.Remove(e);
            if (e == null || e.IsBeingDestroyed) continue;
            e.SceneDestroy();
            n++;
        }
        return n;
    }

    // Heimdall's things within radius of a spot, except what a player holds or carries on their body.
    public static int Clear(Vector3 centre, float radius)
    {
        Ours.RemoveWhere(e => e == null || e.IsBeingDestroyed);
        var near = Ours.Where(e => (e.transform.position - centre).sqrMagnitude <= radius * radius && !Carried(e)).ToList();
        return Remove(near);
    }

    private static bool Carried(NetworkEntity e)
    {
        var pickup = e.CommonPickup;
        if (pickup == null) return false;
        return pickup.IsInteractedWith || (pickup.Dock != null && pickup.Dock.IsOwnedByPlayer);
    }
}
