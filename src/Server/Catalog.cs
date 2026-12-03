using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Alta.Console;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using UnityEngine;

namespace Heimdall;

// The console's commands as text for the prompt, and running one.
internal static class Catalog
{
    private static string _text;
    public static int Count { get; private set; }

    // One line per command: "player teleport <players:PlayerList> <target:Player> - description [safe]". Made once,
    // after every mod has added its modules.
    public static string Text => _text ??= Build();

    // The context commands run in when none is given (CommandService.Handle makes the same one).
    private static CommandContext _context;
    private static CommandContext Context => _context ??= new CommandContext(ApiAccess.ApiClient?.UserClient?.LoggedInUserInfo);

    private static List<string> _lines;
    private static string _modules;

    private static string Build()
    {
        _lines = new List<string>();
        var modules = new List<string>();
        void Walk(Module m)
        {
            if (!m.RequirementsAreMet(Context)) return;
            foreach (var c in m.Commands)
                if (c.RequirementsAreMet(Context)) _lines.Add(Line(c));
            foreach (var sub in m.Submodules) Walk(sub);
        }
        foreach (var m in CommandService.CommandCollection.Modules.OrderBy(m => m.Name))
        {
            if (!m.RequirementsAreMet(Context)) continue;
            modules.Add(string.IsNullOrEmpty(m.Description) ? m.Name : $"{m.Name} ({m.Description.Replace("\n", " ")})");
            Walk(m);
        }
        Count = _lines.Count;
        _modules = string.Join("; ", modules);
        return string.Join("\n", _lines);
    }

    // The top-level modules with what each is for, one line.
    public static string Modules
    {
        get
        {
            _ = Text;
            return _modules;
        }
    }

    // Module names alone, and the safe commands by path: the prompt's short map of the console.
    public static string ModuleNames
    {
        get
        {
            _ = Text;
            return string.Join(", ", CommandService.CommandCollection.Modules.Where(m => m.RequirementsAreMet(Context)).Select(m => m.Name).OrderBy(n => n));
        }
    }

    // The legendary weapons mod's module: runeforged, or mjolnir (its older name); null without it.
    public static string Legends
    {
        get
        {
            var names = ModuleNames.Split(',').Select(n => n.Trim().ToLowerInvariant()).ToList();
            return new[] { "runeforged", "mjolnir" }.FirstOrDefault(names.Contains);
        }
    }

    public static string SafePaths => string.Join(", ", Config.SafeCommands);

    // The safe commands' lines.
    public static string Safe
    {
        get
        {
            _ = Text;
            return string.Join("\n", _lines.Where(l => l.EndsWith(" [safe]")));
        }
    }

