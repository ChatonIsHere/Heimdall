using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Alta.Networking.Servers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Heimdall;

// The self-hosted brain: Gemini listens and speaks, and hands each request to act. A local model (Ollama) gets
// everything as fixed context (every item, the names players use, creatures, places, console commands, the host's
// rules) and answers with the calls to make, which run here. Slower than Gemini alone, but it sees the whole lists.
internal static class Local
{
    public static bool On => Config.LocalEndpoint.Length > 0;

    // What the local model may call: the actions, not the lookups (it has the lists).
    public static readonly string[] Functions =
    {
        "teleport", "open_bifrost", "give", "spawn_creatures", "set_home", "undo", "clean_up", "set_stats", "revive",
        "save_place", "forget_place", "get_places", "choose", "show", "run_command",
    };

    // What Gemini keeps when act does the rest.
    public static readonly HashSet<string> Spoken = new() { "act", "ignore", "get_players", "pointed_at", "search_docs", "server_info" };

    private static float _warmedAt = -9999f;

    // Loads the model and its fixed context ahead of the first request (minutes on a CPU), when a conversation starts
    // and it may have gone cold. The reply is thrown away.
    public static void Warm(Conversation c)
    {
        float now = UnityEngine.Time.realtimeSinceStartup;
        if (!On || now - _warmedAt < 10 * 60) return;
        _warmedAt = now;
        var body = LocalModel.Request(Config.LocalModel, Context(), Now(c), "(nothing: this loads the model)", Functions, Config.LocalContext, Config.LocalKeepAlive);
        var clock = Stopwatch.StartNew();
        _ = LocalModel.Post(Config.LocalEndpoint, body, 900).ContinueWith(t => MainThread.Post(() => Core.Log.Msg(t.Result.error == null
            ? $"Local model ready ({clock.Elapsed.TotalSeconds:F0} s to load)." : $"Local model didn't load: {t.Result.error}")));
    }

    public static async Task<JObject> Act(Conversation c, string request)
    {
        request = (request ?? "").Trim();
        if (request.Length == 0) return new JObject { ["result"] = "Pass their words as request." };
        var body = LocalModel.Request(Config.LocalModel, Context(), Now(c), request, Functions, Config.LocalContext, Config.LocalKeepAlive);
        var clock = Stopwatch.StartNew();
        _warmedAt = UnityEngine.Time.realtimeSinceStartup;
        var (response, error) = await LocalModel.Post(Config.LocalEndpoint, body, Config.LocalTimeout);
        if (error != null)
        {
            Core.Log.Warning($"Local model: {error}");
            return new JObject { ["result"] = "The local model didn't answer, so nothing was done. Say so in a few words." };
        }
        LocalModel.Reply reply;
        try
        {
            reply = LocalModel.Parse(response, Functions);
        }
        catch (Exception e)
        {
            Core.Log.Warning($"Local model: couldn't read its reply ({e.Message}): {response}");
            return new JObject { ["result"] = "The local model's answer made no sense, so nothing was done. Say so in a few words." };
        }
        Core.Log.Msg($"Local model ({clock.Elapsed.TotalSeconds:F1} s) for \"{request}\": "
            + (reply.ForMe ? string.Join("; ", reply.Calls.Select(x => $"{x.name} {x.args.ToString(Formatting.None)}")) : "not for Heimdall")
            + (reply.Say.Length > 0 ? $"; says \"{reply.Say}\"" : ""));
        if (!reply.ForMe) return c.Ignore();
        // The model often drops the material it was told ("Valyan warhammer head"): one give, one material named, none passed.
        var gives = reply.Calls.Where(x => x.name == "give").ToList();
        if (gives.Count == 1 && gives[0].args["material"] == null && Items.MaterialIn(request) is { } material)
            gives[0].args["material"] = material.name;
        // It marks commands confirmed on its own: a yes only counts right after Heimdall asked "Run ...?".
        if (!c.AskedToRun)
            foreach (var (name, args) in reply.Calls.Where(x => x.name == "run_command")) args.Remove("confirmed");
        var results = new JArray();
        // They'll see it happen: nothing to say (a choice is still asked out loud).
        bool quiet = reply.Calls.Count > 0 && reply.Calls.All(x => x.name != "choose");
        foreach (var (name, args) in reply.Calls)
        {
            var result = await Tools.Run(c, name, args);
            quiet &= result.Remove("quiet");
            results.Add(new JObject { ["call"] = $"{name} {args.ToString(Formatting.None)}", ["result"] = result });
            c.Remember($"Ran {name} {args.ToString(Formatting.None)}: {(string)result["result"] ?? result.ToString(Formatting.None)}");
        }
        var o = new JObject { ["done"] = results };
        if (reply.Say.Length > 0 && !quiet) o["say"] = reply.Say;
        if (reply.Calls.Count == 0 && reply.Say.Length == 0) o["say"] = "Nothing to do for that.";
        if (quiet) o["quiet"] = true;
        return o;
    }

