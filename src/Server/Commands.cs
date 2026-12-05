using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Alta.Console;

namespace Heimdall;

[Module("heimdall", "Heimdall: the voice assistant for admins")]
public static class Commands
{
    [ServerOnly]
    [Command("status", "Conversations open, the model, and whether there's a key.")]
    private static string Status()
    {
        var s = new StringBuilder($"Heimdall {Core.Version}. Model {Config.Model}, voice {Config.Voice}. ");
        s.Append($"Key {(Config.Key() != null ? "found" : "missing (" + Config.KeyPath + ")")}. Roles: {string.Join(", ", Config.Roles)}. ");
        s.Append($"{Conversation.Count} conversation(s) open. Debug {(Config.Debug ? "on" : "off")}.");
        foreach (var c in Conversation.Each)
            s.Append($"\n{c.Player.UserInfo.Username}: {c.Model}, {(c.Busy ? "busy" : "idle")}, last used {UnityEngine.Time.realtimeSinceStartup - c.LastUsed:F0} s ago.");
        return s.ToString();
    }

    [ServerOnly]
    [Command("check", "Open a Gemini session to see that the key, the model and the connection work.")]
    private static async System.Threading.Tasks.Task<string> Check()
    {
        var key = Config.Key();
        if (key == null) return $"No key: put one in {Config.KeyPath}.";
        var done = new System.Threading.Tasks.TaskCompletionSource<string>();
        using var live = new Live();
        live.Received += m => { if (m["setupComplete"] != null) done.TrySetResult(null); };
        live.Closed += why => done.TrySetResult(why);
        var setup = new Newtonsoft.Json.Linq.JObject
        {
            ["setup"] = new Newtonsoft.Json.Linq.JObject { ["model"] = Config.Model.StartsWith("models/") ? Config.Model : "models/" + Config.Model },
        };
        var started = DateTime.UtcNow;
        try
        {
            await live.Open(key, setup);
        }
        catch (Exception e)
        {
            return $"Couldn't connect: {e.GetBaseException().Message}";
        }
        var finished = await System.Threading.Tasks.Task.WhenAny(done.Task, System.Threading.Tasks.Task.Delay(15000));
        if (finished != done.Task) return "Connected, but Gemini didn't answer the setup within 15 s.";
        return done.Task.Result == null
            ? $"Gemini works: {Config.Model} accepted the session in {(DateTime.UtcNow - started).TotalMilliseconds:F0} ms."
            : $"Gemini refused: {done.Task.Result}";
    }

