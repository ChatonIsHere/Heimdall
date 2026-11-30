using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Alta.Caves;
using Alta.Chunks;
using Alta.Forests;
using Newtonsoft.Json;
using UnityEngine;

namespace Heimdall;

// Skill shrines as places. A shrine only exists while its chunk is loaded and players can change its skill, so
// each one seen is remembered in UserData/Heimdall/shrines.json; `heimdall survey` loads the area to find the rest.
internal static class Shrines
{
    private sealed class Known
    {
        public string Path;
        public float X, Y, Z;    // the shrine
        public float Tx, Ty, Tz; // where to stand: in front of it
    }

    // Where the map puts the skill shrines, with the skill each starts with: found by `heimdall survey` on a fresh
    // world (29 Nov 2026), so every server knows them before its own shrines have been seen.
    private static readonly Known[] Placed =
    {
        new Known { Path = "Mining", X = -824.02f, Y = 180.52f, Z = -53.02f, Tx = -821.57f, Ty = 180.82f, Tz = -53.51f },
        new Known { Path = "Ranged", X = -831.51f, Y = 214.09f, Z = 377.60f, Tx = -833.80f, Ty = 214.39f, Tz = 376.59f },
        new Known { Path = "Forging", X = -643.96f, Y = 151.47f, Z = 27.56f, Tx = -641.49f, Ty = 151.77f, Tz = 27.93f },
        new Known { Path = "Woodcutting", X = -411.92f, Y = 164.13f, Z = 16.88f, Tx = -412.70f, Ty = 164.43f, Tz = 19.25f },
        new Known { Path = "Melee", X = -1402.96f, Y = 177.07f, Z = 168.75f, Tx = -1400.46f, Ty = 177.37f, Tz = 168.60f },
    };

