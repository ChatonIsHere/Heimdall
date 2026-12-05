using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MelonLoader;

namespace Heimdall;

internal static class Config
{
    private static MelonPreferences_Entry<string> _model, _voice, _roles, _safe, _tablet, _instructions, _itemEffect, _aliases, _localEndpoint, _localModel, _localKeepAlive;
    private static MelonPreferences_Entry<int> _idleMinutes, _confirmSeconds;
    private static MelonPreferences_Entry<float> _groupRadius, _pointAngle, _pointDistance, _bifrostLift, _bifrostHeight, _bifrostRadius;
    private static MelonPreferences_Entry<int> _historyTokens, _localContext, _localTimeout;
    private static MelonPreferences_Entry<bool> _debug;

    public static string Model => _model.Value.Trim();
    public static string Voice { get => _voice.Value.Trim(); set => _voice.Value = value; }
    public static string[] Roles => Split(_roles.Value);
    public static string[] SafeCommands => Split(_safe.Value);
    public static string[] TabletWords => Split(_tablet.Value);
    public static string Instructions => _instructions.Value;
    // Words speech gets wrong in item and material names: (as heard, meant).
    public static IEnumerable<(string said, string meant)> Aliases => Split(_aliases.Value)
        .Select(a => a.Split('=')).Where(p => p.Length == 2 && p[0].Trim().Length > 0 && p[1].Trim().Length > 0)
        .Select(p => (p[0].Trim(), p[1].Trim()));
    // A prefab spawned where a given item appears, which every game shows (empty for none).
    public static string ItemEffect => _itemEffect.Value.Trim();
    public static int IdleMinutes => Math.Max(1, _idleMinutes.Value);
    public static int ConfirmSeconds => Math.Max(5, _confirmSeconds.Value);
    public static bool Debug { get => _debug.Value; set => _debug.Value = value; }
    // "Us": the speaker and everyone within this many metres, in the same area.
    public static float GroupRadius => Math.Max(1f, _groupRadius.Value);
    // How high the Bifrost carries a player before a teleport, and lowers them from after (0: no lift).
    public static float BifrostLift => Math.Max(0f, _bifrostLift.Value);
    // How far above the town's ground the Bifrost bridge opens.
    public static float BifrostHeight => Math.Max(30f, _bifrostHeight.Value);
    // "Open the Bifrost" takes everyone and everything within this many metres of the player it opens on.
    public static float BifrostRadius => Math.Max(1f, Math.Min(7f, _bifrostRadius.Value));
    // The pointing cone ("that guy"): its half-angle in degrees and how far it reaches.
    public static float PointAngle => Math.Max(1f, _pointAngle.Value);
    public static float PointDistance => Math.Max(2f, _pointDistance.Value);
    // How much conversation history to keep (tokens); it's trimmed back to this once it doubles.
    public static int HistoryTokens => Math.Max(1000, _historyTokens.Value);

    // The self-hosted model (Ollama) that turns requests into actions; empty endpoint: Gemini does it all.
    public static string LocalEndpoint => _localEndpoint.Value.Trim();
    public static string LocalModel => _localModel.Value.Trim();
    public static string LocalKeepAlive => _localKeepAlive.Value.Trim();
    public static int LocalContext => Math.Max(4096, _localContext.Value);
    public static int LocalTimeout => Math.Max(5, _localTimeout.Value);