    // The fixed context: the same text every time (sorted lists, no clock), so Ollama keeps it between requests.
    public static string Context()
    {
        var server = ServerHandler.Current?.ServerInfo?.Name ?? "this server";
        var s = new StringBuilder();
        s.AppendLine($@"You turn one spoken request to Heimdall into function calls. Heimdall is the voice assistant of ""{server}"", a server of the VR game A Township Tale, for its admins.
The request is speech turned into text, so names may be misheard (""Valyrian"" or ""valium"" for Valyan, ""mule near"" for Mjolnir). Work out what they most likely meant from the lists below, and use the exact names from the lists in your calls.
Reply with JSON: for_me, calls, say.
- for_me: false when the words weren't meant for Heimdall: talk to other players, talk about Heimdall, noise, a stray word or half a sentence. Then no calls and say nothing. A request to do something (""kill that guy"", ""feed us"") is meant for it, and so is a short answer to its last question.
- calls: every function the request needs, in order (""feed us and send Homer to the mines"" is two), with args as their parameters say. None when there's nothing to do.
- say: a few plain words for Heimdall to say, only when needed: an answer, what you couldn't do and why, or the question when you need them to pick (and then call choose with the options too). Leave it empty when they'll see the result themselves (an item in their hand, being somewhere else). No pleasantries.
A material in the request (or a name players use for one, such as Valyan) goes in give's material, by its game name.
""Me"" is the speaker. ""Him"", ""her"", ""that guy"": who they point at (pass ""pointed"" as who). ""Us"", ""we"": the speaker and everyone near. ""Everyone"": all online.
Never guess who: use names or ids from the players list. In run_command use ids, never ""me"".
The mines are cave layers (0 at the top; ""Outside Cave"" is the entrance). Downed players (down but revivable) need revive, not healing. Home is their respawn point: teleport with home, set it with set_home. ""Undo that"" is undo; ""clear up"" is clean_up. Feed = set_stats hunger and fullness full; heal = health full.
When it's unclear which item, player or place they mean and the lists don't settle it, call choose with the few likely options and put the question in say.");
        if (Prompt.Words().Trim() is { Length: > 0 } words) s.AppendLine(words);
        s.AppendLine("\nFunctions:");
        foreach (var f in Tools.Functions().Where(f => Functions.Contains((string)f["name"]))) s.AppendLine(Describe(f));
        s.AppendLine("\nItems (* takes a material: pass material, else it's the usual one):");
        s.AppendLine(string.Join(", ", Items.All.Select(Items.Label)));
        s.AppendLine("\nMaterials (the names players use in brackets): " + Items.MaterialText);
        s.AppendLine("\nNames players use for items (= the item to give):");
        foreach (var line in Names.ItemLines()) s.AppendLine(line);
        s.AppendLine("\nCreatures: " + string.Join(", ", Items.Creatures.Select(p => p.name)));
        s.AppendLine("\nPlaces: " + string.Join(", ", Places.All().OrderBy(p => p.Name)
            .Select(p => p.Aliases.Count > 0 ? $"{p.Name} ({string.Join(", ", p.Aliases)})" : p.Name)));
        s.AppendLine("\nConsole commands, for run_command (players by id; [safe] runs at once; others need confirmed: they said yes to "
            + "that exact command just now, else say \"Run ...?\" and don't call it; some always wait for Run on the tablet):");
        s.AppendLine(Catalog.Text);
        if (Config.Instructions.Trim() is { Length: > 0 } rules) s.AppendLine("\nFrom the host: " + rules);
        return s.ToString();
    }

    // What changes: who's asking, who's online and where, who they point at, the last few exchanges.
    public static string Now(Conversation c)
    {
        var s = new StringBuilder();
        var me = c.Player.UserInfo;
        s.AppendLine($"Speaker: {me.Username} (id {me.Identifier}).");
        s.AppendLine("Online: " + string.Join("; ", World.Online.Select(p => World.Describe(p, c.Player).ToString(Formatting.None))));
        var pointed = c.PointedAt.Where(x => x.Target?.UserInfo != null).Take(9).ToList();
        s.AppendLine("Pointing at: " + (pointed.Count == 0 ? "nobody"
            : string.Join(", ", pointed.Select(x => $"{x.Target.UserInfo.Username} (id {x.Target.UserInfo.Identifier}, {Math.Round(x.Distance)} m)"))));
        if (c.Recent.Count > 0) s.AppendLine("Just before:\n" + string.Join("\n", c.Recent));
        return s.ToString().TrimEnd();
    }

    // "give(item, material, who, count, pack): Spawn items... item: ...; material: ..."
    private static string Describe(JObject f)
    {
        var props = f["parameters"]?["properties"] as JObject;
        var required = (f["parameters"]?["required"] as JArray)?.Values<string>().ToList() ?? new List<string>();
        var names = props?.Properties().Select(p => p.Name + (required.Contains(p.Name) ? "" : "?")) ?? Enumerable.Empty<string>();
        var line = $"{f["name"]}({string.Join(", ", names)}): {f["description"]}";
        if (props == null) return line;
        return line + "\n  " + string.Join("\n  ", props.Properties().Select(p =>
        {
            var type = ((string)p.Value["type"] ?? "").ToLowerInvariant();
            if (type == "array") type = $"list of {((string)p.Value["items"]?["type"] ?? "").ToLowerInvariant()}";
            return $"{p.Name} ({type}): {p.Value["description"]}";
        }));
    }
}
