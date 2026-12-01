using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Heimdall;

// TavernDocs as the assistant's game knowledge, looked up when asked. Semantic search picks sections; their text
// comes from the docs' bot index, cached in UserData/Heimdall/docs for a week. A word match stands in if search fails.
internal static class Docs
{
    private const string Site = "https://docs.townshiptale.dev";
    private const int MaxChars = 1200, MaxResults = 3;

    private sealed class Section
    {
        public string Url, Title, Text;
        private string _lowTitle, _lowText;
        // Lowercased once, for the word match.
        public string LowTitle => _lowTitle ??= Title.ToLowerInvariant();
        public string LowText => _lowText ??= Text.ToLowerInvariant();
    }

    private static Dictionary<string, Section> _byUrl;
    private static List<Section> _all;
    private static Task _loading;

    private static string Folder => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "docs");

    public static async Task<string> Search(string query)
    {
        query = (query ?? "").Trim();
        if (query.Length < 3) return "Ask with a few words.";
        await (_loading ??= Task.Run(Load));
        if (_all == null) return "The docs couldn't be loaded.";
        var picked = new List<Section>();
        try
        {
            var json = JObject.Parse(await Get($"{Site}/api/search?q={Uri.EscapeDataString(query)}"));
            foreach (var r in json["results"] ?? new JArray())
            {
                var url = (string)r["url"];
                if ((string)r["kind"] == "type" || url == null) continue; // API types: for modders, not players
                if (Find(url, (string)r["title"]) is { } s && !picked.Contains(s)) picked.Add(s);
                if (picked.Count >= MaxResults) break;
            }
        }
        catch (Exception e)
        {
            Core.Log.Warning($"TavernDocs search failed ({e.Message}); matching words instead.");
        }
        if (picked.Count == 0) picked = WordMatch(query);
        if (picked.Count == 0) return "Nothing in the docs about that.";
        var words = Words(query);
        return string.Join("\n\n", picked.Select(s => $"{s.Title} ({Site}{s.Url}):\n{Excerpt(s.Text, words)}"));
    }

    private static Section Find(string url, string title)
    {
        // An item's row in the item table first: every item result links to the same table, and its title is the
        // item's name.
        if (title != null && _byUrl.TryGetValue("item:" + title.ToLowerInvariant(), out var row)) return row;
        if (_byUrl.TryGetValue(url, out var s)) return s;
        var page = url.Split('#')[0];
        return _byUrl.TryGetValue(page, out var top) ? top : null;
    }

    private static List<Section> WordMatch(string query)
    {
        var words = Words(query);
        return _all.Select(s => (s, score: words.Count(w => s.LowTitle.Contains(w)) * 3 + words.Count(w => s.LowText.Contains(w))))
            .Where(x => x.score > 0).OrderByDescending(x => x.score).Take(MaxResults).Select(x => x.s).ToList();
    }

    // The stretch of a long section with the most of the asked-for words in it (a recipe table's row, not its
    // opening explanation).
    private static string Excerpt(string text, List<string> words)
    {
        if (text.Length <= MaxChars) return text;
        var lower = text.ToLowerInvariant();
        int best = 0, bestScore = -1;
        for (int at = 0; at < text.Length - MaxChars / 2; at += 100)
        {
            int end = Math.Min(text.Length, at + MaxChars);
            int score = words.Sum(w => Count(lower, w, at, end));
            if (score > bestScore)
            {
                bestScore = score;
                best = at;
            }
        }
        var cut = text.Substring(best, Math.Min(MaxChars, text.Length - best));
        return (best > 0 ? "..." : "") + cut + (best + cut.Length < text.Length ? "..." : "");
    }

    private static int Count(string text, string word, int from, int to)
    {
        int n = 0;
        for (int i = text.IndexOf(word, from, StringComparison.Ordinal); i >= 0 && i < to; i = text.IndexOf(word, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }

    private static readonly HashSet<string> Common = new() { "how", "what", "the", "and", "make", "made", "does", "can", "for", "you", "get", "township", "tale" };

    private static List<string> Words(string query) => query.ToLowerInvariant()
        .Split(new[] { ' ', ',', '?', '.', '!' }, StringSplitOptions.RemoveEmptyEntries)
        .Where(w => w.Length > 2 && !Common.Contains(w)).ToList();

    private static void Load()
    {
        try
        {
            var guides = JObject.Parse(Cached("guides.json"));
            var reference = JObject.Parse(Cached("reference.json"));
            var byUrl = new Dictionary<string, Section>(StringComparer.OrdinalIgnoreCase);
            var all = new List<Section>();
            foreach (var page in guides["guides"])
            {
                var url = (string)page["url"];
                foreach (var sec in page["sections"])
                {
                    var id = (string)sec["id"];
                    var s = new Section
                    {
                        Url = string.IsNullOrEmpty(id) ? url : $"{url}#{id}",
                        Title = string.IsNullOrEmpty(id) ? (string)page["title"] : $"{page["title"]} > {sec["title"]}",
                        Text = (string)sec["text"] ?? "",
                    };
                    byUrl[s.Url] = s;
                    all.Add(s);
                }
            }
            foreach (var table in reference["tables"])
            {
                if ((string)table["id"] is not ("item" or "faq" or "troubleshoot" or "command")) continue;
                foreach (var row in table["rows"])
                {
                    var key = (string)row["key"];
                    var extra = row["extra"] is JObject x ? string.Join(", ", x.Properties().Select(p => $"{p.Name}: {p.Value}")) : "";
                    var s = new Section { Url = (string)row["url"] ?? "", Title = key, Text = $"{row["text"]} {extra}".Trim() };
                    if ((string)table["id"] == "item") byUrl["item:" + key.ToLowerInvariant()] = s;
                    all.Add(s);
                }
            }
            _byUrl = byUrl;
            _all = all;
            Core.Log.Msg($"TavernDocs loaded: {all.Count} sections.");
        }
        catch (Exception e)
        {
            Core.Log.Warning($"Couldn't load the TavernDocs index: {e.Message}");
            _loading = null; // try again next time
        }
    }

    // A docs file from the cache, fetched again when missing or a week old (the old copy stays if that fails).
    private static string Cached(string name)
    {
        var file = Path.Combine(Folder, name);
        if (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(7))
        {
            try
            {
                var text = Get($"{Site}/bot/{name}").GetAwaiter().GetResult();
                Directory.CreateDirectory(Folder);
                File.WriteAllText(file, text);
            }
            catch (Exception e) when (File.Exists(file))
            {
                Core.Log.Warning($"Couldn't refresh {name} ({e.Message}); using the copy from {File.GetLastWriteTime(file):d}.");
            }
        }
        return File.ReadAllText(file);
    }

    private static async Task<string> Get(string url)
    {
        using var client = new WebClient { Encoding = System.Text.Encoding.UTF8 };
        client.Headers[HttpRequestHeader.UserAgent] = "Heimdall (A Township Tale server mod)";
        return await client.DownloadStringTaskAsync(new Uri(url));
    }
}