    public static string KeyPath => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "gemini_key.txt");

    public static void Init()
    {
        var c = MelonPreferences.CreateCategory("Heimdall");
        _model = c.CreateEntry("Model", "gemini-3.8-live", description: "Gemini Live model id.");
        _voice = c.CreateEntry("Voice", "Iapetus", description: "Gemini prebuilt voice for replies.");
        _roles = c.CreateEntry("Roles", "owner, moderator", description: "Roles in users.json that may use Heimdall.");
        _safe = c.CreateEntry("SafeCommands",
            "player teleport, player list, player list-detailed, player detailed, player count, player list-stats, "
            + "player check-stat, player get-home, player set-stat, player modify-stat, player message, player god-mode, "
            + "world caves teleport, world forest teleport, world forest list, time, help, spawn find, spawn package list, "
            + "heimdall places, heimdall where, mjolnir bind, mjolnir summon, mjolnir unique, "
            + "runeforged bind, runeforged summon, runeforged unique, reel clip",
            description: "Console commands (by their start) that run without asking. Others are confirmed out loud, or on the tablet (TabletWords).");
        _tablet = c.CreateEntry("TabletWords", "delete, remove, destroy, kill, ban, kick, wipe, reset, clear, damage, restart, shutdown, stop, role, roles, whitelist, permission, permissions",
            description: "Commands with any of these words always wait for Run on the tablet; other unsafe ones are confirmed out loud.");
        _itemEffect = c.CreateEntry("ItemEffect", "smoke-puff", description: "A Runeworks effect, played small, where a given item appears (runeworks list shows them); empty for none.");
        _instructions = c.CreateEntry("Instructions", "", description: "Extra instructions for the assistant, such as server rules.");
        _aliases = c.CreateEntry("Aliases", "", description: "Words speech gets wrong in item and material names, as heard=meant, comma separated (\"vallium=valyan, rod stewart=rod slim\"). Names that sound close are fixed without this.");
        _idleMinutes = c.CreateEntry("IdleMinutes", 5, description: "Close a player's conversation after this many idle minutes.");
        _confirmSeconds = c.CreateEntry("ConfirmSeconds", 60, description: "How long a tablet confirmation waits.");
        _groupRadius = c.CreateEntry("GroupRadius", 5f, description: "\"Us\" and \"we\" mean the speaker and everyone within this many metres, in the same area.");
        _bifrostLift = c.CreateEntry("BifrostLift", 30f, description: "Teleports: the Bifrost carries the player this many metres up before they go, and lowers them from as high at the other end (0: no lift).");
        _bifrostHeight = c.CreateEntry("BifrostHeight", 250f, description: "\"Open the Bifrost\": how far above the town's ground its bridge opens, metres.");
        _bifrostRadius = c.CreateEntry("BifrostRadius", 4f, description: "\"Open the Bifrost\": it takes players, creatures and loose items within this many metres of the player (up to 7).");
        _pointAngle = c.CreateEntry("PointAngle", 10f, description: "\"That guy\": the pointing cone's half-angle, degrees (looking uses 70% of it).");
        _pointDistance = c.CreateEntry("PointDistance", 60f, description: "\"That guy\": how far the pointing cone reaches, metres.");
        _historyTokens = c.CreateEntry("HistoryTokens", 3000, description: "Conversation history to keep, in tokens; trimmed back to this once it doubles. Every turn bills all of it.");
        _localEndpoint = c.CreateEntry("LocalEndpoint", "", description: "A self-hosted Ollama (such as http://ollama:11434) that works out what to do, with every item, place, creature and command in its context. Gemini still listens and speaks. Empty: off, Gemini does it all.");
        _localModel = c.CreateEntry("LocalModel", "qwen3:30b-a3b", description: "The Ollama model for LocalEndpoint. Use the same one as other apps on that Ollama, so it isn't swapped in and out.");
        _localContext = c.CreateEntry("LocalContext", 24576, description: "The local model's context size, tokens (num_ctx). Match other apps on that Ollama, or it reloads the model.");
        _localKeepAlive = c.CreateEntry("LocalKeepAlive", "30m", description: "How long Ollama keeps the local model loaded after a request (keep_alive), so the next one is quick.");
        _localTimeout = c.CreateEntry("LocalTimeout", 120, description: "Seconds to wait for the local model on a request. It's loaded when a conversation starts, which can take minutes on a CPU.");
        _debug = c.CreateEntry("Debug", false, description: "Log every message to and from Gemini (audio left out).");
    }

    // The key from UserData/Heimdall/gemini_key.txt, or GEMINI_API_KEY. Never logged.
    public static string Key()
    {
        try
        {
            if (File.Exists(KeyPath))
            {
                var key = File.ReadAllText(KeyPath).Trim();
                if (key.Length > 0) return key;
            }
        }
        catch (Exception e)
        {
            Core.Log.Warning($"Couldn't read {KeyPath}: {e.Message}");
        }
        var env = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
    }

    // Whether a command line starts with one of the safe commands, word for word.
    public static bool IsSafe(string command)
    {
        var words = Words(command);
        return SafeCommands.Any(safe =>
        {
            var s = Words(safe);
            return s.Length > 0 && s.Length <= words.Length && s.Select((w, i) => w == words[i]).All(x => x);
        });
    }

    // Dangerous enough to need the tablet's Run, not a spoken yes.
    public static bool NeedsTablet(string command) => Words(command).Any(w => TabletWords.Contains(w, StringComparer.OrdinalIgnoreCase));

    private static string[] Words(string s) =>
        (s ?? "").ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

    private static string[] Split(string s) =>
        (s ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
}
