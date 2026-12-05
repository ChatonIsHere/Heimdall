using System;
using System.Collections.Generic;
using System.Linq;
using Alta;
using Alta.Networking;
using UnityEngine;

namespace Heimdall;

// What can be given: every prefab that can be spawned through commands and held, by its name, and the materials
// parts can be made of. The model gets the whole list in its prompt, so it picks "Rod Medium" for "a medium rod"
// itself; Find is the fallback for names it gets wrong.
internal static class Items
{
    private static List<NetworkPrefab> _all;

    public static List<NetworkPrefab> All => _all ??= PrefabManager.AllPrefabs
        .Where(p => p != null && p.CanBeSpawnedThroughCommand && p.GetComponentInChildren<Pickup>(true) != null)
        .OrderBy(p => p.name).ToList();

    private static List<NetworkPrefab> _creatures;

    // Creatures that can be spawned through commands: anything with an AI.
    public static List<NetworkPrefab> Creatures => _creatures ??= PrefabManager.AllPrefabs
        .Where(p => p != null && p.CanBeSpawnedThroughCommand && p.GetComponentInChildren<Alta.Intelligence.Agent>(true) != null)
        .OrderBy(p => p.name).ToList();

    // Materials worth offering: not the training metals or the ones the game marks unused.
    public static List<PhysicalMaterial> Materials => HashedGeneralValue<PhysicalMaterial>.All
        .Where(m => m != null && !m.name.StartsWith("Training") && m.name != "Redwood Gotera Core Material"
                    && m.name is not ("Aluminium" or "Brass" or "Tin"))
        .OrderBy(m => m.name).ToList();

    // With the names players use where they differ: "Evinon Steel Alloy (Valyum)".
    public static string MaterialText => string.Join(", ", Materials.Select(m => Names.WikiName(m.name) is { } w ? $"{m.name} ({w})" : m.name));

    // The item with this name, ignoring case, spaces and a plural s at the end.
    public static NetworkPrefab Exact(string name, List<NetworkPrefab> pool = null)
    {
        var key = Squash(name);
        var one = key.EndsWith("s") && !key.EndsWith("ss") ? key.Substring(0, key.Length - 1) : key;
        return (pool ?? All).FirstOrDefault(p => Squash(p.name) == key) ?? (pool ?? All).FirstOrDefault(p => Squash(p.name) == one);
    }

    // A material's name without " Alloy": the start of its own items' names ("Evinon Steel Ingot").
    public static string Stem(string material) => material.EndsWith(" Alloy") ? material.Substring(0, material.Length - 6) : material;

    // Material names speech got wrong, put right ("Valyrian ingots" to "Evinon Steel Alloy ingots"), with the
    // host's Aliases first.
    public static string Respell(string text)
    {
        var names = Materials.SelectMany(m => new[] { (m.name, m.name), (Stem(m.name), m.name) })
            .Concat(Names.MaterialNames()).ToList();
        return Sound.Respell(text, names, Config.Aliases);
    }

