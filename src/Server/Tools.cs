using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Alta.Networking.Servers;
using MelonLoader;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Heimdall;

// The functions the model can call, and what each does. All run on the main thread.
internal static class Tools
{
    private static JObject Fn(string name, string description, JObject properties = null, params string[] required)
    {
        var fn = new JObject { ["name"] = name, ["description"] = description };
        if (properties != null)
        {
            var parameters = new JObject { ["type"] = "OBJECT", ["properties"] = properties };
            if (required.Length > 0) parameters["required"] = new JArray(required);
            fn["parameters"] = parameters;
        }
        return fn;
    }

    private static JObject P(string type, string description, string items = null)
    {
        var p = new JObject { ["type"] = type, ["description"] = description };
        if (items != null) p["items"] = new JObject { ["type"] = items };
        return p;
    }

    private static string Who => $"Names or ids; \"me\"; \"pointed\" (who they point or look at); \"us\" (the speaker and everyone within {Config.GroupRadius:F0} m); \"everyone\".";

    // Actions whose result the speaker usually sees for themselves (an item in hand, being somewhere else, a tablet):
    // a result marked quiet goes back SILENT, and the model doesn't speak (or bill) a reply. (Declaring them
    // non-blocking as well made the model repeat calls, so they stay ordinary calls.)
    public static readonly HashSet<string> Actions = new() { "teleport", "open_bifrost", "give", "spawn_creatures", "undo", "clean_up", "set_home", "set_stats", "revive", "save_place", "choose", "show", "run_command", "ignore", "act" };

    // A result the speaker can see for themselves: no spoken reply.
    private static JObject Quiet(JObject result, bool quiet = true)
    {
        if (quiet) result["quiet"] = true;
        return result;
    }

    // Close enough to the speaker to see it happen.
    private static bool Seen(Conversation c, Vector3? at, float within = 30f) =>
        at is { } p && World.Feet(c.Player) is { } me && Vector3.Distance(p, me) <= within;

    private static bool AllSeen(Conversation c, IEnumerable<Player> who, float within = 30f) =>
        who.All(p => p == c.Player || Seen(c, World.Feet(p), within));

    // What the voice model gets: with a local model, act and the lookups (act does the rest).
    public static JArray Offered()
    {
        var all = Declarations();
        var functions = (JArray)all[0]["functionDeclarations"];
        foreach (var f in functions.Cast<JObject>().ToList())
            if (Local.On ? !Local.Spoken.Contains((string)f["name"]) : (string)f["name"] == "act") f.Remove();
        return all;
    }

    public static IEnumerable<JObject> Functions() => Declarations()[0]["functionDeclarations"].Cast<JObject>();

