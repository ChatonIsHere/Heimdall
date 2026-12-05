using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Heimdall;

// One admin's conversation with Gemini: a Live session kept open between questions, so follow-ups work, and closed
// after Config.IdleMinutes.
internal sealed class Conversation : IDisposable
{
    private static readonly Dictionary<Player, Conversation> All = new();
    private static uint _nextConfirm;

    public Player Player { get; }
    public float LastUsed { get; private set; } = Time.realtimeSinceStartup;
    // Waiting on the tablet or a command. (A turn alone doesn't count: one Gemini never finishes shouldn't keep it open.)
    public bool Busy => _confirms.Count > 0 || _choices.Count > 0 || _tools > 0;
    public string Model { get; private set; }
    // Who they point or look at while talking ("send him to the mines"); the last question's when they didn't.
    public readonly Pointing.Tally Pointed = new();
    private List<Pointing.Sample> _pointedBefore = new();
    // One when it's clear, several when the cone held more than one.
    public List<Pointing.Sample> PointedAt => Pointed.Any ? Pointed.Candidates : _pointedBefore;
    public List<Player> PointedPlayers => PointedAt.Select(s => s.Target).ToList();

    // Who the last teleport moved, for the strike where they land.
    public List<Player> Moved { get; set; } = new();
    // Where the last teleport sent them, when it's a spot (null for caves and the forest).
    public Vector3? MovedTo { get; set; }

    private Live _live;
    private bool _ready, _inTurn, _closeAfterTurn;
    private int _tools;
    private bool _calledThisTurn, _retried;
    // A reply is still to come this turn (a blocking call, or a result that wasn't quiet); the turn ended waiting for it.
    private bool _replyComing, _waiting;
    // The question so far, to ask again if the session drops before answering.
    private readonly List<JObject> _question = new();
    private readonly List<JObject> _pending = new();
    private sealed class Pending
    {
        public string Command;
        public float Until;
    }

    // Commands waiting on the player's tablet, by id.
    private readonly Dictionary<uint, Pending> _confirms = new();
    // Choices waiting on the tablet, by id: the question, until when.
    private readonly Dictionary<uint, (string question, float until)> _choices = new();
    private readonly HashSet<string> _cancelled = new();
    // This turn wasn't meant for Heimdall: no reply goes out.
    private bool _ignored;
    // Choices on the tablet when this turn started: a spoken answer settles them.
    private List<uint> _answering = new();
    // Heimdall's last reply (a question means short answers are expected).
    private string _lastSaid = "";
    // The last few exchanges and what ran, for the local model.
    public readonly List<string> Recent = new();
    private readonly StringBuilder _heard = new(), _said = new();
    private readonly List<short> _voice = new();
    private int _predictor, _index;
    private static readonly int VoiceChunk = Adpcm.SamplesIn(Wire.MaxData);

    private Conversation(Player player) => Player = player;

    public static int Count => All.Count;
    public static IEnumerable<Conversation> Each => All.Values;

    public static Conversation For(Player player)
    {
        if (!All.TryGetValue(player, out var c)) All[player] = c = new Conversation(player);
        return c;
    }

    public static void End(Player player)
    {
        if (player != null && All.TryGetValue(player, out var c)) c.Dispose();
    }

    // Closes conversations nobody has used for a while, and those of players who left.
    public static void Tidy()
    {
        foreach (var c in All.Values.ToList())
        {
            c.Expire();
            bool gone = !World.Online.Contains(c.Player);
            if (gone || (!c.Busy && Time.realtimeSinceStartup - c.LastUsed > Config.IdleMinutes * 60f)) c.Dispose();
        }
    }

    // --- From the player's game ---

    public void Begin()
    {
        LastUsed = Time.realtimeSinceStartup;
        if (!Ensure()) return;
        // A question while the last reply plays cuts it off.
        _voice.Clear();
        if (Pointed.Any) _pointedBefore = Pointed.Candidates;
        Pointed.Clear();
        Pointed.Add(Player);
        _inTurn = true;
        _calledThisTurn = false;
        _retried = false;
        _ignored = false;
        _answering = _choices.Keys.ToList();
        _question.Clear();
        _recording.Clear();
        _heard.Clear();
        _said.Clear();
        Say(new JObject { ["realtimeInput"] = new JObject { ["activityStart"] = new JObject() } });
    }

