using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Heimdall;

// The wake word, heard on this PC alone. The mic stays open; each stretch of speech (cut by the same loudness check
// as the gesture) goes to Vosk on a background thread, and the words it hears are matched by how they sound. On a
// match the whole sentence so far becomes a question, so "Heimdall, take us to the mines" works in one breath.
internal static class Wake
{
    private const int Window = Wire.MicRate / 20;              // 50 ms
    private const int PreRoll = Wire.MicRate * 4 / 10;         // 0.4 s kept before speech starts
    private const int EndSilence = Wire.MicRate * 8 / 10;      // an utterance ends after 0.8 s of quiet
    private const int Longest = Wire.MicRate * 30;

    private enum Item { Audio, End }

    private static readonly BlockingCollection<(Item kind, int utterance, short[] samples)> Work = new();
    private static readonly ConcurrentQueue<(int utterance, string heard, bool alone)> Hits = new();
    private static readonly ConcurrentQueue<string> Heard = new();
    // Spellings to save (the main thread writes the settings).
    private static readonly ConcurrentQueue<string> Learn = new();
    // Never learnt as the name: words people say before trying again.
    private static readonly HashSet<string> Common = new() { "yes", "no", "okay", "ok", "yeah", "hello", "hi", "hey", "um", "uh", "oh", "right", "what", "nice", "cool", "thanks", "the", "a" };
    private static Thread _thread;
    private static volatile bool _ready;

    private static readonly List<short> Utterance = new();
    private static readonly ConcurrentQueue<short[]> Spare = new(); // windows Vosk is done with
    private static readonly Queue<short> Recent = new();
    private static bool _inSpeech, _hit;
    private static int _quiet, _utteranceId, _window;
    private static double _windowSum;

    public static bool Running => _ready;

