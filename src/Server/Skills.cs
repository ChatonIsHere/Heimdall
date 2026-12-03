using System;
using System.Collections.Generic;
using System.Linq;

namespace Heimdall;

// Skills by name, for "give me Stormrider": unlocks a skill slot and whatever it needs before it, without points and
// past the game's skill limit, as an admin would want. Mods' skills count too (Mjolnir adds its own to Forging).
internal static class Skills
{
    private static IEnumerable<ProgressionSlot> All =>
        Enum.GetValues(typeof(ProgressionPath)).Cast<ProgressionPath>().Where(p => p != ProgressionPath.DevDebug)
            .Select(ProfessionSkillTree.GetProfessionTree).Where(t => t != null && t.Slots != null)
            .SelectMany(t => t.Slots.Where(s => s != null).Select(s => { s.Path = t.Path; return s; }));

    private static string Squash(string s) => new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static ProgressionSlot Find(string name)
    {
        var key = Squash(name);
        if (key.Length == 0) return null;
        var slots = All.ToList();
        return slots.FirstOrDefault(s => Squash(s.Name) == key)
            ?? slots.FirstOrDefault(s => key.Length >= 3 && Squash(s.Name).Contains(key));
    }

    public static string Names() => string.Join(", ", All.GroupBy(s => s.Path).Select(g => $"{g.Key}: {string.Join(", ", g.Select(s => s.Name))}"));

    private static bool Owns(PlayerProgressionManager pm, ProgressionSlot slot) =>
        pm.PathExperiences.TryGetValue(slot.Path, out var path) && path.UnlockedSlots.Contains(slot.Hash);

    // Unlocks the slot, after the first of its prerequisites when it has none of them. Returns what was unlocked.
    public static List<string> Unlock(Player player, ProgressionSlot slot)
    {
        var got = new List<string>();
        Unlock(player.ProgressionManager, slot, got, 0);
        return got;
    }

    private static void Unlock(PlayerProgressionManager pm, ProgressionSlot slot, List<string> got, int depth)
    {
        if (depth > 32 || Owns(pm, slot)) return;
        var tree = ProfessionSkillTree.GetProfessionTree(slot.Path);
        var needs = (slot.Dependencies ?? new List<uint>())
            .Select(h => tree.GetSlot(h, out var d) ? d : null).Where(d => d != null).ToList();
        foreach (var d in needs) d.Path = slot.Path;
        if (needs.Count > 0 && !needs.Any(d => Owns(pm, d))) Unlock(pm, needs[0], got, depth + 1);
        // "From load" skips the points and the skill limit; the slot is synced as any unlock is.
        pm.UnlockSlot(slot, isConsumingPoints: false, isFromLoad: true);
        if (Owns(pm, slot)) got.Add(slot.Name);
    }
}