    // The command lines that best match some words, for the model to look up what it needs instead of carrying all
    // of them in every turn.
    public static List<string> Find(string query, int max = 25)
    {
        _ = Text;
        var words = (query ?? "").ToLowerInvariant().Split(new[] { ' ', ',', '-' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 1).ToList();
        if (words.Count == 0) return new List<string>();
        return _lines.Select(l => (l, score: words.Count(w => l.ToLowerInvariant().Contains(w))))
            .Where(x => x.score > 0).OrderByDescending(x => x.score).ThenBy(x => x.l.Length)
            .Take(max).Select(x => x.l).ToList();
    }

    // Command.ToString() adds the parameters itself, in a longer form: build the path from the parent. A module's
    // default command has no name.
    private static string CommandPath(Command c) => ((c.Parent != null ? c.Parent + " " : "") + c.Name).Trim();

    private static string Line(Command c)
    {
        var line = CommandPath(c);
        if (c.Parameters.Count > 0)
            line += " " + string.Join(" ", c.Parameters.Select(p => $"<{p.Name}:{p.Type.Name}{(p.HasDefault ? $"={p.Default ?? "null"}" : "")}>"));
        if (!string.IsNullOrEmpty(c.Description)) line += " - " + c.Description.Replace("\n", " ");
        if (Config.IsSafe(CommandPath(c))) line += " [safe]";
        return line;
    }

    public static void Reset() => _text = null;

    // Null if the line parses as a command; otherwise why not, with the commands it could have meant.
    public static string Check(string command)
    {
        var found = CommandService.Search(CommandService.CommandCollection, command, Context);
        if (found == null || found.Length == 0) return "There's no such command.";
        if (found.Any(r => r.success == CommandResultSuccess.Success)) return null;
        var problems = found.Where(r => r.command != null).SelectMany(r => r.command.Parameters)
            .Where(p => !string.IsNullOrEmpty(p.ParsingError)).Select(p => $"{p.Name}: {p.ParsingError}").Distinct();
        var meant = found.Where(r => r.command != null).Select(r => Line(r.command)).Distinct().Take(6);
        return $"That doesn't parse ({string.Join(", ", found.Select(r => r.success).Distinct())}). "
            + (problems.Any() ? $"Problems: {string.Join("; ", problems)}. " : "")
            + $"It could be: {string.Join(" | ", meant)}";
    }

    private const int MaxText = 6000;

    private static readonly JsonSerializerSettings Json = new()
    {
        ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
        NullValueHandling = NullValueHandling.Ignore,
        Converters = { new StringEnumConverter(), new UnityConverter() },
        Error = (_, e) => e.ErrorContext.Handled = true,
    };

    // Stops writing once there's more than the model will read, so a big object graph can't hold up the game.
    private sealed class Capped : StringWriter
    {
        public override void Write(char value)
        {
            if (GetStringBuilder().Length > MaxText) throw new OperationCanceledException();
            base.Write(value);
        }

        public override void Write(string value)
        {
            if (GetStringBuilder().Length > MaxText) throw new OperationCanceledException();
            base.Write(value);
        }
    }

    private static string ToJson(object value)
    {
        if (value == null) return "Done";
        if (value is string s) return s;
        var writer = new Capped();
        try
        {
            JsonSerializer.Create(Json).Serialize(writer, value);
        }
        catch (OperationCanceledException)
        {
            // Cut below.
        }
        catch (Exception e)
        {
            return value + $" (couldn't show more: {e.Message})";
        }
        return writer.ToString();
    }

    // Vectors as [x, y, z], Unity objects by name: either would otherwise go on forever.
    private sealed class UnityConverter : JsonConverter
    {
        public override bool CanRead => false;

        public override bool CanConvert(Type t) => typeof(UnityEngine.Object).IsAssignableFrom(t)
            || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4) || t == typeof(Quaternion);

        public override void WriteJson(JsonWriter w, object value, JsonSerializer serializer)
        {
            switch (value)
            {
                case Vector2 v: Floats(w, v.x, v.y); break;
                case Vector3 v: Floats(w, v.x, v.y, v.z); break;
                case Vector4 v: Floats(w, v.x, v.y, v.z, v.w); break;
                case Quaternion q: Floats(w, q.eulerAngles.x, q.eulerAngles.y, q.eulerAngles.z); break;
                case UnityEngine.Object o: w.WriteValue(o != null ? o.name : null); break;
                default: w.WriteNull(); break;
            }
        }

        private static void Floats(JsonWriter w, params float[] values)
        {
            w.WriteStartArray();
            foreach (var f in values) w.WriteValue(Math.Round(f, 2));
            w.WriteEndArray();
        }

        public override object ReadJson(JsonReader r, Type t, object existing, JsonSerializer serializer) => throw new NotSupportedException();
    }

    // Runs a console command on the main thread and gives back its result or error, cut to a size the model can use.
    public static async Task<string> Run(string command)
    {
        CommandResult result;
        try
        {
            result = await CommandService.Handle(command);
        }
        catch (Exception e)
        {
            return "Error: " + e.GetBaseException().Message;
        }
        string text;
        if (result.Exception != null) text = "Error: " + result.Exception.GetBaseException().Message;
        // Object results only say their type as text; the websocket console shows them as JSON, so do the same.
        else if (result is DynamicCommandResult dynamic) text = ToJson(dynamic.Result);
        else text = result.ResultString ?? "Done";
        text = text.Replace("[CommandService.Handle] ", "");
        return text.Length > MaxText ? text.Substring(0, MaxText) + "... (cut)" : text;
    }
}
