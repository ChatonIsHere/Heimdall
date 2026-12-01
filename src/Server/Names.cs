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

    // The game's material for a name players use, or null.
    public static string Material(string said)
    {
        Load();
        return _materials.TryGetValue(Squash(said), out var m) ? m : null;
    }

    // The game's items (prefab names) for a name players use, or null.
    public static List<string> Items(string said)
    {
        Load();
        return _items.TryGetValue(Squash(said), out var list) ? list : null;
    }

    // Material names players use, for spotting one at the start of an item name ("valyum hammer head").
    public static IEnumerable<(string said, string material)> MaterialNames()
    {
        Load();
        return _spoken;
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
                foreach (var s in said.Where(s => !string.IsNullOrWhiteSpace(s)))
                {
                    _materials[Squash(s)] = game;
                    _spoken.Add((s, game));
                }
            }
            foreach (var item in json["items"] ?? new JArray())
            {
                var game = item["internal"]?.Select(t => (string)t).Where(t => !string.IsNullOrEmpty(t)).ToList();
                if (game == null || game.Count == 0) continue;
                var said = new List<string> { (string)item["wiki"] };
                said.AddRange(item["say"]?.Select(t => (string)t) ?? Enumerable.Empty<string>());
                foreach (var s in said.Where(s => !string.IsNullOrWhiteSpace(s))) _items[Squash(s)] = game;
            }
        }
        catch (Exception e)
        {
            Core.Log.Warning($"Couldn't read the item names players use: {e.Message}");
        }
    }

    private static string Squash(string s) => new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