    // The closest items by shared words (singular, ignoring case and "the"), best first.
    public static List<(NetworkPrefab prefab, double score)> Ranked(string name, int count = 12, List<NetworkPrefab> pool = null)
    {
        var want = Words(name);
        if (want.Count == 0) return new List<(NetworkPrefab, double)>();
        return (pool ?? All).Select(p => (p, score: Score(want, Words(p.name))))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score).ThenBy(x => x.p.name.Length)
            .Take(count).ToList();
    }

    // A loose name settled: the one clearly best match (every word found, and well ahead of the next), else null.
    public static NetworkPrefab Clear(string name, List<(NetworkPrefab prefab, double score)> ranked)
    {
        if (ranked.Count == 0) return null;
        int words = Words(name).Count;
        bool allFound = ranked[0].score >= words - 0.45;
        bool ahead = ranked.Count == 1 || ranked[0].score - ranked[1].score >= 0.5;
        return allFound && ahead ? ranked[0].prefab : null;
    }

    public static string Label(NetworkPrefab p) => p.name + (TakesMaterial(p) ? "*" : "");

    public static bool TakesMaterial(NetworkPrefab p) => p.GetComponentInChildren<PhysicalMaterialPart>(true) != null;

    // The item groups, by first word, with how many each: a short map of what there is.
    public static string Groups => _groups ??= string.Join(", ", All.GroupBy(p => p.name.Split(' ')[0])
        .OrderBy(g => g.Key).Select(g => g.Count() > 1 ? $"{g.Key} ({g.Count()})" : g.Key));

    private static string _groups;

    private static double Score(List<string> want, List<string> have)
    {
        double score = 0;
        foreach (var w in want)
        {
            if (have.Contains(w)) score += 1;
            else if (have.Any(h => h.StartsWith(w) || w.StartsWith(h))) score += 0.6; // "pick" and "pickaxe"
        }
        // A name that is mostly other words fits less well.
        return score - 0.1 * have.Count(h => !want.Contains(h));
    }

    // A material named at the start of an item name ("Gold Short Sword Blade"): the material and the rest.
    public static PhysicalMaterial SplitMaterial(ref string name)
    {
        var said = Materials.SelectMany(m => new[] { (said: m.name, material: m.name), (said: Stem(m.name), material: m.name) })
            .Concat(Names.MaterialNames());
        foreach (var (word, material) in said.OrderByDescending(x => x.said.Length))
        {
            if (!name.StartsWith(word + " ", StringComparison.OrdinalIgnoreCase)) continue;
            var m = Materials.FirstOrDefault(x => x.name == material);
            if (m == null) continue;
            name = name.Substring(word.Length + 1).Trim();
            return m;
        }
        return null;
    }

    // The one material a request names anywhere ("Valerian warhammer head, please"), by any name players use; null
    // when it names none or several.
    public static PhysicalMaterial MaterialIn(string request)
    {
        var words = " " + string.Join(" ", Respell(request ?? "").ToLowerInvariant().Split(' ').Select(w => new string(w.Where(char.IsLetter).ToArray()))) + " ";
        var said = Materials.SelectMany(m => new[] { (said: m.name, material: m.name), (said: Stem(m.name), material: m.name) }).Concat(Names.MaterialNames());
        var found = said.Where(x => words.Contains(" " + x.said.ToLowerInvariant() + " ")).Select(x => x.material).Distinct().ToList();
        return found.Count == 1 ? Materials.FirstOrDefault(m => m.name == found[0]) : null;
    }

    public static PhysicalMaterial Material(string name, bool respell = true)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (Names.Material(name) is { } wiki && Materials.FirstOrDefault(m => m.name == wiki) is { } known) return known;
        var key = Squash(name);
        var found = Materials.FirstOrDefault(m => Squash(m.name) == key)
            ?? Materials.FirstOrDefault(m => Squash(m.name).StartsWith(key) || key.StartsWith(Squash(m.name)));
        if (found != null || !respell) return found;
        // Misheard ("Ebonsteel"): what it sounds like.
        var heard = Respell(name);
        return heard != name ? Material(heard, respell: false) : null;
    }

    private enum Kind { Metal, Wood, Leather, Cloth }

    private static Kind KindOf(PhysicalMaterial m)
    {
        var n = m?.name ?? "";
        if (n.Contains("Leather")) return Kind.Leather;
        if (n is "Canvas" or "Rope" or "Straw") return Kind.Cloth;
        if (n is "Ash" or "Birch" or "Oak" or "Redwood" or "Walnut" || n.StartsWith("Redwood")) return Kind.Wood;
        return Kind.Metal;
    }

    // Makes the item's parts of that material: the parts already of the same kind ("gold" turns a sword's blade and
    // guard gold but leaves its wooden handle), or every part when none are. False if it has no material parts.
    public static bool Apply(NetworkEntity entity, PhysicalMaterial material)
    {
        var parts = entity.GetComponentsInChildren<PhysicalMaterialPart>(true);
        if (parts.Length == 0) return false;
        var kind = KindOf(material);
        var same = parts.Where(p => KindOf(p.PhysicalMaterial) == kind).ToArray();
        foreach (var p in same.Length > 0 ? same : parts) p.SetMaterial(material);
        return true;
    }

    private static string Squash(string s) => new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static readonly HashSet<string> Skip = new() { "the", "a", "an", "of", "some", "me", "my" };

    private static List<string> Words(string s)
    {
        var words = (s ?? "").ToLowerInvariant()
            .Split(new[] { ' ', '-', '_', '\'' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()))
            .Where(w => w.Length > 0 && !Skip.Contains(w))
            .Select(w => w.Length > 3 && w.EndsWith("s") && !w.EndsWith("ss") ? w.Substring(0, w.Length - 1) : w)
            .ToList();
        // Metal handles are the game's "Cool" ones ("coal" is how speech often hears it).
        if (words.Contains("handle")) words = words.Select(w => w is "metal" or "coal" ? "cool" : w).ToList();
        return words;
    }
}
