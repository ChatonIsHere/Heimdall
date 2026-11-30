using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Alta.Map;
using Newtonsoft.Json;
using UnityEngine;

namespace Heimdall;

internal enum PlaceKind { Saved, SpawnArea, Landmark, Shrine }

internal sealed class Place
{
    public string Name;
    public PlaceKind Kind;
    public Vector3 Position;
    public SpawnAreaIdentifier Area; // For spawn areas: teleports go through the game's own spawn points.
    public List<string> Aliases = new(); // Other names it answers to ("blacksmith shrine").
}

// Named places: ones admins saved (UserData/Heimdall/places.json), the game's spawn areas and the map's landmarks.
internal static class Places
{
    private sealed class Saved
    {
        public string Name;
        public float X, Y, Z;
        public string By;
    }

    private static List<Saved> _saved = new();
    private static string File => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "places.json");

    // Spawn areas that aren't somewhere to go.
    private static readonly HashSet<SpawnAreaIdentifier> Skip = new()
    {
        SpawnAreaIdentifier.RespawnPoint, SpawnAreaIdentifier.FinishRecustomization, SpawnAreaIdentifier.TestingArea,
        SpawnAreaIdentifier.Home, SpawnAreaIdentifier.Default,
        // The shrines themselves are places (Shrines), named by their current skill.
        SpawnAreaIdentifier.ArcheryShrine, SpawnAreaIdentifier.WoodcuttingShrine, SpawnAreaIdentifier.MeleeShrine,
    };

    public static void Load()
    {
        try
        {
            if (System.IO.File.Exists(File)) _saved = JsonConvert.DeserializeObject<List<Saved>>(System.IO.File.ReadAllText(File)) ?? new();
        }
        catch (Exception e)
        {
            Core.Log.Warning($"Couldn't read {File}: {e.Message}. Starting with no saved places.");
        }
    }

    private static void Write()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File));
        System.IO.File.WriteAllText(File, JsonConvert.SerializeObject(_saved, Formatting.Indented));
    }

    public static List<Place> All()
    {
        if (_all == null || UnityEngine.Time.realtimeSinceStartup > _allUntil)
        {
            _all = Build();
            _allUntil = UnityEngine.Time.realtimeSinceStartup + 5f;
        }
        return _all;
    }

    private static List<Place> Build()
{
        var all = _saved.Select(s => new Place { Name = s.Name, Kind = PlaceKind.Saved, Position = new Vector3(s.X, s.Y, s.Z) }).ToList();
        foreach (var pair in SpawnArea.InstanceMap)
        {
            if (pair.Value == null || Skip.Contains(pair.Key)) continue;
            all.Add(new Place { Name = Spaced(pair.Key.ToString()), Kind = PlaceKind.SpawnArea, Position = pair.Value.transform.position, Area = pair.Key });
        }
        all.AddRange(Shrines.Places());
        foreach (var landmark in UnityEngine.Object.FindObjectsOfType<Landmark>())
        {
            if (landmark == null || landmark is PlayerLandmark || landmark is MovingLandmark) continue;
            all.Add(new Place { Name = Clean(landmark.name), Kind = PlaceKind.Landmark, Position = landmark.transform.position });
        }
        return all;
    }

    // All() scans the scene for landmarks: kept a few seconds, so one question describing every player scans once.
    private static List<Place> _all;
    private static float _allUntil;

    public static void Save(string name, Vector3 at, string by)
    {
        _all = null;
        _saved.RemoveAll(s => Same(s.Name, name));
        _saved.Add(new Saved { Name = name.Trim(), X = at.x, Y = at.y, Z = at.z, By = by });
        Write();
    }

    public static bool Forget(string name)
    {
        _all = null;
        int n = _saved.RemoveAll(s => Same(s.Name, name));
        if (n > 0) Write();
        return n > 0;
    }

    // The place a spoken name means: an exact match first, then one containing the other, ignoring case, "the",
    // apostrophes and plurals ("the blacksmith's" finds "Blacksmith").
    public static Place Find(string name)
    {
        var key = Key(name);
        if (key.Length == 0) return null;
        var all = All();
        var names = all.SelectMany(p => new[] { p.Name }.Concat(p.Aliases).Select(n => (place: p, key: Key(n)))).ToList();
        return names.FirstOrDefault(n => n.key == key).place
            ?? names.Where(n => n.key.Contains(key) || key.Contains(n.key)).OrderBy(n => Math.Abs(n.key.Length - key.Length)).FirstOrDefault().place;
    }

    public static Place Nearest(Vector3 at, out float distance)
    {
        Place best = null;
        distance = float.MaxValue;
        foreach (var p in All())
        {
            float d = Vector3.Distance(p.Position, at);
            if (d < distance)
            {
                distance = d;
                best = p;
            }
        }
        return best;
    }

    private static bool Same(string a, string b) => Key(a) == Key(b);

    private static string Key(string s)
    {
        s = Regex.Replace((s ?? "").ToLowerInvariant(), @"['’`]s\b|['’`]", "");
        s = Regex.Replace(s, @"\b(the|a|an)\b", " ");
        s = Regex.Replace(s, @"[^a-z0-9]+", "");
        return s.EndsWith("s") && s.Length > 3 ? s.Substring(0, s.Length - 1) : s;
    }

    // "OutsideCave" -> "Outside Cave".
    private static string Spaced(string s) => Regex.Replace(s, @"(?<=[a-z])(?=[A-Z0-9])", " ");

    // "Blacksmith Landmark (Clone)" -> "Blacksmith Landmark".
    private static string Clean(string s) => Regex.Replace(s ?? "", @"\s*\(.*?\)\s*", " ").Trim();

    public static string Describe(Place p) => $"{p.Name} ({p.Kind.ToString().ToLowerInvariant()})";
}
