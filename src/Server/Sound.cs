using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Heimdall;

// Names that speech gets wrong, matched by how they sound: "Valyrian" and "valium" for Valyan, "Ebonsteel" for
// Evinon Steel. Pure text work, so it's tested offline.
internal static class Sound
{
    // How a word sounds, roughly: its consonants, with vowels, y, w and any h after the first letter dropped; b, p, v
    // and f alike, c, g, k and q alike, d as t, n as m, z as s, doubles merged. Valyan is "flm".
    public static string Shape(string s)
    {
        s = Letters(s);
        var o = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char c = Class(s[i]);
            if (c == 'a' || (s[i] == 'h' && i > 0)) continue;
            if (o.Length > 0 && o[o.Length - 1] == c) continue;
            o.Append(c);
        }
        return o.ToString();
    }

    // The sound class of a letter: 'a' for every vowel (and y, w, h).
    private static char Class(char c) => c switch
    {
        'a' or 'e' or 'i' or 'o' or 'u' or 'y' or 'w' or 'h' => 'a',
        'b' or 'p' or 'v' or 'f' => 'f',
        'c' or 'g' or 'k' or 'q' => 'k',
        'd' => 't',
        'n' => 'm',
        'z' => 's',
        _ => c,
    };

    // Words with letters in them ("Kölner Kai." is two).
    public static int WordCount(string text) =>
        (text ?? "").Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetter));

    public static string Letters(string s) => new string((s ?? "").ToLowerInvariant().Where(c => c >= 'a' && c <= 'z').ToArray());

    // Edits (insert, delete, change) from one string to the other.
    public static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int was = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = was;
            }
        }
        return row[b.Length];
    }

    // The target of the name that sounds most like what was said: same first sound, consonants at most one apart, and
    // letters at most three in eight apart (one in five when the consonants differ more). Null when nothing is that
    // close, or two targets are about as close.
    public static string Closest(string said, IEnumerable<(string name, string target)> names)
    {
        var s = Letters(said);
        if (s.Length < 4) return null;
        var shape = Shape(s);
        var scored = new List<(string target, double score)>();
        foreach (var (name, target) in names)
        {
            var n = Letters(name);
            if (n.Length < 4 || Class(n[0]) != Class(s[0])) continue;
            double ratio = Distance(s, n) / (double)Math.Max(s.Length, n.Length);
            bool alike = shape.Length >= 3 && Distance(shape, Shape(n)) <= 1;
            if (ratio <= (alike ? 0.375 : 0.2)) scored.Add((target, ratio));
        }
        if (scored.Count == 0) return null;
        var best = scored.OrderBy(x => x.score).First();
        bool tie = scored.Any(x => x.target != best.target && x.score - best.score < 0.05);
        return tie ? null : best.target;
    }

    // The text with each span of one or two words that sounds like a name swapped for it ("give me valyrian ingots" to
    // "give me Valyan ingots"). Exact aliases (said, meant) go first, word for word.
    public static string Respell(string text, IList<(string name, string target)> names, IEnumerable<(string said, string meant)> aliases = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        var words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var (said, meant) in aliases ?? Enumerable.Empty<(string, string)>())
        {
            var key = said.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; key.Length > 0 && i + key.Length <= words.Count; i++)
            {
                if (!key.Select((k, j) => Letters(k) == Letters(words[i + j])).All(x => x)) continue;
                words.RemoveRange(i, key.Length);
                words.Insert(i, meant);
            }
        }
        var known = new HashSet<string>(names.Select(n => Letters(n.name)));
        for (int i = 0; i < words.Count; i++)
        {
            for (int n = Math.Min(2, words.Count - i); n >= 1; n--)
            {
                var span = string.Join(" ", words.GetRange(i, n));
                if (known.Contains(Letters(span))) break; // already right
                var target = Closest(span, names);
                if (target == null) continue;
                words.RemoveRange(i, n);
                words.Insert(i, target);
                break;
            }
        }
        return string.Join(" ", words);
    }
}