    // Short descriptions on purpose: every turn of a Live session bills the whole setup again.
    public static JArray Declarations() => new()
    {
        new JObject
        {
            ["functionDeclarations"] = new JArray
            {
                Fn("get_players", "Everyone online: area (overworld, forest, cave layer N), position, distance from the speaker, "
                    + "nearest place, health 0-2, hunger 0-2, fullness 0-6, roles, with_you (in \"us\")."),
                Fn("get_places", "Named places to teleport to, with positions.",
                    new JObject { ["show"] = P("BOOLEAN", "Also light them up for the speaker: a beam over each nearby, 15 s.") }),
                Fn("pointed_at", "Who the speaker points at (or looks at) while talking, for \"that guy\", \"him\", \"her\". Several in the cone: offer them with choose."),
                Fn("teleport", "Move players to one of: place, to_player, cave_layer (mines, 0 at the top), forest, position, back.",
                    new JObject
                    {
                        ["who"] = P("ARRAY", Who, "STRING"),
                        ["place"] = P("STRING", "A place name, loosely."),
                        ["to_player"] = P("STRING", "A player."),
                        ["cave_layer"] = P("INTEGER", "Mine layer."),
                        ["forest"] = P("BOOLEAN", "Into the forest."),
                        ["position"] = P("ARRAY", "x, y, z.", "NUMBER"),
                        ["home"] = P("BOOLEAN", "To their home: their respawn point (the spawn point if they have none)."),
                        ["back"] = P("BOOLEAN", "Back to where each was when the Bifrost took them up (\"send us back\")."),
                    }, "who"),
                Fn("open_bifrost", "Open the Bifrost on a player (the speaker unless named, as in \"Bifrost John\"): everyone and "
                    + "everything near them goes up to a long bridge of rainbow glass high over the town, a temporary place for admins. "
                    + "It closes once empty.", new JObject
                    {
                        ["on"] = P("STRING", "The player it opens on: a name, \"me\" or \"pointed\"."),
                    }),
                Fn("give", "Spawn items into an empty hand (else in front), loose or packed. Loose names work: it picks the clear match, "
                    + "or returns candidates to offer with choose.", new JObject
                    {
                        ["item"] = P("STRING", "The item, as said (\"medium rod\") or its game name (\"Rod Medium\"). Metal handles are "
                            + "the Cool ones (Handle Short/Medium/Large Cool; no material choice)."),
                        ["material"] = P("STRING", "For items marked *: Gold, Iron, Oak... Default: the usual one; don't ask."),
                        ["who"] = P("ARRAY", Who + " Default: me.", "STRING"),
                        ["count"] = P("INTEGER", "Each: 1-20 loose, up to 300 packed."),
                        ["pack"] = P("STRING", "Leave out unless they say how. loose; pouch (one, however many); pouches (only if they say "
                            + "pouches: one stack each, set down in front); bag. Left out: one pouch for a stack of something that stacks."),
                    }, "item"),
                Fn("spawn_creatures", "Spawn creatures (enemies, animals) on the ground in a ring round players. With no what, "
                    + "it returns the creature list: if they don't mind which, pick for them.", new JObject
                    {
                        ["what"] = P("STRING", "The creature, loosely (\"turabada\", \"wyrm\")."),
                        ["count"] = P("INTEGER", "1-10 round each player. Default 1."),
                        ["who"] = P("ARRAY", Who + " Default: me.", "STRING"),
                    }),
                Fn("set_home", "Make where players stand their home (their respawn point).",
                    new JObject { ["who"] = P("ARRAY", Who + " Default: me.", "STRING") }),
                Fn("undo", "Undo the speaker's last give, spawn or teleport: what it made goes, who it moved goes back."),
                Fn("clean_up", "Remove what Heimdall made (given items, spawned creatures) near players. Never the world's own things, "
                    + "nor what someone holds or carries.", new JObject
                    {
                        ["who"] = P("ARRAY", Who + " Default: me.", "STRING"),
                        ["radius"] = P("NUMBER", "Metres round each, 1-50. Default 10."),
                    }),
                Fn("find_items", "Item names matching words (* = takes a material); with no words, the item groups.",
                    new JObject { ["query"] = P("STRING", "Words, or empty.") }),
                Fn("set_stats", "Set health, hunger, fullness: \"full\" or a number. Feed = hunger and fullness full; heal = health full.", new JObject
                {
                    ["who"] = P("ARRAY", Who, "STRING"),
                    ["health"] = P("STRING", "full or 0-2."),
                    ["hunger"] = P("STRING", "full or 0-2."),
                    ["fullness"] = P("STRING", "full or 0-6."),
                }, "who"),
                Fn("revive", "Revive downed players (down but not dead, waiting for crystals). Healing doesn't.", new JObject
                {
                    ["who"] = P("ARRAY", Who, "STRING"),
                }, "who"),
                Fn("save_place", "Save the speaker's spot as a place.", new JObject
                {
                    ["name"] = P("STRING", "Name."),
                    ["mark"] = P("BOOLEAN", "Leave a rune circle there that everyone sees, until it's forgotten. Only when asked."),
                }, "name"),
                Fn("forget_place", "Delete a saved place.", new JObject { ["name"] = P("STRING", "Name.") }, "name"),
                Fn("choose", "Ask them to pick (2-6 options): the options go on their tablet, and you ask the question out loud too. "
                    + "They answer by voice or on the tablet.",
                    new JObject
                    {
                        ["question"] = P("STRING", "Short."),
                        ["options"] = P("ARRAY", "Short labels.", "STRING"),
                    }, "question", "options"),
                Fn("show", "Put a list or details on the speaker's tablet instead of reading it all out.", new JObject
                {
                    ["title"] = P("STRING", "Short."),
                    ["lines"] = P("ARRAY", "One item a line.", "STRING"),
                }, "title", "lines"),
                Fn("find_commands", "Console commands matching words, with parameters. Use before run_command.",
                    new JObject { ["query"] = P("STRING", "Words.") }, "query"),
                Fn("run_command", "Run a console command. Safe ones run at once; others need a spoken yes (confirmed), and dangerous "
                    + "ones wait for Run on the tablet (say so). Players by name or id, never \"me\"; lists comma-separated or *.", new JObject
                    {
                        ["command"] = P("STRING", "The line."),
                        ["reason"] = P("STRING", "A few words, for the tablet."),
                        ["confirmed"] = P("BOOLEAN", "They said yes out loud to this exact command just now."),
                    }, "command"),
                Fn("search_docs", "Search the game's documentation (TavernDocs): how things work, recipes, items, hosting.",
                    new JObject { ["query"] = P("STRING", "The question in a few words.") }, "query"),
                Fn("server_info", "Server name, uptime, frame rate, memory, players, mods."),
                Fn("ignore", "What you heard wasn't meant for you: talk to other players, talk about you, noise, a stray word. "
                    + "Call it alone and say nothing."),
                Fn("act", "Do what they asked: give, teleport, spawn, heal, feed, revive, places, the Bifrost, undo, clean up, choices, "
                    + "console commands. It knows every item, place, creature and command.", new JObject
                    {
                        ["request"] = P("STRING", "Their words, exactly as you heard them."),
                    }, "request"),
            },
        },
    };

    public static async Task<JObject> Run(Conversation c, string name, JObject args)
    {
        try
        {
            return name switch
            {
                "get_players" => new JObject { ["players"] = new JArray(World.Online.Select(p => World.Describe(p, c.Player))) },
                "pointed_at" => PointedAt(c),
                "get_places" => GetPlaces(c, args["show"]?.Type == JTokenType.Boolean && (bool)args["show"]),
                "teleport" => Flourish(c, args, await Teleport(c, args)),
                "open_bifrost" => await OpenBifrost(c, args),
                "give" => Legend((string)args["item"]) is { } legend ? await GiveLegend(c, args, legend) : Give(c, args),
                "spawn_creatures" => SpawnCreatures(c, args),
                "undo" => await Undo(c),
                "set_home" => await SetHome(c, args),
                "clean_up" => CleanUp(c, args),
                "find_items" => FindItems((string)args["query"]),
                "set_stats" => await SetStats(c, args),
                "revive" => await Revive(c, args),
                "save_place" => SavePlace(c, (string)args["name"], args["mark"]?.Type == JTokenType.Boolean && (bool)args["mark"]),
                "forget_place" => ForgetPlace((string)args["name"]),
                "choose" => OnTablet(c.Choose((string)args["question"], args["options"]?.Values<string>().ToList() ?? new List<string>())),
                "show" => OnTablet(c.Show((string)args["title"], args["lines"]?.Values<string>().ToList() ?? new List<string>())),
                "find_commands" => new JObject { ["commands"] = new JArray(Catalog.Find((string)args["query"])) },
                "run_command" => await RunCommand(c, (string)args["command"], (string)args["reason"], args["confirmed"]?.Type == JTokenType.Boolean && (bool)args["confirmed"]),
                "search_docs" => Result(await Docs.Search((string)args["query"])),
                "server_info" => ServerInfo(),
                "ignore" => c.Ignore(),
                "act" => await Local.Act(c, (string)args["request"]),
                _ => Result($"There's no function called {name}."),
            };
        }
        catch (Exception e)
        {
            Core.Log.Warning($"{name} failed: {e}");
            return Result("Error: " + e.GetBaseException().Message);
        }
    }