    private static Dictionary<string, Known> _known;
    private static string File => System.IO.Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "shrines.json");

    // What players call each skill's shrine, besides the skill's own name.
    private static readonly Dictionary<ProgressionPath, string[]> Aliases = new()
    {
        [ProgressionPath.Forging] = new[] { "blacksmith", "blacksmithing", "smithing", "forge" },
        [ProgressionPath.Woodcutting] = new[] { "woodcutter", "lumberjack", "wood" },
        [ProgressionPath.Mining] = new[] { "miner", "mine" },
        [ProgressionPath.Chiseling] = new[] { "chisel", "stone", "mason" },
        [ProgressionPath.Cooking] = new[] { "cook", "chef", "kitchen" },
        [ProgressionPath.Melee] = new[] { "combat", "fighting", "sword" },
        [ProgressionPath.Ranged] = new[] { "archery", "archer", "bow" },
    };

    private static Dictionary<string, Known> Load()
    {
        if (_known != null) return _known;
        _known = new Dictionary<string, Known>();
        foreach (var k in Placed) _known[Key(new Vector3(k.X, k.Y, k.Z))] = k;
        try
        {
            if (System.IO.File.Exists(File))
                foreach (var k in JsonConvert.DeserializeObject<List<Known>>(System.IO.File.ReadAllText(File)) ?? new())
                    _known[Key(new Vector3(k.X, k.Y, k.Z))] = k;
        }
        catch (Exception e)
        {
            Core.Log.Warning($"Couldn't read {File}: {e.Message}");
        }
        return _known;
    }

    private static string Key(Vector3 p) => $"{Mathf.RoundToInt(p.x)},{Mathf.RoundToInt(p.y)},{Mathf.RoundToInt(p.z)}";

    // Records the shrines that are loaded now; true if anything new or changed.
    public static bool Scan()
    {
        var known = Load();
        bool changed = false;
        foreach (var shrine in UnityEngine.Object.FindObjectsOfType<SkillShrine>())
        {
            if (shrine == null || shrine.CurrentPath == ProgressionPath.DevDebug) continue;
            var t = shrine.transform;
            // In front of it: its forward, flattened (or its up, for a model turned on its side), 2.5 m out.
            var front = Vector3.ProjectOnPlane(t.forward, Vector3.up);
            if (front.sqrMagnitude < 0.01f) front = Vector3.ProjectOnPlane(t.up, Vector3.up);
            if (front.sqrMagnitude < 0.01f) front = Vector3.forward;
            var stand = t.position + front.normalized * 2.5f + Vector3.up * 0.3f;
            var key = Key(t.position);
            var path = shrine.CurrentPath.ToString();
            if (known.TryGetValue(key, out var k) && k.Path == path) continue;
            known[key] = new Known { Path = path, X = t.position.x, Y = t.position.y, Z = t.position.z, Tx = stand.x, Ty = stand.y, Tz = stand.z };
            changed = true;
        }
        if (changed)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(File));
            System.IO.File.WriteAllText(File, JsonConvert.SerializeObject(known.Values.ToList(), Formatting.Indented));
        }
        return changed;
    }

    // "Forging Shrine" (and "Forging Shrine 2" for a second one, nearest the spawn first), with aliases.
    public static IEnumerable<Place> Places()
    {
        var spawn = SpawnArea.InstanceMap.TryGetValue(SpawnAreaIdentifier.OriginalSpawnPoint, out var s) && s != null ? s.transform.position : Vector3.zero;
        foreach (var group in Load().Values.GroupBy(k => k.Path))
        {
            int n = 0;
            foreach (var k in group.OrderBy(k => Vector3.Distance(new Vector3(k.X, k.Y, k.Z), spawn)))
            {
                n++;
                var suffix = n > 1 ? $" {n}" : "";
                var aliases = Enum.TryParse(k.Path, out ProgressionPath p) && Aliases.TryGetValue(p, out var a)
                    ? a.Select(x => $"{x} shrine{suffix}").ToList() : new List<string>();
                yield return new Place
                {
                    Name = $"{k.Path} Shrine{suffix}", Kind = PlaceKind.Shrine, Position = new Vector3(k.Tx, k.Ty, k.Tz), Aliases = aliases,
                };
            }
        }
    }

    public static int Count => Load().Count;

    // A loaded cell the procedural forest covers. (An unloaded cell's forest list can't be read: the game's getter
    // throws, so the survey keeps away from the forest's entrance instead.)
    private static bool InForest(LocationChunk c)
    {
        try
        {
            return c.ProceduralStreamer is ForestChunk f && f.Forests != null && f.Forests.Any(x => x != null);
        }
        catch
        {
            return false;
        }
    }

    private static (int x, int y)? Cell(Chunk c)
    {
        var m = Regex.Match(c?.ChunkIdentifier ?? "", @"^Chunk (\d+)-(\d+)$");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
    }

    private static int Apart((int x, int y) a, (int x, int y) b) => Math.Max(Math.Abs(a.x - b.x), Math.Abs(a.y - b.y));

    // Loads the overworld cells ("Chunk x-y", about 60 m each) within `cells` of the spawn's cell and next to every
    // spawn area's, and every named chunk (buildings, the mining shrine), a few at a time, to find the shrines in them.
    // Keeps two cells away from the forest's entrance (loading forest builds it). Slow-ish; for an empty server.
    public static async Task<string> Survey(int cells)
    {
        // The position-to-chunk lookup is only built when something first needs it.
        LocationChunkHelper.EnsureChunkLookupIsSetup();
        var centres = SpawnArea.InstanceMap.Where(p => p.Value != null)
            .Select(p => (id: p.Key, cell: Cell(LocationChunkHelper.GetOverworldChunkAtPosition(p.Value.transform.position))))
            .Where(x => x.cell != null).ToList();
        var origin = centres.FirstOrDefault(x => x.id == SpawnAreaIdentifier.OriginalSpawnPoint).cell;
        var forest = centres.FirstOrDefault(x => x.id == SpawnAreaIdentifier.OutsideForest).cell;
        bool Near((int x, int y) c) =>
            !(forest is { } f && Apart(c, f) <= 2)
            && ((origin is { } o && Apart(c, o) <= cells) || centres.Any(s => s.id != SpawnAreaIdentifier.OutsideForest && Apart(c, s.cell.Value) <= 1));
        var chunks = LocationChunk.AllLocationChunks
            .Where(c => c != null && !c.IsLoaded && c.ProceduralStreamer is not CaveLayerStreamer && !InForest(c))
            .Where(c => Cell(c) is { } cell ? Near(cell) : c.ChunkRegion.ToString() is not ("overworld" or "caves"))
            .OrderBy(c => Cell(c) is { } cell && origin is { } o ? Apart(cell, o) : 0)
            .ToList();
        Core.Log.Msg($"Survey: spawn cell {origin}, {centres.Count} spawn areas placed, {chunks.Count} chunks to load.");
        int before = Count, loaded = 0;
        var started = DateTime.UtcNow;
        const int batch = 4;
        for (int i = 0; i < chunks.Count; i += batch)
        {
            var group = chunks.Skip(i).Take(batch).ToList();
            try
            {
                await Task.WhenAny(Task.WhenAll(group.Select(c => c.ForceLoad())), Task.Delay(30000));
                Scan();
                loaded += group.Count;
            }
            catch (Exception e)
            {
                Core.Log.Warning($"Survey: {e.Message}");
            }
            finally
            {
                foreach (var c in group) c.IsForceLoaded = false;
            }
            if (loaded % 40 == 0) Core.Log.Msg($"Survey: {loaded}/{chunks.Count} chunks, {Count} shrines so far.");
        }
        Scan();
        return $"Loaded {loaded} chunks in {(DateTime.UtcNow - started).TotalSeconds:F0} s. Shrines known: {Count} ({Count - before} new): "
            + string.Join(", ", Places().Select(p => p.Name));
    }
}
