using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Heimdall;

// What players and the wiki (townshiptale.wiki.gg) call items and materials where it differs from the game's own names
// ("valyum" for Evinon Steel Alloy, "medium metal handle" for Handle Medium Cool). From names.json, built into the mod.
internal static class Names
{
    private static Dictionary<string, string> _materials;
    private static Dictionary<string, List<string>> _items;
    private static Dictionary<string, string> _wikiOf;
    private static List<(string said, string material)> _spoken;
    private static List<string> _itemLines;

    // Every item name players use, a line each: "Valyan Ingot (valyan ingot, valyum ingot) = Evinon Steel Ingot".
    public static List<string> ItemLines()
    {
        Load();
        return _itemLines;
    }

    // The game's material for a name players use, or null.
    public static string Material(string said)
    {
        Load();
        return _materials.TryGetValue(Key(said), out var m) ? m : null;
    }

    // The game's items (prefab names) for a name players use, or null.
    public static List<string> Items(string said)
    {
        Load();
        return _items.TryGetValue(Key(said), out var list) ? list : null;
    }

    // Material names players use, for spotting one at the start of an item name ("valyum hammer head").
    public static IEnumerable<(string said, string material)> MaterialNames()
    {
        Load();
        return _spoken;
    }

    // The names players use for materials, for the prompt: "Valyan (heard as Valyrian, valium) = Evinon Steel Alloy, ...".
    public static string Spoken()
    {
        Load();
        return string.Join(", ", _spoken.GroupBy(x => x.material).Select(g =>
        {
            var said = g.Select(x => x.said).Where(x => !x.Equals(g.Key, StringComparison.OrdinalIgnoreCase) && !g.Key.StartsWith(x, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return said.Count == 0 ? null : $"{said[0]}{(said.Count > 1 ? $" (or {string.Join(", ", said.Skip(1))})" : "")} = {g.Key}";
        }).Where(x => x != null));
    }

    // The name players use for a game material, if it's different ("Valyum" for Evinon Steel Alloy), else null.
    public static string WikiName(string material)
    {
        Load();
        return _wikiOf.TryGetValue(material, out var w) ? w : null;
    }

    private static void Load()
    {
        if (_items != null) return;
        _materials = new Dictionary<string, string>();
        _items = new Dictionary<string, List<string>>();
        _wikiOf = new Dictionary<string, string>();
        _spoken = new List<(string, string)>();
        _itemLines = new List<string>();
        try
        {
            using var stream = typeof(Names).Assembly.GetManifestResourceStream("Heimdall.names.json");
            if (stream == null) return;
            var json = JObject.Parse(new StreamReader(stream).ReadToEnd());
            foreach (var m in json["materials"] ?? new JArray())
            {
                string wiki = (string)m["wiki"], game = (string)m["internal"];
                if (string.IsNullOrEmpty(wiki) || string.IsNullOrEmpty(game)) continue;
                _wikiOf[game] = wiki;
                var said = new List<string> { wiki };
                said.AddRange(m["say"]?.Select(t => (string)t) ?? Enumerable.Empty<string>());
                // "Evinon Steel" for Evinon Steel Alloy.
                if (game.EndsWith(" Alloy")) said.Add(game.Substring(0, game.Length - 6));
                foreach (var s in said.Where(s => !string.IsNullOrWhiteSpace(s)))
                {
                    _materials[Key(s)] = game;
                    _spoken.Add((s, game));
                }
            }
            foreach (var item in json["items"] ?? new JArray())
            {
                var game = item["internal"]?.Select(t => (string)t).Where(t => !string.IsNullOrEmpty(t)).ToList();
                if (game == null || game.Count == 0) continue;
                var said = new List<string> { (string)item["wiki"] };
                said.AddRange(item["say"]?.Select(t => (string)t) ?? Enumerable.Empty<string>());
                foreach (var s in said.Where(s => !string.IsNullOrWhiteSpace(s))) _items[Key(s)] = game;
                var also = said.Skip(1).Where(s => !s.Equals(said[0], StringComparison.OrdinalIgnoreCase)).ToList();
                _itemLines.Add($"{said[0]}{(also.Count > 0 ? $" ({string.Join(", ", also)})" : "")} = {string.Join(" or ", game)}");
            }
        }
        catch (Exception e)
        {
            Core.Log.Warning($"Couldn't read the item names players use: {e.Message}");
        }
    }

    // Letters and digits of each word, ignoring case and a plural s ("Valyan ingots" finds "valyan ingot").
    private static string Key(string s) => string.Concat((s ?? "").ToLowerInvariant().Split(' ', '-', ',')
        .Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()))
        .Select(w => w.Length > 3 && w.EndsWith("s") && !w.EndsWith("ss") ? w.Substring(0, w.Length - 1) : w));
}