    // "Open the Bifrost" on a player: quiet when the speaker went too.
    private static async Task<JObject> OpenBifrost(Conversation c, JObject args)
    {
        var on = ((string)args["on"])?.Trim();
        var unknown = new List<string>();
        var target = Targets(c, new JObject { ["who"] = new JArray(string.IsNullOrEmpty(on) ? "me" : on) }, unknown).FirstOrDefault();
        if (target == null) return Result($"No one online matches {on}.");
        var (text, taken) = await Hall.Take(target);
        var result = Result(text);
        bool seen = taken.Contains(c.Player);
        if (!seen) result["say"] = "Say who went up the Bifrost, in a few words.";
        return Quiet(result, seen);
    }

    // A teleport that went through gets its arrival effects where each player lands, and no spoken reply when the
    // speaker went too or saw them arrive.
    private static JObject Flourish(Conversation c, JObject args, JObject result)
    {
        var text = (string)result["result"] ?? "";
        bool worked = text.StartsWith("Success") || text.StartsWith("Teleported");
        if (worked) Effects.AfterTeleport(c.Moved);
        bool seen = c.Moved.Contains(c.Player) || Seen(c, c.MovedTo, 40f);
        if (worked && !seen) result["say"] = "They didn't see it: say who is where now, in a few words (\"Riker's at the Forging Shrine.\").";
        return Quiet(result, worked && seen && !text.Contains("Nobody online matched"));
    }

    // Shown on the tablet: they see it there.
    // A list shown needs no reply; a choice is asked out loud as well.
    private static JObject OnTablet(string text) => Quiet(Result(text), text.StartsWith("Shown on"));

    private static async Task<JObject> Revive(Conversation c, JObject args)
    {
        var unknown = new List<string>();
        var who = Targets(c, args, unknown);
        if (who.Count == 0) return Result($"No one online matches {string.Join(", ", unknown)}.");
        var back = new List<Player>();
        var notes = new List<string>();
        foreach (var p in who)
        {
            if (Downed.Revive(p) is { } why) notes.Add($"{p.UserInfo.Username} {why}");
            else back.Add(p);
        }
        if (back.Count > 0)
        {
            // The game brings them back on the next frame with part of their health: then top it up.
            await Task.Delay(600);
            foreach (var p in back) await Catalog.Run($"player set-stat {p.UserInfo.Identifier} health 9999");
            Effects.Blessed(back);
        }
        var text = (back.Count > 0 ? $"Revived {string.Join(", ", back.Select(p => p.UserInfo.Username))}." : "Nobody revived.")
            + (notes.Count > 0 ? " " + string.Join("; ", notes) + "." : "")
            + (unknown.Count > 0 ? $" Nobody online matched {string.Join(", ", unknown)}." : "");
        return Quiet(Result(text), back.Count > 0 && notes.Count == 0 && unknown.Count == 0 && AllSeen(c, back));
    }

    private static JObject PointedAt(Conversation c)
    {
        var found = c.PointedAt.Where(s => s.Target?.UserInfo != null).Take(9).ToList();
        if (found.Count == 0) return Result("Nobody: they weren't pointing or looking at a player. Ask who they mean.");
        Effects.Mark(c.Player, found.Select(s => s.Target).ToList(), numbered: found.Count > 1);
        var players = new JArray(found.Select((s, i) => new JObject
        {
            ["name"] = s.Target.UserInfo.Username,
            ["id"] = s.Target.UserInfo.Identifier,
            ["distance_m"] = Math.Round(s.Distance),
            ["how"] = s.ByHand ? "pointing" : "looking",
            ["ring"] = i + 1,
        }));
        return found.Count == 1
            ? new JObject { ["player"] = players[0] }
            : new JObject
            {
                ["several"] = players,
                ["note"] = "More than one in the cone, each now under a numbered ring the speaker sees: offer them with choose, as \"Name (ring N)\", before acting.",
            };
    }

    // "Him", "her", "that guy": who they mean, ringed for the speaker when it's one person.
    private static readonly HashSet<string> PointWords = new(StringComparer.OrdinalIgnoreCase) { "pointed", "that", "him", "her", "that guy", "this" };

    private static List<Player> Targets(Conversation c, JObject args, List<string> unknown)
    {
        // A list, or one name on its own ("me").
        var said = args["who"] is JValue name ? new List<string> { (string)name } : args["who"]?.Values<string>().ToList() ?? new List<string> { "me" };
        var who = World.Resolve(said, c.Player, unknown, c.PointedPlayers);
        if (said.Any(w => PointWords.Contains((w ?? "").Trim())) && c.PointedPlayers is { Count: 1 } one) Effects.Mark(c.Player, one, numbered: false);
        return who;
    }

    private static JObject GetPlaces(Conversation c, bool show)
    {
        var all = Places.All();
        var result = new JObject
        {
            ["places"] = new JArray(all.Select(p =>
                $"{p.Name}{(p.Aliases.Count > 0 ? $" (or {p.Aliases[0]})" : "")} ({Math.Round(p.Position.x)}, {Math.Round(p.Position.y)}, {Math.Round(p.Position.z)})")),
        };
        if (show) result["lit"] = $"{Effects.ShowPlaces(c.Player, all)} within 500 m are lit for 15 s.";
        return result;
    }