    public void Mic(byte[] adpcm)
    {
        // The client stops at 30 s; past about a minute, a client that never says End is ignored.
        if (!_inTurn || adpcm == null || _question.Count > 600) return;
        Pointed.Add(Player);
        var pcm = new short[Adpcm.SamplesIn(adpcm.Length)];
        int n = Adpcm.Decode(adpcm, adpcm.Length, pcm);
        SendAudio(pcm, n);
    }

    // Debug: the question's audio as received, saved as UserData/Heimdall/last-question.wav when it ends.
    private readonly List<short> _recording = new();

    public void SendAudio(short[] pcm, int count)
    {
        if (Config.Debug) _recording.AddRange(pcm.Take(count));
        var bytes = new byte[count * 2];
        Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
        Say(new JObject
        {
            ["realtimeInput"] = new JObject
            {
                ["audio"] = new JObject { ["mimeType"] = $"audio/pcm;rate={Wire.MicRate}", ["data"] = Convert.ToBase64String(bytes) },
            },
        });
    }

    public void Finish()
    {
        LastUsed = Time.realtimeSinceStartup;
        if (!_inTurn) return;
        Say(new JObject { ["realtimeInput"] = new JObject { ["activityEnd"] = new JObject() } });
        if (Config.Debug && _recording.Count > 0)
        {
            Core.Guard("save question", () => Wav.Write(System.IO.Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "last-question.wav"), _recording.ToArray(), Wire.MicRate));
            _recording.Clear();
        }
    }

    // Text instead of speech, for testing from the console.
    public void Ask(string text)
    {
        LastUsed = Time.realtimeSinceStartup;
        if (!Ensure()) return;
        _voice.Clear();
        if (Pointed.Any) _pointedBefore = Pointed.Candidates;
        Pointed.Clear();
        Pointed.Add(Player);
        _inTurn = true;
        _calledThisTurn = false;
        _retried = false;
        _ignored = false;
        _answering = _choices.Keys.ToList();
        _question.Clear();
        _heard.Clear().Append(text);
        _said.Clear();
        Say(new JObject
        {
            ["clientContent"] = new JObject
            {
                ["turns"] = new JArray(new JObject { ["role"] = "user", ["parts"] = new JArray(new JObject { ["text"] = text }) }),
                ["turnComplete"] = true,
            },
        });
    }

    // Puts a command on the player's tablet. It runs when they press Run, and the assistant is told how it went.
    // Offers options on the player's tablet; the pick comes back to the assistant as a message.
    public string Choose(string question, List<string> options)
    {
        options = options.Select(o => (o ?? "").Trim()).Where(o => o.Length > 0).Distinct().Take(6).ToList();
        if (options.Count < 2) return "Give at least two options.";
        uint id = ++_nextConfirm;
        _choices[id] = (question, Time.realtimeSinceStartup + Config.ConfirmSeconds);
        Wire.SendTo(Player, new Frame { Kind = (uint)FrameKind.Choice, Id = id, Text = (question ?? "") + "\n" + string.Join("\n", options) });
        return $"On their tablet: \"{question}\" ({string.Join(", ", options)}). Ask it out loud now, in a few words; they answer by voice or on the tablet.";
    }

    // The choices this turn answered out loud leave the tablet.
    private void Settle()
    {
        foreach (var id in _answering)
            if (_choices.Remove(id)) Wire.SendTo(Player, new Frame { Kind = (uint)FrameKind.Dismiss, Id = id });
        _answering.Clear();
    }

    // The words weren't meant for Heimdall: nothing more is said this turn.
    public JObject Ignore()
    {
        _ignored = true;
        _voice.Clear();
        var keep = _outgoing.Where(f => f.Kind != (uint)FrameKind.Voice).ToList();
        _outgoing.Clear();
        foreach (var f in keep) _outgoing.Enqueue(f);
        return new JObject { ["result"] = "Ignored.", ["quiet"] = true };
    }

    // Heimdall's last reply asked whether to run a command ("Run time future 2h?").
    public bool AskedToRun => _lastSaid.StartsWith("Run", StringComparison.OrdinalIgnoreCase) && _lastSaid.TrimEnd().EndsWith("?");

    // A short answer is expected: Heimdall just asked something, or a choice is waiting.
    private bool Answering => _lastSaid.TrimEnd().EndsWith("?") || _choices.Count > 0;

    public void Remember(string line)
    {
        Recent.Add(line.Length > 300 ? line.Substring(0, 300) + "..." : line);
        if (Recent.Count > 8) Recent.RemoveAt(0);
    }

    // The oldest choice on the tablet, for answering from the console. 0 when there's none.
    public uint OldestChoice => _choices.Count > 0 ? _choices.Keys.Min() : 0;

    public void Pick(uint id, string option)
    {
        LastUsed = Time.realtimeSinceStartup;
        if (!_choices.TryGetValue(id, out var choice)) return;
        _choices.Remove(id);
        // "I'll say it": their spoken answer is the next question.
        if (string.IsNullOrEmpty(option)) Tell($"(The tablet) For \"{choice.question}\" they'll answer out loud.", respond: false);
        else Tell($"(The tablet) For \"{choice.question}\" they picked: {option}. Go on with that.", respond: true);
    }

    // Puts information on the player's tablet.
    public string Show(string title, List<string> lines)
    {
        Wire.SendTo(Player, new Frame { Kind = (uint)FrameKind.Show, Text = (title ?? "") + "\n" + string.Join("\n", lines ?? new List<string>()) });
        return "Shown on their tablet.";
    }

    public void Request(string command, string reason)
    {
        uint id = ++_nextConfirm;
        _confirms[id] = new Pending { Command = command, Until = Time.realtimeSinceStartup + Config.ConfirmSeconds };
        Wire.SendTo(Player, new Frame { Kind = (uint)FrameKind.Confirm, Id = id, Text = command + "\n" + (reason ?? "") });
    }

    public async void Answer(uint id, bool run)
    {
        LastUsed = Time.realtimeSinceStartup;
        if (!_confirms.TryGetValue(id, out var request))
        {
            Status("That request had expired, so it didn't run.", error: true);
            return;
        }
        _confirms.Remove(id);
        if (!run)
        {
            Tell($"(The tablet) They pressed Cancel, so \"{request.Command}\" didn't run.", respond: false);
            return;
        }
        string result;
        _tools++;
        try
        {
            Core.Log.Msg($"{Player.UserInfo.Username} confirmed: {request.Command}");
            await Effects.BeforeCommand(request.Command);
            result = await Catalog.Run(request.Command);
        }
        catch (Exception e)
        {
            result = "Error: " + e.GetBaseException().Message;
        }
        finally
        {
            _tools--;
        }
        bool failed = result.StartsWith("Error") || result.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0;
        Status($"Ran {request.Command}: {result}", error: failed);
        // They pressed Run and the tablet shows the result: only a failure is worth saying.
        Tell($"(The tablet) They pressed Run. \"{request.Command}\" gave: {result}" + (failed ? "\nSay what went wrong in a few words." : ""), respond: failed);
    }

    // The oldest request on the tablet, for answering from the console. 0 when there's none.
    public uint Oldest => _confirms.Count > 0 ? _confirms.Keys.Min() : 0;

    // Drops tablet requests nobody answered in time.
    private void Expire()
    {
        foreach (var id in _choices.Where(p => Time.realtimeSinceStartup > p.Value.until).Select(p => p.Key).ToList())
        {
            _choices.Remove(id);
            Wire.SendTo(Player, new Frame { Kind = (uint)FrameKind.Dismiss, Id = id });
        }
        foreach (var id in _confirms.Where(p => Time.realtimeSinceStartup > p.Value.Until).Select(p => p.Key).ToList())
            _confirms.Remove(id);
    }

    // Something for the assistant to know; with respond, to answer out loud.
    private void Tell(string text, bool respond)
    {
        if (_live == null) return;
        if (respond)
        {
            _inTurn = true;
            _ignored = false;
            _calledThisTurn = false;
            _heard.Clear().Append(text);
            _said.Clear();
        }
        Send(new JObject
        {
            ["clientContent"] = new JObject
            {
                ["turns"] = new JArray(new JObject { ["role"] = "user", ["parts"] = new JArray(new JObject { ["text"] = text }) }),
                ["turnComplete"] = respond,
            },
        });
    }

    // --- The Gemini session ---

    private bool Ensure()
    {
        if (_live != null && !_closeAfterTurn) return true;
        Close();
        var key = Config.Key();
        if (key == null)
        {
            Status($"No Gemini key on the server: put one in {Config.KeyPath}.", error: true);
            return false;
        }
        _live = new Live();
        _ready = false;
        _closeAfterTurn = false;
        Model = Config.Model;
        var live = _live;
        live.Received += m => { if (_live == live) Handle(m); };
        live.Closed += why => { if (_live == live) Lost(why); };
        Local.Warm(this);
        var setup = Prompt.Setup(Player);
        if (Config.Debug) Core.Log.Msg($"Gemini setup for {Player.UserInfo.Username}: {setup.ToString().Length} characters.");
        live.Open(key, setup).ContinueWith(t =>
        {
            if (t.IsFaulted) MainThread.Post(() => { if (_live == live) Lost(t.Exception?.GetBaseException().Message); });
        });
        return true;
    }

    // Part of the question: kept until it's answered.
    private void Say(JObject message)
    {
        _question.Add(message);
        Send(message);
    }

    private void Send(JObject message)
    {
        if (_live == null) return;
        if (!_ready) _pending.Add(message);
        else _live.Post(message);
    }

    private void Handle(JObject m)
    {
        if (Config.Debug) Core.Log.Msg($"Gemini: {Trimmed(m)}");
        if (m["setupComplete"] != null)
        {
            _ready = true;
            foreach (var p in _pending) _live.Post(p);
            _pending.Clear();
        }
        if (m["serverContent"] is JObject content) Content(content);
        if (m["toolCall"]?["functionCalls"] is JArray calls)
            foreach (JObject call in calls) _ = Call(call);
        if (m["toolCallCancellation"]?["ids"] is JArray ids)
            foreach (var id in ids) _cancelled.Add((string)id);
        if (m["goAway"] != null) _closeAfterTurn = true;
    }

    private void Content(JObject content)
    {
        if (content["inputTranscription"]?["text"] is JValue heard) _heard.Append((string)heard);
        if (content["outputTranscription"]?["text"] is JValue said) _said.Append((string)said);
        if (content["modelTurn"]?["parts"] is JArray parts)
        {
            foreach (var part in parts)
            {
                if (part["inlineData"] is not JObject data || !((string)data["mimeType"] ?? "").StartsWith("audio/")) continue;
                Voice(Convert.FromBase64String((string)data["data"] ?? ""), Rate((string)data["mimeType"]));
            }
        }
        if ((bool?)content["interrupted"] == true) _voice.Clear();
        if ((bool?)content["turnComplete"] == true) TurnDone();
    }

    private void TurnDone()
    {
        FlushVoice(all: true); // queues Done after the last of the voice
        LastUsed = Time.realtimeSinceStartup;
        // A turn that only called functions: the answer comes in the next one.
        if (_said.Length == 0 && _calledThisTurn && (_replyComing || _tools > 0))
        {
            _waiting = true;
            return;
        }
        EndTurn();
    }

    private void EndTurn()
    {
        _waiting = _replyComing = false;
        _inTurn = false;
        _question.Clear();
        if (_ignored)
        {
            // Not for Heimdall: logged and noted on the tablet, never spoken.
            Core.Log.Msg($"{Player.UserInfo.Username}: \"{OneLine(_heard)}\" -> ignored (not meant for Heimdall)");
            Wire.SendTo(Player, new Frame { Kind = (uint)FrameKind.Status, Text = $"You: {OneLine(_heard)}\n(Ignored: not meant for Heimdall.)" });
            if (_closeAfterTurn) Close();
            return;
        }
        if (_heard.Length > 0) Settle();
        _lastSaid = OneLine(_said);
        Remember($"They said: {OneLine(_heard)} / Heimdall said: {_lastSaid}");
        Core.Log.Msg($"{Player.UserInfo.Username}: \"{OneLine(_heard)}\" -> \"{OneLine(_said)}\"");
        // The exchange on the tablet's home page, so a misheard question is easy to spot.
        if (_said.Length > 0)
            Wire.SendTo(Player, new Frame { Kind = (uint)FrameKind.Status, Text = $"You: {OneLine(_heard)}\nHeimdall: {OneLine(_said)}" });
        if (_closeAfterTurn) Close();
    }

    private async Task Call(JObject call)
    {
        var id = (string)call["id"];
        var name = (string)call["name"];
        var args = call["args"] as JObject ?? new JObject();
        _tools++;
        _calledThisTurn = true;
        bool action = Tools.Actions.Contains(name);
        if (!action) _replyComing = true;
        JObject result = null;
        try
        {
            Core.Log.Msg($"{Player.UserInfo.Username}'s assistant calls {name} {args.ToString(Newtonsoft.Json.Formatting.None)}");
            if (action && name != "ignore")
            {
                // One stray word ("pound", "firme") isn't a request, unless it answers Heimdall's question. The rest of
                // the words may still be on their way, so wait a moment before deciding.
                if (Sound.WordCount(_heard.ToString()) == 1 && !Answering) await Task.Delay(400);
                if (Sound.WordCount(_heard.ToString()) == 1 && !Answering)
                {
                    Core.Log.Msg($"Not running {name}: \"{OneLine(_heard)}\" is one stray word.");
                    result = Ignore();
                }
                else Settle();
            }
            result ??= await Tools.Run(this, name, args);
        }
        finally
        {
            _tools--;
        }
        if (_cancelled.Remove(id) || _live == null) return;
        bool quiet = action && result.Remove("quiet");
        if (action && !quiet) _replyComing = true;
        var shown = Trimmed(result);
        Core.Log.Msg($"{name} -> {(Config.Debug || shown.Length <= 300 ? shown : shown.Substring(0, 300) + "...")}{(quiet ? " (quiet)" : "")}");
        var response = new JObject { ["id"] = id, ["name"] = name, ["response"] = result };
        // They saw it happen: the result goes in without a reply.
        if (quiet) response["scheduling"] = "SILENT";
        Send(new JObject { ["toolResponse"] = new JObject { ["functionResponses"] = new JArray(response) } });
        // Only quiet results this turn, and the model already finished: nothing more is coming.
        if (quiet && _waiting && _tools == 0 && !_replyComing) EndTurn();
    }

    // Reply audio to the player's game in chunks, resampled to 24 kHz if Gemini sent another rate.
    private void Voice(byte[] pcmBytes, int rate)
    {
        if (_ignored) return;
        int n = pcmBytes.Length / 2;
        var samples = new short[n];
        Buffer.BlockCopy(pcmBytes, 0, samples, 0, n * 2);
        if (rate != Wire.VoiceRate && rate > 0) samples = Resample(samples, rate, Wire.VoiceRate);
        _voice.AddRange(samples);
        FlushVoice(all: false);
    }

    // Encoded reply frames waiting to go out: Gemini often speaks faster than real time, and a burst of a few hundred
    // messages on one player's entity would hold up their other traffic. Pump sends them at about twice real time.
    private readonly Queue<Frame> _outgoing = new();
    private float _sendCredit;

    private void FlushVoice(bool all)
    {
        var buffer = _voice.ToArray();
        int at = 0;
        while (buffer.Length - at >= VoiceChunk || (all && at < buffer.Length))
        {
            int count = Math.Min(VoiceChunk, buffer.Length - at);
            var data = Adpcm.Encode(buffer, at, count, ref _predictor, ref _index);
            _outgoing.Enqueue(new Frame { Kind = (uint)FrameKind.Voice, Data = data });
            at += count;
        }
        _voice.RemoveRange(0, at);
        if (all) _outgoing.Enqueue(new Frame { Kind = (uint)FrameKind.Done });
    }

    // Every frame: sends what the pace allows.
    private void Pump()
    {
        if (_outgoing.Count == 0)
        {
            _sendCredit = 0f;
            return;
        }
        _sendCredit = Math.Min(_sendCredit + 2f * Time.unscaledDeltaTime * Wire.VoiceRate / VoiceChunk, 8f);
        while (_outgoing.Count > 0 && (_sendCredit >= 1f || _outgoing.Peek().Kind != (uint)FrameKind.Voice))
        {
            var f = _outgoing.Dequeue();
            if (f.Kind == (uint)FrameKind.Voice) _sendCredit -= 1f;
            Wire.SendTo(Player, f);
        }
    }

    public static void PumpAll()
    {
        foreach (var c in All.Values) c.Pump();
    }

    // Whether anyone is talking to Heimdall now.
    public static bool Open => All.Count > 0;

    public static short[] Resample(short[] input, int from, int to)
    {
        if (from == to || input.Length == 0) return input;
        var output = new short[(int)((long)input.Length * to / from)];
        for (int i = 0; i < output.Length; i++)
        {
            double src = (double)i * from / to;
            int a = (int)src;
            int b = Math.Min(a + 1, input.Length - 1);
            output[i] = (short)(input[a] + (input[b] - input[a]) * (src - a));
        }
        return output;
    }

    private static int Rate(string mime)
    {
        var at = (mime ?? "").IndexOf("rate=", StringComparison.OrdinalIgnoreCase);
        return at >= 0 && int.TryParse(new string(mime.Substring(at + 5).TakeWhile(char.IsDigit).ToArray()), out int r) ? r : Wire.VoiceRate;
    }

    private void Lost(string why)
    {
        Core.Log.Warning($"Gemini session for {Player.UserInfo.Username} closed: {why}");
        bool wasTalking = _inTurn;
        // Gemini sometimes drops a session with an internal error: ask again once in a new one, unless something
        // already ran for this question.
        if (wasTalking && !_retried && !_calledThisTurn && _question.Count > 0)
        {
            var question = _question.ToList();
            Close();
            if (!Ensure()) return;
            _inTurn = true;
            _retried = true;
            foreach (var m in question) Say(m);
            Core.Log.Msg($"Asking again for {Player.UserInfo.Username} in a new session.");
            return;
        }
        Close();
        if (wasTalking) Status($"Lost Gemini: {why}", error: true);
    }

    private void Status(string text, bool error)
    {
        if (error) Core.Log.Warning($"{Player.UserInfo.Username}: {text}");
        Wire.SendTo(Player, new Frame { Kind = (uint)FrameKind.Status, On = error, Text = text });
    }

    private void Close()
    {
        _live?.Dispose();
        _live = null;
        _ready = false;
        _inTurn = false;
        _pending.Clear();
        _question.Clear();
        _voice.Clear();
        _confirms.Clear();
        _choices.Clear();
    }

    public void Dispose()
    {
        Close();
        All.Remove(Player);
    }

    private static string OneLine(StringBuilder s) => s.ToString().Trim().Replace("\r", "").Replace("\n", " / ");

    // A message for the log without its audio.
    private static string Trimmed(JToken m)
    {
        var copy = m.DeepClone();
        foreach (var data in copy.SelectTokens("$..inlineData.data").ToList()) ((JValue)data).Value = "(audio)";
        var s = copy.ToString(Newtonsoft.Json.Formatting.None);
        return s.Length > 2000 ? s.Substring(0, 2000) + "..." : s;
    }
}