    // Starts the background thread, which loads Vosk. Logs and stays off when it isn't installed.
    public static void Start()
    {
        if (_thread != null) return;
        if (!Vosk.Installed)
        {
            Core.Log.Msg($"Wake word off: Vosk isn't installed (libvosk.dll and model/ in {Vosk.Folder}).");
            return;
        }
        // Below the game's threads: it can fall behind a little, the game can't.
        _thread = new Thread(Run) { IsBackground = true, Name = "Heimdall wake word", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    private static void Run()
    {
        try
        {
            Heard.Enqueue($"Wake word: loading Vosk from {Vosk.Folder}...");
            Vosk.Load(step => Heard.Enqueue("Wake word: " + step));
            _ready = true;
            Heard.Enqueue(null); // "ready", logged on the main thread
        }
        catch (Exception e)
        {
            Heard.Enqueue($"! Wake word off: Vosk failed to start: {e}");
            return;
        }
        var partialEvery = 0;
        bool hitThisUtterance = false;
        var misses = new List<(string text, DateTime at)>();
        var seen = new Dictionary<string, int>();
        // A hit soon after a short miss: that miss was probably the name too. The same one twice and it's learnt.
        void Hit()
        {
            foreach (var (text, at) in misses)
            {
                if ((DateTime.UtcNow - at).TotalSeconds > 8 || Common.Contains(text)) continue;
                seen[text] = seen.TryGetValue(text, out int n) ? n + 1 : 1;
                if (seen[text] == 2) Learn.Enqueue(text);
            }
            misses.Clear();
        }
        foreach (var (kind, utterance, samples) in Work.GetConsumingEnumerable())
        {
            try
            {
                if (kind == Item.End)
                {
                    var texts = Texts(Vosk.Final());
                    if (ClientConfig.WakeLog) Heard.Enqueue("Heard: " + (texts.FirstOrDefault() ?? ""));
                    if (!hitThisUtterance && Match(texts, out var span, out bool alone))
                    {
                        Hits.Enqueue((utterance, span, alone));
                        Hit();
                    }
                    else if (!hitThisUtterance && texts.FirstOrDefault() is { } miss && miss.Split(' ').Length <= 2)
                    {
                        misses.Add((miss, DateTime.UtcNow));
                        if (misses.Count > 4) misses.RemoveAt(0);
                    }
                    hitThisUtterance = false;
                    continue;
                }
                var done = Vosk.Accept(samples, samples.Length);
                if (samples.Length == Window) Spare.Enqueue(samples);
                var found = done != null ? Texts(done) : (++partialEvery % 3 == 0 ? Texts(Vosk.Partial()) : null);
                if (!hitThisUtterance && found != null && Match(found, out var s, out bool a))
                {
                    hitThisUtterance = true;
                    Hits.Enqueue((utterance, s, a));
                    Hit();
                }
            }
            catch (Exception e)
            {
                Heard.Enqueue($"! Wake word: {e.Message}");
            }
        }
    }

    // Main thread, with every new mic sample while nothing else is using the mic. Returns the sentence to send when
    // the wake word was just heard, with whether the name was said on its own (then the rest is still to come).
    public static short[] Feed(List<short> samples, out bool alone)
    {
        alone = false;
        Report();
        if (!_ready) return null;
        foreach (var s in samples)
        {
            _windowSum += (double)s * s;
            if (++_window < Window) Track(s);
            else
            {
                bool loud = Math.Sqrt(_windowSum / Window) >= ClientConfig.SpeechLevel;
                _window = 0;
                _windowSum = 0;
                Track(s);
                Step(loud);
            }
        }
        while (Hits.TryDequeue(out var hit))
        {
            if (hit.utterance != _utteranceId || _hit) continue;
            _hit = true;
            alone = hit.alone;
            Core.Log.Msg($"Wake word heard (\"{hit.heard}\").");
            return Utterance.ToArray();
        }
        return null;
    }

    // Logs what the background thread has to say (started, failed, heard). Called every frame, so a failure to start
    // shows even though the listener never runs.
    public static void Report()
    {
        while (Heard.TryDequeue(out var line))
        {
            if (line == null) Core.Log.Msg($"Wake word on: say \"{ClientConfig.WakeWords.FirstOrDefault()}\" to ask.");
            else if (line.StartsWith("! ")) Core.Log.Warning(line.Substring(2));
            else Core.Log.Msg(line);
        }
        while (Learn.TryDequeue(out var spelling))
        {
            ClientConfig.AddLearned(spelling);
            Core.Log.Msg($"Wake word: learnt \"{spelling}\" as the name (said on its own). It's saved in WakeLearned.");
        }
    }

    // Forget the current utterance (a question took the mic, or a reply is playing).
    public static void Reset()
    {
        if (_inSpeech) Work.Add((Item.End, _utteranceId, null));
        _inSpeech = false;
        _hit = false;
        Utterance.Clear();
        Recent.Clear();
        _quiet = 0;
        while (Hits.TryDequeue(out _)) { }
    }

    private static void Track(short s)
    {
        if (_inSpeech)
        {
            Utterance.Add(s);
            return;
        }
        Recent.Enqueue(s);
        if (Recent.Count > PreRoll) Recent.Dequeue();
    }

    // Every 50 ms: start an utterance at speech, end it after a quiet stretch, and send each window to Vosk.
    private static void Step(bool loud)
    {
        if (!_inSpeech)
        {
            if (!loud) return;
            _inSpeech = true;
            _hit = false;
            _utteranceId++;
            _quiet = 0;
            Utterance.Clear();
            Utterance.AddRange(Recent);
            Recent.Clear();
            Work.Add((Item.Audio, _utteranceId, Utterance.ToArray()));
            return;
        }
        _quiet = loud ? 0 : _quiet + Window;
        // Two seconds behind already (a noisy room keeps it busy): drop this bit rather than queue forever.
        if (Work.Count < 40)
        {
            if (!Spare.TryDequeue(out var window)) window = new short[Window];
            Utterance.CopyTo(Utterance.Count - Window, window, 0, Window);
            Work.Add((Item.Audio, _utteranceId, window));
        }
        if (_quiet >= EndSilence || Utterance.Count >= Longest)
        {
            Work.Add((Item.End, _utteranceId, null));
            _inSpeech = false;
        }
    }

    // The texts in a Vosk result (best first, then alternatives) or partial result.
    private static List<string> Texts(string json) =>
        Regex.Matches(json ?? "", "\"(?:text|partial)\" : \"([^\"]*)\"").Cast<Match>().Select(m => m.Groups[1].Value)
            .Where(t => t.Length > 0).ToList();

    // Ordinary words that sound like a wake word: they count only when said on their own ("handle" mid-sentence is
    // talk about handles).
    private static readonly HashSet<string> Ordinary = new() { "handle", "handles", "handled" };

    // A wake word among the heard texts: one of the extra spellings word for word, or one or two words that sound
    // like a wake word (the same consonants: "haim doll", "hime dull", "hindle" for Heimdall). Said on its own, a
    // near miss counts too.
    private static bool Match(List<string> texts, out string span, out bool alone)
    {
        var shapes = ClientConfig.WakeWords.Select(Shape).Where(s => s.Length >= 3).ToList();
        // Near misses: without the last consonant ("home though"), the first ("i'm dull", a soft h) or both ("i'm too").
        var near = shapes.Where(s => s.Length >= 4)
            .SelectMany(s => new[] { s.Substring(0, s.Length - 1), s.Substring(1), s.Substring(1, s.Length - 2) }).ToList();
        var spellings = ClientConfig.WakeSpellings;
        var learned = ClientConfig.WakeLearned;
        foreach (var text in texts)
        {
            var words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                for (int n = 1; n <= 3 && i + n <= words.Length; n++)
                {
                    var candidate = string.Join(" ", words, i, n);
                    // Alone: nothing but the name (and a "hey") in what was heard.
                    bool only = words.Length - n <= (i > 0 && words[i - 1] == "hey" ? 1 : 0);
                    // Sounds-like only up to two words: across three, ordinary phrases ("home to all") share the consonants.
                    var shape = n <= 2 ? Shape(candidate) : null;
                    bool hit = spellings.Contains(candidate) || (only && learned.Contains(candidate))
                               || (shape != null && shapes.Contains(shape) && (only || !Ordinary.Contains(candidate)))
                               || (shape != null && only && near.Contains(shape));
                    if (!hit) continue;
                    span = candidate;
                    alone = only;
                    return true;
                }
            }
        }
        span = null;
        alone = false;
        return false;
    }

    // How a word sounds, roughly: its consonants, with vowels, y, w, a silent gh and any h after the first letter
    // dropped, d heard as t and n as m, doubles merged. Heimdall is "hmtl".
    public static string Shape(string s)
    {
        s = Regex.Replace((s ?? "").ToLowerInvariant().Replace("gh", ""), "[^a-z]", "");
        var o = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if ("aeiouyw".IndexOf(c) >= 0 || (c == 'h' && i > 0)) continue;
            if (c == 'd') c = 't';
            if (c == 'n') c = 'm';
            if (o.Length > 0 && o[o.Length - 1] == c) continue;
            o.Append(c);
        }
        return o.ToString();
    }
}