    private static JObject ForgetPlace(string name)
    {
        if (!Places.Forget(name)) return Result("No saved place by that name.");
        Effects.Forgotten(name);
        return Result("Forgotten.");
    }

    // Runeforged's legendary weapons (Mjolnir, its older name, on servers that still run it): made by its own
    // command, finished and bound, when that mod is here.
    private static string Legend(string item)
    {
        var key = new string((item ?? "").ToLowerInvariant().Where(char.IsLetter).ToArray());
        if (Catalog.Legends == null) return null;
        return new[] { "stormbreaker", "gungnir", "hofund" }.FirstOrDefault(key.Contains)
            ?? (key.Contains("mjolnir") || key.Contains("thorshammer") ? "mjolnir" : null);
    }

    private static async Task<JObject> GiveLegend(Conversation c, JObject args, string legend)
    {
        var unknown = new List<string>();
        var who = Targets(c, args, unknown);
        if (who.Count == 0) return Result($"No one online matches {string.Join(", ", unknown)}.");
        var done = new List<string>();
        foreach (var p in who) done.Add(await Catalog.Run($"{Catalog.Legends} unique {p.UserInfo.Identifier} {legend}"));
        return Quiet(Result(string.Join(" ", done) + (unknown.Count > 0 ? $" Nobody online matched {string.Join(", ", unknown)}." : "")),
            who.Contains(c.Player) && unknown.Count == 0);
    }

    // Creatures round each player, facing them, on the ground where it's loaded.
    private static JObject SpawnCreatures(Conversation c, JObject args)
    {
        var what = ((string)args["what"] ?? "").Trim();
        var list = string.Join(", ", Items.Creatures.Select(p => p.name));
        if (what.Length == 0 || what.Equals("random", StringComparison.OrdinalIgnoreCase) || what.Equals("any", StringComparison.OrdinalIgnoreCase))
            return Result($"Creatures: {list}. Pick one (yourself, if they don't mind which) and call again.");
        var prefab = Items.Exact(what, Items.Creatures);
        if (prefab == null)
        {
            var ranked = Items.Ranked(what, 6, Items.Creatures);
            prefab = Items.Clear(what, ranked);
            if (prefab == null)
                return Result(ranked.Count > 0
                    ? $"Several creatures fit \"{what}\": {string.Join(", ", ranked.Select(x => x.prefab.name))}. Offer them with choose, then spawn the one they pick."
                    : $"No creature is like \"{what}\". Creatures: {list}.");
        }
        var unknown = new List<string>();
        var who = Targets(c, args, unknown);
        if (who.Count == 0) return Result($"No one online matches {string.Join(", ", unknown)}.");
        int count = Mathf.Clamp(args["count"]?.Type == JTokenType.Integer ? (int)args["count"] : 1, 1, 10);
        var done = new List<string>();
        var creatures = new List<Alta.Networking.NetworkEntity>();
        foreach (var p in who)
        {
            if (p.PlayerController == null) continue;
            var centre = p.PlayerController.PlayerFeetPosition;
            float radius = 4f + 0.3f * count;
            int made = 0;
            for (int i = 0; i < count; i++)
            {
                float a = 2f * Mathf.PI * i / count + UnityEngine.Random.value * 0.4f;
                var at = centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius;
                if (Runeworks.Spot.Ground(at + Vector3.up * 10f, out float y)) at.y = y + 0.1f;
                var face = Quaternion.LookRotation(Vector3.ProjectOnPlane(centre - at, Vector3.up).normalized);
                var creature = SpawnHelper.Spawn(prefab, SpawnData.Default, Alta.Chunks.LocationChunkHelper.GetBestContaining(at), at, face);
                if (creature == null) continue;
                creatures.Add(creature);
                Effects.Puff(at);
                made++;
            }
            done.Add($"{made} round {p.UserInfo.Username}");
        }
        Spawned.Made(c.Player, creatures);
        var note = unknown.Count > 0 ? $" Nobody online matched {string.Join(", ", unknown)}." : "";
        return Quiet(Result(done.Count > 0 ? $"Spawned {prefab.name}: {string.Join(", ", done)}.{note}" : "None of them has a body." + note),
            done.Count > 0 && who.Contains(c.Player) && unknown.Count == 0);
    }

    private static JObject FindItems(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return new JObject { ["groups"] = Items.Groups, ["materials"] = Items.MaterialText };
        // Misheard material names put right first ("Valyrian ingot" is a Valyan one).
        var heard = Items.Respell(query);
        // The names players use first ("metal handle"), then the closest game names.
        var found = new[] { heard, query }.Distinct().SelectMany(q =>
        {
            var rest = q;
            var material = Items.SplitMaterial(ref rest);
            var own = material != null ? Items.Exact(Items.Stem(material.name) + " " + rest) : null;
            var named = (Names.Items(q) ?? new List<string>()).Select(n => Items.Exact(n)).Where(p => p != null);
            return new[] { own }.Where(p => p != null).Concat(named).Concat(Items.Ranked(q, 15).Select(x => x.prefab));
        }).Distinct().Take(15).ToList();
        if (found.Count == 0) return Result("No items like that.");
        var result = new JObject { ["items"] = new JArray(found.Select(Items.Label)), ["materials"] = Items.MaterialText };
        if (heard != query) result["heard_as"] = heard;
        return result;
    }

