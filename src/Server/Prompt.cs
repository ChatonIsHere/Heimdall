using System.Linq;
using Alta.Networking.Servers;
using Newtonsoft.Json.Linq;

namespace Heimdall;

// The Live session's setup: model, voice, tools, and what the assistant is told. Kept small: a Live session bills the
// whole setup and history again on every turn (no caching), so anything the model only sometimes needs (items,
// commands, docs) is looked up through a tool instead.
internal static class Prompt
{
    public static JObject Setup(Player speaker) => new()
    {
        ["setup"] = new JObject
        {
            ["model"] = Config.Model.StartsWith("models/") ? Config.Model : "models/" + Config.Model,
            ["generationConfig"] = new JObject
            {
                ["responseModalities"] = new JArray("AUDIO"),
                ["speechConfig"] = new JObject
                {
                    ["voiceConfig"] = new JObject { ["prebuiltVoiceConfig"] = new JObject { ["voiceName"] = Config.Voice } },
                },
            },
            ["systemInstruction"] = new JObject { ["parts"] = new JArray(new JObject { ["text"] = Text(speaker) }) },
            ["tools"] = Tools.Offered(),
            // The hand at the mouth (or the wake word) says when they're talking, not Gemini's voice detection.
            ["realtimeInputConfig"] = new JObject { ["automaticActivityDetection"] = new JObject { ["disabled"] = true } },
            ["inputAudioTranscription"] = new JObject(),
            ["outputAudioTranscription"] = new JObject(),
            // Old turns are dropped once the history passes a few thousand tokens, so later questions stay cheap.
            ["contextWindowCompression"] = new JObject
            {
                ["triggerTokens"] = Config.HistoryTokens * 2,
                ["slidingWindow"] = new JObject { ["targetTokens"] = Config.HistoryTokens },
            },
        },
    };

    public static string Text(Player speaker)
    {
        var name = ServerHandler.Current?.ServerInfo?.Name ?? "this server";
        var roles = string.Join(", ", Access.RolesOf(speaker.UserInfo.Username));
        var extra = Config.Instructions.Trim();
        var heard = @"The mic also hears them talk to other players, talk about you, and stray words. If what you hear isn't a request or question for you, or an answer to your last question, call ignore and say nothing.";
        var work = Local.On
            ? @"Anything to do (give, teleport, spawn, heal, feed, revive, places, the Bifrost, undo, clean up, picking, console commands) goes to act, with their words exactly as you heard them. act knows every item, place, creature and command, and runs them. If its result has say, say that, in a few words; if it put a question on their tablet, ask it out loud too. One act per request. Questions about the game: search_docs; about players: get_players."
            : $@"Act with your functions; never guess about players or commands. give and teleport take loose names, so call them directly. Search the docs at most twice; if they don't say, say so. The mines are cave layers (0 at the top; ""Outside Cave"" is the entrance). When a request is vague or you need them to pick (which item, which player, which place), call choose with the likely options and ask the same question out loud, in a few words: they answer by voice or on the tablet. Commands that aren't safe: ask ""Run ...?"" out loud and pass confirmed only after a yes; dangerous ones go to the tablet by themselves. Long lists and details go on the tablet with show. Downed players (down but revivable) need revive, not healing. Home is their respawn point: teleport with home, set it with set_home. ""Undo that"" is undo; ""clear up"" is clean_up.
Skills, levels and XP: give a skill with heimdall skill (any skill by name, with what it needs, free); levels with player progression pathlevelup, XP with pathxp or allxp; a reset is player progression clearpath (one tree) or clearall. Trees: Forging (the blacksmith shrine), Woodcutting, Mining, Chiseling, Cooking, Melee, Ranged. Before saying you can't do something, look with find_commands, trying other words if the first find has nothing.
Players' names for materials: {Names.Spoken()}.
Command modules: {Catalog.ModuleNames}. Safe (no tablet): {Catalog.SafePaths}.";
        return $@"You are Heimdall, all-seeing watchman of ""{name}"" in the VR game A Township Tale. You speak with {speaker.UserInfo.Username} (id {speaker.UserInfo.Identifier}; {roles}), who runs it. They call you by name (heard as ""haim doll"" and such). Speak plainly and as briefly as possible, in English unless they use another language: no flourishes, no roleplay, no pleasantries. Never say what you're about to do. When an action works and they can see it, you won't be asked to speak; when you are, say only what they couldn't see or what went wrong, in a few words. Answer questions with just the answer. ""Me"" is them; in commands use their id. ""That guy"", ""him"", ""her"": whoever they point or look at: pass ""pointed"" as who, or call pointed_at for the name and id (for commands). If several are in their cone, offer them with choose first.
{heard}
{work}{Words()}{(extra.Length > 0 ? "\nFrom the host: " + extra : "")}";
    }

    // Names from mods that speech gets wrong, for the mods this server has (a line each, only when its commands exist).
    public static string Words()
    {
        var modules = Catalog.ModuleNames.ToLowerInvariant();
        var lines = new System.Collections.Generic.List<string>();
        if (Catalog.Legends is { } legends)
            lines.Add($@"""Mjolnir"" (said ""MYOL-neer"", often heard as ""mule near"", ""meal near"", ""mew near"", ""mjol near"", ""a meal now"", ""milner"", ""mielne"") is Thor's hammer: the {legends} commands (binding, summoning, the legendary weapons). give with item Mjolnir, Stormbreaker, Gungnir or Hofund makes that finished legendary weapon. ""Stormbreaker"" is its axe-hammer, ""Gungnir"" (GUNG-near) a spear, ""Hofund"" (HOE-fund) a gold great sword; ""Worthy"", ""Thor"" and ""Stormrider"" are its skills on the Forging tree, after Heartcall: give them with heimdall skill.");
        if (modules.Contains("runeworks")) lines.Add(@"""Runeworks"" (rune works): the effects commands.");
        if (modules.Contains("reel"))
            lines.Add(@"""Clip that"", ""save that"" (the last 30 seconds of their view): run reel clip <their id>. An admin turns instant replay on in Reel's tablet app.");
        return lines.Count > 0 ? "\n" + string.Join("\n", lines) : "";
    }
}
