using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Caves;
using Alta.Chunks;
using Alta.Forests;
using Alta.StatSystem;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Heimdall;

// What the assistant can see: who's online and where.
internal static class World
{
    public static IEnumerable<Player> Online =>
        Player.AllPlayers.OfType<Player>().Where(p => p != null && p.UserInfo != null);

    // "cave layer 12", "the forest", "the overworld", or why it can't tell. Layer is -1 outside the caves.
    public static string Where(Player player, out int layer)
    {
        layer = -1;
        var body = player.PlayerController;
        if (body == null) return "no body (joining, dead or in the character screen)";
        var feet = body.PlayerFeetPosition;
        var chunk = player.ChunkManager?.Chunk ?? LocationChunkHelper.GetBestContaining(feet);
        if (chunk == null) return "outside every chunk";
        var area = Runeworks.Spot.Area(feet, out layer, chunk);
        return area.StartsWith("cave") ? area : area.Length > 0 ? "the " + area : $"chunk {chunk.name}";
    }

    public static Vector3? Feet(Player p) => p?.PlayerController != null ? p.PlayerController.PlayerFeetPosition : null;

    public static JObject Describe(Player p, Player from)
    {
        var o = new JObject
        {
            ["name"] = p.UserInfo.Username,
            ["id"] = p.UserInfo.Identifier,
            ["where"] = Where(p, out int layer),
        };
        if (Downed.State(p) is { } state) o["state"] = state;
        if (layer >= 0) o["cave_layer"] = layer;
        if (Feet(p) is { } at)
        {
            o["position"] = new JArray(Math.Round(at.x, 1), Math.Round(at.y, 1), Math.Round(at.z, 1));
            if (p != from && Feet(from) is { } mine) o["distance_m"] = Math.Round(Vector3.Distance(at, mine));
            if (from != null && InGroup(p, from)) o["with_you"] = true;
            if (Places.Nearest(at, out float d) is { } near) o["near"] = $"{near.Name}, {d:F0} m away";
            var stats = p.PlayerController.Health?.StatManager;
            if (stats != null)
            {
                foreach (var name in new[] { "health", "hunger", "fullness" })
                    if (stats.GetStat(name, out Stat s)) o[name] = Math.Round(s.Value, 2);
            }
        }
        var roles = Access.RolesOf(p.UserInfo.Username);
        if (roles.Count > 0) o["roles"] = new JArray(roles);
        if (p == from) o["is_you"] = true;
        return o;
    }

    // Names, ids, "me" and "everyone" to online players.
    public static List<Player> Resolve(IEnumerable<string> who, Player me, List<string> unknown, IReadOnlyList<Player> pointed = null)
    {
        var found = new List<Player>();
        foreach (var raw in who)
        {
            var w = (raw ?? "").Trim();
            if (w.Length == 0) continue;
            var lower = w.ToLowerInvariant();
            if (lower is "me" or "myself" or "self" or "i") found.Add(me);
            else if (lower is "pointed" or "that" or "him" or "her" or "that guy" or "this")
            {
                if (pointed is { Count: 1 }) found.Add(pointed[0]);
                else if (pointed is { Count: > 1 })
                    unknown.Add($"the one they point at, because several are in the cone ({string.Join(", ", pointed.Select(p => p.UserInfo.Username))}): offer them with choose and use the name they pick");
                else unknown.Add("the one they point at: they weren't pointing or looking at a player, so ask who");
            }
            else if (lower is "everyone" or "all" or "*") found.AddRange(Online);
            else if (lower is "us" or "we" or "group" or "nearby" or "here" or "everyone here" or "everyone near me")
                found.AddRange(Online.Where(p => InGroup(p, me)));
            else if (Find(w) is { } p) found.Add(p);
            else unknown.Add(w);
        }
        return found.Where(p => p != null).Distinct().ToList();
    }

    // The speaker's group: them, and everyone within Config.GroupRadius in the same area (a cave layer below
    // the same spot doesn't count).
    public static bool InGroup(Player p, Player speaker)
    {
        if (p == speaker) return true;
        if (Feet(p) is not { } a || Feet(speaker) is not { } b) return false;
        return Vector3.Distance(a, b) <= Config.GroupRadius && Where(p, out _) == Where(speaker, out _);
    }

    public static Player Find(string nameOrId)
    {
        var w = (nameOrId ?? "").Trim();
        if (int.TryParse(w, out int id)) return Online.FirstOrDefault(p => p.UserInfo.Identifier == id);
        string Squash(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        var key = Squash(w);
        return Online.FirstOrDefault(p => Squash(p.UserInfo.Username) == key)
            ?? Online.FirstOrDefault(p => key.Length >= 3 && Squash(p.UserInfo.Username).Contains(key));
    }
}