    // "full" is the stat's own maximum on that player's body.
    private static async Task<JObject> SetStats(Conversation c, JObject args)
    {
        var unknown = new List<string>();
        var who = Targets(c, args, unknown);
        if (who.Count == 0) return Result($"No one online matches {string.Join(", ", unknown)}.");
        var down = who.Where(Downed.Is).ToList();
        who = who.Except(down).ToList();
        if (who.Count == 0) return Result($"{string.Join(", ", down.Select(p => p.UserInfo.Username))} downed: use revive.");
        var done = new List<string>();
        foreach (var stat in new[] { "health", "hunger", "fullness" })
        {
            var value = ((string)args[stat] ?? "").Trim().ToLowerInvariant();
            if (value.Length == 0) continue;
            foreach (var p in who)
            {
                var stats = p.PlayerController?.Health?.StatManager;
                if (stats == null || !stats.GetStat(stat, out Alta.StatSystem.Stat s)) continue;
                float target = value is "full" or "max" ? s.Maximum
                    : float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) ? v : float.NaN;
                if (float.IsNaN(target)) return Result($"{stat}: \"{value}\" isn't full or a number.");
                await Catalog.Run($"player set-stat {p.UserInfo.Identifier} {stat} {target.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            }
            done.Add($"{stat} {value}");
        }
        if (done.Count > 0) Effects.Blessed(who);
        var note = (unknown.Count > 0 ? $" Nobody online matched {string.Join(", ", unknown)}." : "")
            + (down.Count > 0 ? $" {string.Join(", ", down.Select(p => p.UserInfo.Username))} downed: use revive." : "");
        return Quiet(Result(done.Count > 0 ? $"Set {string.Join(", ", done)} for {string.Join(", ", who.Select(p => p.UserInfo.Username))}.{note}" : "Nothing to set."),
            done.Count > 0 && note.Length == 0 && AllSeen(c, who));
    }

    private static JObject Result(string text) => new() { ["result"] = text };

    private static async Task<JObject> Teleport(Conversation c, JObject args)
    {
        var unknown = new List<string>();
        var who = Targets(c, args, unknown);
        if (who.Count == 0) return Result($"No one online matches {string.Join(", ", unknown)}.");
        var ids = string.Join(",", who.Select(p => p.UserInfo.Identifier));
        var names = string.Join(", ", who.Select(p => p.UserInfo.Username));
        string note = unknown.Count > 0 ? $" Nobody online matched {string.Join(", ", unknown)}." : "";
        Spawned.Moved(c.Player, who);

        if (args["home"]?.Type == JTokenType.Boolean && (bool)args["home"])
        {
            // Home is the respawn point; unset (0, 0, 0), the spawn point.
            var homes = new Dictionary<Player, Vector3>();
            foreach (var p in who.Where(p => p.PlayerController != null)) homes[p] = await Home(p);
            if (homes.Count == 0) return Result("None of them has a body to move.");
            c.Moved = homes.Keys.ToList();
            await Effects.BeforeTeleport(c.Moved, p => homes.TryGetValue(p, out var h) ? h : null);
            foreach (var kv in homes) kv.Key.PlayerController.ForceTeleportTo(kv.Value);
            return Result($"Teleported {string.Join(", ", homes.Keys.Select(p => p.UserInfo.Username))} home." + note);
        }

        if (args["to_player"]?.Type == JTokenType.String)
        {
            var named = ((string)args["to_player"]).Trim();
            var target = named.Equals("me", StringComparison.OrdinalIgnoreCase) ? c.Player : World.Find(named);
            if (target == null) return Result($"No one online matches {args["to_player"]}.");
            c.Moved = who;
            c.MovedTo = World.Feet(target);
            var there = c.MovedTo;
            await Effects.BeforeTeleport(who, _ => there);
            if (who.Count > 1 && target.PlayerController != null)
                return Result(Move(who.Where(p => p != target).ToList(), InFront(target)) + $" (to {target.UserInfo.Username})" + note);
            return Result(await Catalog.Run($"player teleport {ids} {target.UserInfo.Identifier}") + note);
        }
        c.MovedTo = null;
        if (args["back"]?.Type == JTokenType.Boolean && (bool)args["back"])
        {
            var going = who.Where(p => p.PlayerController != null && Hall.Before.ContainsKey(p.UserInfo.Identifier)).ToList();
            var stay = who.Except(going).Select(p => p.UserInfo.Username).ToList();
            if (going.Count == 0) return Result($"The Bifrost hasn't taken {names} anywhere to go back from.");
            c.Moved = going;
            await Effects.BeforeTeleport(going, p => Hall.Before[p.UserInfo.Identifier]);
            foreach (var p in going) p.PlayerController.ForceTeleportTo(Hall.Before[p.UserInfo.Identifier]);
            return Result($"Teleported {string.Join(", ", going.Select(p => p.UserInfo.Username))} back to where the Bifrost took them from."
                + (stay.Count > 0 ? $" Not {string.Join(", ", stay)}: the Bifrost didn't take them." : "") + note);
        }
        if (args["cave_layer"] != null && args["cave_layer"].Type is JTokenType.Integer or JTokenType.Float)
        {
            c.Moved = who;
            // Underground: no coming down from above, only held until the cave floor loads.
            await Effects.BeforeTeleport(who, arrive: 0f);
            return Result(await Catalog.Run($"world caves teleport {ids} {(int)args["cave_layer"]}") + note);
        }
        if (args["forest"]?.Type == JTokenType.Boolean && (bool)args["forest"])
        {
            c.Moved = who;
            await Effects.BeforeTeleport(who);
            return Result(await Catalog.Run($"world forest teleport {ids} \"The Forest\"") + note);
        }
        if (args["position"] is JArray xyz && xyz.Count == 3)
        {
            // 0, 0, 0 is inside the ground: it's what the game gives for something unset (a player with no home).
            if (new Vector3((float)xyz[0], (float)xyz[1], (float)xyz[2]).sqrMagnitude < 1f)
                return Result("Not moved: 0, 0, 0 isn't a real place (it means unset, such as no home). Use the spawn point instead.");
            c.Moved = who;
            c.MovedTo = new Vector3((float)xyz[0], (float)xyz[1], (float)xyz[2]);
            var there = c.MovedTo;
            await Effects.BeforeTeleport(who, _ => there);
            return Result(Move(who, new Vector3((float)xyz[0], (float)xyz[1], (float)xyz[2])) + note);
        }
        if (args["place"]?.Type == JTokenType.String)
        {
            var place = Places.Find((string)args["place"]);
            if (place == null)
                return Result($"No place called {args["place"]}. Places: {string.Join(", ", Places.All().Select(p => p.Name).Distinct())}.");
            c.Moved = who;
            c.MovedTo = place.Position;
            await Effects.BeforeTeleport(who, _ => place.Position);
            if (place.Kind == PlaceKind.SpawnArea && who.Count == 1)
                return Result(await Catalog.Run($"player teleport {ids} {place.Area}") + $" ({names} to {place.Name}.)" + note);
            return Result(Move(who, place.Position) + $" ({place.Name})" + note);
        }
        return Result("Say where: place, to_player, cave_layer, forest, position, home or back.");
    }

    // A player's respawn point, from the console; unset, the spawn point.
    private static async Task<Vector3> Home(Player p)
    {
        var text = await Catalog.Run($"player get-home {p.UserInfo.Identifier}");
        var parts = (text ?? "").Trim('[', ']', ' ').Split(',');
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (parts.Length == 3 && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, inv, out float x)
            && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, inv, out float y)
            && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, inv, out float z) && new Vector3(x, y, z).sqrMagnitude > 1f)
            return new Vector3(x, y, z);
        var spawn = Places.All().FirstOrDefault(pl => pl.Kind == PlaceKind.SpawnArea);
        return spawn?.Position ?? p.PlayerController.PlayerFeetPosition;
    }

    // Home (the respawn point) where each stands now.
    private static async Task<JObject> SetHome(Conversation c, JObject args)
    {
        var unknown = new List<string>();
        var who = Targets(c, args, unknown).Where(p => p.PlayerController != null).ToList();
        if (who.Count == 0) return Result(unknown.Count > 0 ? $"No one online matches {string.Join(", ", unknown)}." : "None of them has a body.");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var p in who)
        {
            var f = p.PlayerController.PlayerFeetPosition;
            await Catalog.Run($"player set-home {p.UserInfo.Identifier} {f.x.ToString("F1", inv)},{(f.y + 0.2f).ToString("F1", inv)},{f.z.ToString("F1", inv)}");
        }
        return Quiet(Result($"Home set for {string.Join(", ", who.Select(p => p.UserInfo.Username))} where they stand."));
    }

    // The speaker's last action, reversed.
    private static async Task<JObject> Undo(Conversation c)
    {
        var last = Spawned.Take(c.Player);
        if (last == null) return Result("Nothing to undo: Heimdall hasn't made or moved anything for them since it started.");
        if (last.Made.Count > 0) return Quiet(Result($"Undone: removed {Spawned.Remove(last.Made)} thing(s) it made."));
        var back = last.From.Where(kv => kv.Key?.PlayerController != null).ToList();
        if (back.Count == 0) return Result("Nothing to undo: whoever it moved has gone.");
        c.Moved = back.Select(kv => kv.Key).ToList();
        await Effects.BeforeTeleport(c.Moved, p => last.From.TryGetValue(p, out var f) ? f : null);
        foreach (var kv in back) kv.Key.PlayerController.ForceTeleportTo(kv.Value);
        Effects.AfterTeleport(c.Moved);
        return Quiet(Result($"Undone: {string.Join(", ", c.Moved.Select(p => p.UserInfo.Username))} back where they were."), c.Moved.Contains(c.Player));
    }

    private static JObject CleanUp(Conversation c, JObject args)
    {
        var unknown = new List<string>();
        var who = Targets(c, args, unknown);
        if (who.Count == 0) return Result($"No one online matches {string.Join(", ", unknown)}.");
        float radius = Mathf.Clamp(args["radius"]?.Type is JTokenType.Float or JTokenType.Integer ? (float)args["radius"] : 10f, 1f, 50f);
        int n = who.Where(p => p.PlayerController != null).Sum(p => Spawned.Clear(p.PlayerController.PlayerFeetPosition, radius));
        return Quiet(Result(n > 0 ? $"Removed {n} thing(s) Heimdall made within {radius:F0} m." : $"Nothing Heimdall made within {radius:F0} m."), n > 0);
    }

    // The game's potion-style teleport, which waits for the chunk to load on the player's side.
    // The game's potion-style teleport, which waits for the chunk to load on the player's side. A group is spread out
    // around the spot (Spread), not stacked on it.
    private static string Move(List<Player> who, Vector3 to)
    {
        var bodies = who.Where(p => p.PlayerController != null).ToList();
        var spots = Spread(to, bodies.Count);
        for (int i = 0; i < bodies.Count; i++) bodies[i].PlayerController.ForceTeleportTo(spots[i]);
        return bodies.Count > 0
            ? $"Teleported {string.Join(", ", bodies.Select(p => p.UserInfo.Username))} to {to.x:F0}, {to.y:F0}, {to.z:F0}"
              + (bodies.Count > 1 ? $", spread within {Config.GroupRadius:F0} m." : ".")
            : "None of them has a body to move.";
    }

    // Spots for a group: the first on the centre, the rest in a ring around it, inside the group radius ("us"), each
    // dropped onto the ground below it when the server has that ground loaded (else at the centre's height).
    private static List<Vector3> Spread(Vector3 centre, int count)
    {
        var spots = new List<Vector3> { centre };
        if (count <= 1) return spots;
        float radius = Mathf.Min(Mathf.Max(1f, Config.GroupRadius - 0.5f), 1.5f + 0.25f * count);
        for (int i = 1; i < count; i++)
        {
            float angle = 2f * Mathf.PI * (i - 1) / (count - 1);
            var spot = centre + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
            if (Physics.Raycast(spot + Vector3.up * 3f, Vector3.down, out var hit, 8f, ~0, QueryTriggerInteraction.Ignore))
                spot = hit.point + Vector3.up * 0.05f;
            spots.Add(spot);
        }
        return spots;
    }

    // In front of a player, where someone teleported to them stands.
    private static Vector3 InFront(Player target)
    {
        var body = target.PlayerController;
        var flat = Vector3.ProjectOnPlane(body.Head.forward, Vector3.up).normalized;
        return body.PlayerFeetPosition + flat * 1.5f;
    }

    // Gives; when the names don't fit anything, tries again with misheard material names put right.
    private static JObject Give(Conversation c, JObject args)
    {
        var result = GiveAs(c, args);
        var text = (string)result["result"] ?? "";
        if (!text.StartsWith("Several items fit") && !text.StartsWith("No item is like") && !text.StartsWith("There's no material called"))
            return result;
        string item = (string)args["item"], material = (string)args["material"];
        string heardItem = Items.Respell(item), heardMaterial = Items.Respell(material);
        if (heardItem == item && heardMaterial == material) return result;
        Core.Log.Msg($"give: \"{item}\" ({material ?? "no material"}) heard as \"{heardItem}\" ({heardMaterial ?? "no material"}).");
        args["item"] = heardItem;
        if (material != null) args["material"] = heardMaterial;
        return GiveAs(c, args);
    }

    private static JObject GiveAs(Conversation c, JObject args)
    {
        var name = ((string)args["item"] ?? "").Trim();
        // "A metal handle" (or "coal", misheard) as a material: the Cool handles, whose metal is fixed.
        if (((string)args["material"] ?? "").Trim().ToLowerInvariant() is "metal" or "coal" or "cool" && name.IndexOf("handle", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            name = "cool " + name;
            args["material"] = null;
        }
        var material = Items.Material((string)args["material"]);
        if (args["material"]?.Type == JTokenType.String && material == null && ((string)args["material"]).Trim().Length > 0)
            return Result($"There's no material called {args["material"]}. Materials: {Items.MaterialText}.");
        var prefab = Items.Exact(name);
        if (prefab == null)
        {
            // "Gold Short Sword Blade": the material folded into the name. Either part can be a name players use
            // ("valyum", "metal handle").
            var rest = name;
            var named = Items.SplitMaterial(ref rest);
            var game = Names.Items(name);
            PhysicalMaterial folded = null;
            // The material's own item: "Valyan ingot" is the Evinon Steel Ingot.
            if (game == null && named != null && Items.Exact(Items.Stem(named.name) + " " + rest) is { } own)
                game = new List<string> { own.name };
            else if (game == null && named != null)
            {
                game = Items.Exact(rest) != null ? new List<string> { rest } : Names.Items(rest);
                folded = named;
            }
            if (game?.Count > 1)
                return Result($"Several items fit \"{name}\": {string.Join(", ", game)}. Offer them with choose, then give the one they pick.");
            if (game != null && Items.Exact(game[0]) is { } found)
            {
                prefab = found;
                material ??= folded;
            }
        }
        string picked = null;
        if (prefab == null)
        {
            // A loose name: the clear best match, or the candidates to ask about.
            var rest = name;
            var named = Items.SplitMaterial(ref rest);
            var ranked = Items.Ranked(rest, 6);
            prefab = Items.Clear(rest, ranked);
            if (prefab != null)
            {
                material ??= named;
                picked = prefab.name;
            }
            else if (ranked.Count > 0)
                return Result($"Several items fit \"{name}\": {string.Join(", ", ranked.Select(x => Items.Label(x.prefab)))}. "
                    + "Offer the likely ones with choose, then give the one they pick.");
            else return Result($"No item is like \"{name}\". Try find_items, or ask what it is.");
        }
        var unknown = new List<string>();
        var who = Targets(c, args, unknown);
        if (who.Count == 0) return Result($"No one online matches {string.Join(", ", unknown)}.");
        var item = Packs.ItemOf(prefab);
        var pack = Packs.Choose(Packs.Parse((string)args["pack"]), item, Mathf.Clamp(args["count"]?.Type == JTokenType.Integer ? (int)args["count"] : 1, 1, 300));
        var extra = new List<string>();
        if (pack is Packs.Pack.Pouch or Packs.Pack.Pouches && !Packs.Stacks(item))
        {
            extra.Add($"{prefab.name} doesn't stack, so not in a pouch.");
            pack = Packs.Pack.Loose;
        }
        var bag = pack == Packs.Pack.Bag ? Packs.Bag(item, 300) : null;
        if (pack == Packs.Pack.Bag && bag == null)
        {
            extra.Add($"No bag takes {prefab.name}.");
            pack = Packs.Stacks(item) ? Packs.Pack.Pouch : Packs.Pack.Loose;
        }
        // Loose items are fiddly in numbers; packed ones go up to 300.
        int count = Mathf.Clamp(args["count"]?.Type == JTokenType.Integer ? (int)args["count"] : 1, 1, pack == Packs.Pack.Loose ? 20 : 300);
        if (pack == Packs.Pack.Bag) bag = Packs.Bag(item, count);
        var done = new List<string>();
        var given = new List<Alta.Networking.NetworkEntity>();
        bool materialTook = material == null;
        string madeOf = null;
        void Made(Alta.Networking.NetworkEntity entity)
        {
            if (material != null) materialTook |= Items.Apply(entity, material);
            madeOf ??= string.Join(", ", entity.GetComponentsInChildren<PhysicalMaterialPart>(true)
                .Select(m => m.PhysicalMaterial?.name).Where(n => n != null).Distinct());
        }
        foreach (var p in who)
        {
            var body = p.PlayerController;
            if (body == null) continue;
            var head = body.Head;
            var flat = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            Vector3 Spot(int i) => head.position + flat * 0.5f + Vector3.up * (0.1f * i);
            var spawned = new List<Alta.Networking.NetworkEntity>();
            var parts = new List<string>();
            int left = count;
            if (bag != null)
            {
                var (box, put) = Packs.Fill(bag, item, left, Spot(0), x => Made(x.Entity));
                if (box != null) spawned.Add(box);
                left -= put;
                if (put > 0) parts.Add($"{put} in {("AEIOU".IndexOf(bag.name[0]) >= 0 ? "an" : "a")} {bag.name}");
            }
            if (pack != Packs.Pack.Loose)
            {
                // A pouch of one breaks open, so a last single one goes loose.
                int pouches = 0, inPouches = 0;
                while (left > 1)
                {
                    var (box, put) = Packs.Fill(CommonPrefabs.PouchPrefab, item, left, Spot(spawned.Count), x => Made(x.Entity), overfill: pack == Packs.Pack.Pouch);
                    if (box == null) break;
                    spawned.Add(box);
                    left -= put;
                    pouches++;
                    inPouches += put;
                }
                if (pouches > 0) parts.Add($"{inPouches} in {pouches} pouch{(pouches > 1 ? "es" : "")}");
            }
            if (left > 0) parts.Add($"{left} loose");
            for (; left > 0; left--)
            {
                // As the spawn command does: made without a chunk, given its material, then put in the chunk, so
                // players get it finished.
                var at = Spot(spawned.Count);
                var entity = SpawnHelper.Spawn(prefab, SpawnData.Default, (Alta.Chunks.Chunk)null, at, Quaternion.identity);
                if (entity == null) continue;
                Made(entity);
                entity.Chunk = Alta.Chunks.LocationChunkHelper.GetBestContaining(at);
                spawned.Add(entity);
            }
            if (spawned.Count == 0) continue;
            given.AddRange(spawned);
            var hand = !body.RightController.Interactor.IsInteracting ? body.RightController
                : !body.LeftController.Interactor.IsInteracting ? body.LeftController : null;
            bool held = hand != null && spawned[0].CommonPickup != null;
            if (held) hand.Interactor.StartInteract(spawned[0].CommonPickup, isFromNetwork: false, isForced: true, isForcingHold: true);
            Effects.Puff(held ? hand.transform.position : Spot(0));
            done.Add($"{p.UserInfo.Username} ({string.Join(", ", parts)}; {(held ? "the first in hand" : "in front, hands full")})");
        }
        Spawned.Made(c.Player, given);
        var note = (unknown.Count > 0 ? $" Nobody online matched {string.Join(", ", unknown)}." : "")
            + (extra.Count > 0 ? " " + string.Join(" ", extra) : "")
            + (materialTook ? "" : $" {prefab.name} can't be made of {material.name}, so it's the usual material.");
        var what = material != null && materialTook ? $"{material.name} {prefab.name}" : prefab.name;
        if (picked != null) note += $" (\"{name}\" taken as {picked}.)";
        var made = string.IsNullOrEmpty(madeOf) ? "" : $" Made of: {madeOf}.";
        return Quiet(Result(done.Count > 0 ? $"Gave {count} {what} to {string.Join(", ", done)}.{made}{note}" : "None of them has a body." + note),
            done.Count > 0 && unknown.Count == 0 && (material == null || materialTook) && AllSeen(c, who, 15f));
    }

    private static JObject SavePlace(Conversation c, string name, bool mark)
    {
        if (string.IsNullOrWhiteSpace(name)) return Result("It needs a name.");
        if (World.Feet(c.Player) is not { } at) return Result("You have no body right now.");
        Places.Save(name, at, c.Player.UserInfo.Username);
        Effects.Saved(c.Player, name, at, mark);
        return Quiet(Result($"Saved {name} at {at.x:F0}, {at.y:F0}, {at.z:F0}{(mark ? ", with a rune circle everyone sees" : "")}."));
    }

    private static async Task<JObject> RunCommand(Conversation c, string command, string reason, bool confirmed)
    {
        command = (command ?? "").Trim();
        if (command.Length == 0) return Result("No command given.");
        // Wrong commands come back to the model to fix, rather than to the tablet.
        if (Catalog.Check(command) is { } problem) return Result($"Not run: {problem}");
        if (!Config.IsSafe(command) && !Config.NeedsTablet(command) && !confirmed)
            return Result("Not run: ask them out loud first, in a few words (\"Run time future 2h?\"), and call again with confirmed if they say yes.");
        if (!Config.IsSafe(command) && Config.NeedsTablet(command))
        {
            c.Request(command, reason);
            return Quiet(Result($"Not run yet: it's on their tablet, and runs only if they press Run in the next {Config.ConfirmSeconds} s. "
                + "You'll get a message with the result."));
        }
        Core.Log.Msg($"{c.Player.UserInfo.Username} ran: {command}");
        await Effects.BeforeCommand(command);
        return Result(await Catalog.Run(command));
    }

    private static JObject ServerInfo()
    {
        var server = ServerHandler.Current;
        var process = Process.GetCurrentProcess();
        return new JObject
        {
            ["name"] = server?.ServerInfo?.Name,
            ["players_online"] = World.Online.Count(),
            ["uptime_minutes"] = Math.Round(Time.realtimeSinceStartup / 60),
            ["fps"] = Math.Round(1f / Mathf.Max(Time.smoothDeltaTime, 0.0001f)),
            ["managed_memory_mb"] = GC.GetTotalMemory(false) / (1024 * 1024),
            ["process_memory_mb"] = process.WorkingSet64 / (1024 * 1024),
            ["mods"] = new JArray(MelonBase.RegisteredMelons.Select(m => $"{m.Info.Name} {m.Info.Version}")),
        };
    }
}