    [ServerOnly]
    [Command("prompt", "Write the session setup a player would get to UserData/Heimdall/prompt.json, with its size.")]
    private static string ShowPrompt(Player player)
    {
        var setup = Prompt.Setup(player);
        var file = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "prompt.json");
        File.WriteAllText(file, setup.ToString());
        int text = Prompt.Text(player).Length, tools = Tools.Offered().ToString(Newtonsoft.Json.Formatting.None).Length;
        return $"Instructions {text} characters, tools {tools} (about {(text + tools) / 4} tokens together). Written to {file}.";
    }

    [ServerOnly]
    [Command("local", "Hand a request to the local model as a player would (no voice): what it calls runs, and the reply is shown. No text: write its fixed context to UserData/Heimdall/local-context.txt.")]
    private static async System.Threading.Tasks.Task<string> AskLocal(Player player, string text = "")
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            var context = Local.Context();
            var file = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "local-context.txt");
            File.WriteAllText(file, context);
            return $"Local context {context.Length} characters (about {context.Length / 4} tokens). Written to {file}.";
        }
        if (!Local.On) return "LocalEndpoint is empty: the local model is off.";
        return (await Local.Act(Conversation.For(player), text)).ToString(Newtonsoft.Json.Formatting.None);
    }

    [ServerOnly]
    [Command("ask", "Ask as a player, in text instead of speech. The reply goes to their game and the log.")]
    private static string Ask(Player player, string text)
    {
        Conversation.For(player).Ask(text);
        return $"Asked as {player.UserInfo.Username}: {text}";
    }

    [ServerOnly]
    [Command("ask-wav", "Ask as a player with a recording (16-bit PCM WAV, any rate), as if they'd said it.")]
    private static string AskWav(Player player, string path)
    {
        var pcm = Wav.Read(path, Wire.MicRate);
        var c = Conversation.For(player);
        c.Begin();
        for (int at = 0; at < pcm.Length; at += 1600)
        {
            int n = Math.Min(1600, pcm.Length - at);
            var chunk = new short[n];
            Array.Copy(pcm, at, chunk, 0, n);
            c.SendAudio(chunk, n);
        }
        c.Finish();
        return $"Sent {pcm.Length / (float)Wire.MicRate:F1} s of audio as {player.UserInfo.Username}.";
    }

    [ServerOnly]
    [Command("where", "What the assistant sees of a player.")]
    private static string Where(Player player) => World.Describe(player, null).ToString(Newtonsoft.Json.Formatting.None);

    [ServerOnly]
    [Command("answer", "Press Run (true) or Cancel (false) on a player's oldest tablet request, from the console.")]
    private static string Answer(Player player, bool run)
    {
        var c = Conversation.For(player);
        uint id = c.Oldest;
        if (id == 0) return $"{player.UserInfo.Username} has nothing waiting on the tablet.";
        c.Answer(id, run);
        return run ? "Pressed Run." : "Pressed Cancel.";
    }

    [ServerOnly]
    [Command("pick", "Pick an option on a player's oldest tablet choice, from the console (empty: none of them).")]
    private static string PickOption(Player player, string option = "")
    {
        var c = Conversation.For(player);
        uint id = c.OldestChoice;
        if (id == 0) return $"{player.UserInfo.Username} has no choice waiting on the tablet.";
        c.Pick(id, option);
        return $"Picked \"{option}\".";
    }

    [ServerOnly]
    [Command("survey", "Load the overworld cells within cells of the spawn, around spawn areas and the named chunks, to find the skill shrines (minutes; best with nobody on).")]
    private static async System.Threading.Tasks.Task<string> Survey(int cells = 6)
    {
        try
        {
            return await Shrines.Survey(cells);
        }
        catch (Exception e)
        {
            Core.Log.Error($"Survey failed: {e}");
            return "Survey failed: " + e;
        }
    }

    [ServerOnly]
    [Command("voice", "Change the voice (a Gemini preset, such as Iapetus); new conversations use it, and it's saved.")]
    private static string SetVoice(string name)
    {
        Config.Voice = name.Trim();
        MelonLoader.MelonPreferences.Save();
        foreach (var c in Conversation.Each.ToList()) Conversation.End(c.Player);
        return $"Voice is now {Config.Voice}; the next question starts a conversation with it.";
    }

    [ServerOnly]
    [Command("pointing", "Who a player points (or looks) at right now, as the assistant would see it.")]
    private static string ShowPointing(Player player)
    {
        var found = Pointing.Now(player);
        if (found.Count == 0) return $"{player.UserInfo.Username} isn't pointing or looking at a player.";
        return $"{player.UserInfo.Username} is {(found[0].ByHand ? "pointing" : "looking")} at: "
            + string.Join(", ", found.Select(s => $"{s.Target.UserInfo.Username} ({s.Distance:F0} m, {s.Angle:F1} degrees off)"));
    }

    [ServerOnly]
    [Command("places", "Every place the assistant knows.")]
    private static string ListPlaces() =>
        string.Join("\n", Places.All().Select(p => $"{Places.Describe(p)} at {p.Position.x:F0}, {p.Position.y:F0}, {p.Position.z:F0}"));

    [ServerOnly]
    [Command("showplaces", "Light up the places within 500 m of a player, for them alone, for 15 s.")]
    private static string ShowPlaces(Player player) => $"Lit {Effects.ShowPlaces(player, Places.All())} places for {player.UserInfo.Username}.";

    [ServerOnly]
    [Command("bifrost", "Open the Bifrost on a player, as Heimdall does (everyone and everything near them goes up to its bridge); or close it now (close true).")]
    private static string Bifrost(Player player, bool close = false)
    {
        if (close)
        {
            Hall.Close("closed from the console");
            return "Closed the Bifrost.";
        }
        _ = Hall.Take(player);
        return $"Opening the Bifrost for {player.UserInfo.Username}.";
    }

    [ServerOnly]
    [Command("bifrost-status", "For other mods: closed, or open x y z halfWidth halfLength (the bridge's middle and half sizes).")]
    private static string BifrostStatus() => Hall.Status();

    [ServerOnly]
    [Command("bifrost-send", "Send everyone on the Bifrost bridge down to a point, spread in rings around it.")]
    private static string BifrostSend(float x, float y, float z, float spread = 6f) => Hall.Send(new UnityEngine.Vector3(x, y, z), spread);

    [ServerOnly]
    [Command("bifrost-back", "Send everyone on the Bifrost bridge back where it took them from.")]
    private static string BifrostBack() => Hall.Back();

    [ServerOnly]
    [Command("bifrost-keep", "A keeper is on the bridge (call every few seconds): without an admin or a keeper, it sends everyone back.")]
    private static string BifrostKeep(Player player) => Hall.Keep(player);

    [ServerOnly]
    [Command("say","Heimdall says a line to a player, or to everyone (all): on screen for everyone, out loud for those with the Heimdall client. Quote the text.")]
    private static string Say(string who, string text)
    {
        var unknown = new List<string>();
        var to = World.Resolve(new[] { who }, null, unknown).Where(p => p != null).ToList();
        if (to.Count == 0) return unknown.Count > 0 ? $"No one online called {who}." : "No one is online.";
        if (string.IsNullOrWhiteSpace(text)) return "Nothing to say.";
        Announce.Say(to, text.Trim());
        return $"Heimdall says to {string.Join(", ", to.Select(p => p.UserInfo.Username))}: {text.Trim()}";
    }

    [ServerOnly]
    [Command("skill", "Give a player a skill by name (and the skills it needs first), without spending points. Any tree's, mods' skills too.")]
    private static string Skill(Player player, string name)
    {
        if (player.ProgressionManager == null) return $"{player.UserInfo.Username} has no skills to change.";
        var slot = Skills.Find(name);
        if (slot == null) return $"No skill called {name}. Skills: {Skills.Names()}.";
        var got = Skills.Unlock(player, slot);
        return got.Count > 0 ? $"{player.UserInfo.Username} now has {string.Join(", ", got)} ({slot.Path})." : $"{player.UserInfo.Username} already has {slot.Name}.";
    }

    [ServerOnly]
    [Command("commands", "The command list the assistant gets (built again, for after a mod adds commands).")]
    private static string ListCommands()
    {
        Catalog.Reset();
        var text = Catalog.Text;
        var file = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "commands.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, text);
        return $"{Catalog.Count} commands, {text.Length} characters, written to {file}.";
    }

    [ServerOnly]
    [Command("forget", "Close a player's conversation, so the next question starts fresh.")]
    private static string Forget(Player player)
    {
        Conversation.End(player);
        return $"Closed {player.UserInfo.Username}'s conversation.";
    }

    [ServerOnly]
    [Command("debug", "Log every message to and from Gemini (without audio).")]
    private static string Debug(bool on)
    {
        Config.Debug = on;
        return $"Heimdall debug {(on ? "on" : "off")}.";
    }
}

// 16-bit PCM WAVs: reading one as mono at a given rate, and writing mono.
internal static class Wav
{
    public static void Write(string path, short[] samples, int rate)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF".ToCharArray());
        w.Write(36 + samples.Length * 2);
        w.Write("WAVEfmt ".ToCharArray());
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data".ToCharArray());
        w.Write(samples.Length * 2);
        foreach (var s in samples) w.Write(s);
    }

    public static short[] Read(string path, int rate)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (new string(r.ReadChars(4)) != "RIFF") throw new InvalidDataException("Not a WAV file.");
        r.ReadInt32();
        if (new string(r.ReadChars(4)) != "WAVE") throw new InvalidDataException("Not a WAV file.");
        int channels = 1, sampleRate = 16000, bits = 16;
        while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
        {
            var id = new string(r.ReadChars(4));
            int size = r.ReadInt32();
            if (id == "fmt ")
            {
                r.ReadInt16();
                channels = r.ReadInt16();
                sampleRate = r.ReadInt32();
                r.ReadInt32();
                r.ReadInt16();
                bits = r.ReadInt16();
                r.BaseStream.Position += size - 16;
            }
            else if (id == "data")
            {
                if (bits != 16) throw new InvalidDataException("Only 16-bit PCM WAVs.");
                int frames = size / (2 * channels);
                var mono = new short[frames];
                for (int i = 0; i < frames; i++)
                {
                    int sum = 0;
                    for (int ch = 0; ch < channels; ch++) sum += r.ReadInt16();
                    mono[i] = (short)(sum / channels);
                }
                return Conversation.Resample(mono, sampleRate, rate);
            }
            else r.BaseStream.Position += size + (size & 1);
        }
        throw new InvalidDataException("No audio in the WAV.");
    }
}
