using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using MelonLoader;

[assembly: MelonInfo(typeof(Heimdall.ClientMod), "Heimdall", Heimdall.Core.Version, "ChatonIsHere", "https://github.com/ChatonIsHere/Heimdall")]
[assembly: MelonGame("Alta", "A Township Tale")]
// Loaded first when it's there, for confirmations; Heimdall works without it (commands that need one are refused).
[assembly: MelonOptionalDependencies("TabletUILib")]
[assembly: MelonAdditionalDependencies("Runeworks.Client")]

namespace Heimdall;

// The client build: notices the hand at the mouth, sends what you say to the server, and plays the answer. The
// server decides everything.
public class ClientMod : MelonMod
{
    private static bool IsServer { get; } =
        Environment.GetCommandLineArgs().Any(a => string.Equals(a, "/start_server", StringComparison.OrdinalIgnoreCase));

    private static bool _tablet;
    private static uint _turn;
    // Set when the server says we can't use it, until we join somewhere else.
    private static bool _refused;

    public override void OnInitializeMelon()
    {
        Core.Init(LoggerInstance, HarmonyInstance);
        if (IsServer)
        {
            LoggerInstance.Warning("This is Heimdall's client build, on a server: it does nothing here. Install Heimdall.Server.");
            return;
        }
        ClientConfig.Init();
        Wire.Start();
        Wire.Received += Received;
        Player.LocalPlayerSet += _ => _refused = false;
        if (RegisteredMelons.Any(m => m.Info.Name == "TabletUILib"))
        {
            try
            {
                RegisterTablet();
                _tablet = true;
            }
            catch (Exception e)
            {
                LoggerInstance.Warning($"Couldn't add Heimdall to the tablet ({e.Message}): commands that need confirming will be refused.");
            }
        }
        LoggerInstance.Msg($"Heimdall {Core.Version} (client).{(_tablet ? "" : " No TabletUILib: commands that need confirming will be refused.")}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RegisterTablet() => Tablet.Register(Answer, Pick);

    // Mic samples recorded this frame, for the wake word and for telling when a spoken question has ended.
    private static readonly List<short> Fresh = new();
    private static bool _wakeStarted, _micFailed, _asking, _askAlone, _askSpoke;
    private static int _askQuiet, _askLength, _askWindow;
    private static double _askSum;

    public override void OnUpdate()
    {
        if (IsServer) return;
        Speaker.Update();
        Cue.Update();
        Lift.Tick();
        if (_tablet) VoskOnTablet();
        if (!ClientConfig.Enabled || _refused) return;
        var local = Player.Current as Player;
        if (local == null || PlayerController.Current == null)
        {
            Cue.Done();
            if (Gesture.Talking || _asking) Stop(local);
            return;
        }
        Wake.Report();
        if (ClientConfig.WakeWord && !_wakeStarted)
        {
            _wakeStarted = true;
            Mic.Heard += (samples, from) =>
            {
                for (int i = from; i < samples.Count; i++) Fresh.Add(samples[i]);
            };
            Wake.Start();
        }
        // The wake word needs the mic open all the time (one try: a failure is logged once, not every frame).
        if (Wake.Running && !Mic.IsOpen && !_micFailed)
        {
            Mic.KeepOpen = true;
            _micFailed = !Mic.Open();
        }
        switch (ClientConfig.Gesture ? Gesture.Update() : 0)
        {
            case 1 when !_asking:
                if (!Mic.Begin())
                {
                    Gesture.Cancel();
                    Speaker.Error();
                    break;
                }
                _turn++;
                Speaker.Chime(up: true);
                Cue.Listening();
                Core.Log.Msg("Listening.");
                break;
            case -1 when !_asking:
                Stop(local);
                break;
        }
        Fresh.Clear();
        // The question only goes to the server once there's speech in it: a hand resting by the face sends nothing.
        Mic.Update(data => Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.Mic, Id = _turn, Data = data }), () =>
        {
            Speaker.Clear(); // Talking over the last answer cuts it off.
            Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.Begin, Id = _turn });
        });
        if (_asking)
        {
            if (AskedEnough()) Stop(local);
        }
        // Not while a question or a reply is going (it would hear itself through speakers).
        else if (Mic.Sending || Speaker.Busy) Wake.Reset();
        else if (Wake.Running && Wake.Feed(Fresh, out bool alone) is { } sentence) Ask(local, sentence, alone);
    }

    // The wake word was heard: the sentence so far is the start of the question.
    private static void Ask(Player local, short[] sentence, bool alone)
    {
        if (!Mic.BeginWith(sentence)) return;
        _turn++;
        _asking = true;
        _askAlone = alone;
        _askSpoke = false;
        _askQuiet = _askLength = _askWindow = 0;
        _askSum = 0;
        Speaker.Clear();
        Speaker.Chime(up: true);
        Cue.Listening();
        Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.Begin, Id = _turn });
        Core.Log.Msg("Listening (wake word).");
    }

    // A spoken question ends after a second of quiet; after the name alone, it waits up to four for the rest.
    private static bool AskedEnough()
    {
        const int window = Wire.MicRate / 20;
        foreach (var s in Fresh)
        {
            _askSum += (double)s * s;
            if (++_askWindow < window) continue;
            bool loud = Math.Sqrt(_askSum / window) >= ClientConfig.SpeechLevel;
            _askWindow = 0;
            _askSum = 0;
            _askLength += window;
            _askSpoke |= loud;
            _askQuiet = loud ? 0 : _askQuiet + window;
        }
        int wait = _askAlone && !_askSpoke ? 4 * Wire.MicRate : Wire.MicRate;
        return _askQuiet >= wait || _askLength >= 30 * Wire.MicRate;
    }

    private static void Stop(Player local)
    {
        Gesture.Cancel();
        _asking = false;
        bool sent = local != null && Mic.End(data => Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.Mic, Id = _turn, Data = data }));
        if (local == null) Mic.Stop();
        Speaker.Chime(up: false);
        if (sent) Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.End, Id = _turn });
        if (sent) Cue.Thinking();
        else Cue.Done();
        Wake.Reset();
        Core.Log.Msg("Stopped listening.");
    }

    private static void Pick(uint id, string option)
    {
        if (Player.Current is Player local) Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.Pick, Id = id, Text = option ?? "" });
    }

    private static void Answer(uint id, bool run)
    {
        if (Player.Current is Player local) Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.Answer, Id = id, On = run });
    }

    private static int _replySamples;

    private static readonly float[] Decoded = new float[Adpcm.SamplesIn(2047)];

    private static void Received(Player local, Frame f)
    {
        switch ((FrameKind)f.Kind)
        {
            case FrameKind.Voice:
                if (_replySamples == 0)
                {
                    Core.Log.Msg("Reply audio arriving.");
                    Cue.Done();
                }
                int n = Adpcm.Decode(f.Data, f.Data.Length, Decoded);
                _replySamples += n;
                Speaker.Push(Decoded, n);
                break;
            case FrameKind.Done:
                if (_replySamples > 0) Core.Log.Msg($"Reply: {_replySamples / (float)Wire.VoiceRate:F1} s of audio. {Speaker.State}");
                _replySamples = 0;
                Speaker.Finish();
                Cue.Done();
                break;
            case FrameKind.Confirm:
                var lines = (f.Text ?? "").Split(new[] { '\n' }, 2);
                Core.Log.Msg($"Confirm on the tablet: {lines[0]}");
                if (_tablet) ConfirmOnTablet(f.Id, lines[0], lines.Length > 1 ? lines[1] : "");
                else
                {
                    Speaker.Error();
                    Answer(f.Id, false);
                }
                break;
            case FrameKind.Choice:
                var choice = (f.Text ?? "").Split('\n').ToList();
                Core.Log.Msg($"Choice on the tablet: {choice[0]} ({string.Join(" / ", choice.Skip(1))})");
                if (_tablet) ChoiceOnTablet(f.Id, choice[0], choice.Skip(1).ToList());
                else Pick(f.Id, ""); // No tablet: the assistant asks out loud instead.
                break;
            case FrameKind.Lift:
                var lift = (f.Text ?? "").Split(' ');
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                Lift.Begin(f.On, f.Id / 1000f, float.TryParse(lift[0], System.Globalization.NumberStyles.Float, inv, out float metres) ? metres : 0f,
                    lift.Length > 1 && float.TryParse(lift[1], System.Globalization.NumberStyles.Float, inv, out float floor) ? floor : (float?)null);
                break;
            case FrameKind.Admin:
                if (_tablet) AdminOnTablet(f.On);
                break;
            case FrameKind.Show:
                var info = (f.Text ?? "").Split('\n').ToList();
                Core.Log.Msg($"{info[0]}: {string.Join(" / ", info.Skip(1))}");
                if (_tablet) InfoOnTablet(info[0], info.Skip(1).ToList());
                break;
            case FrameKind.Status:
                if (f.On)
                {
                    Core.Log.Warning(f.Text);
                    Speaker.Error();
                    // Id 1: you don't have the role here. Stop listening until the next join.
                    if (f.Id == Wire.Refused) _refused = true;
                    if (_refused) Mic.Stop();
                }
                else Core.Log.Msg(f.Text);
                if (_tablet) NoteOnTablet(f.Text);
                break;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ConfirmOnTablet(uint id, string command, string reason) => Tablet.Confirm(id, command, reason);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void NoteOnTablet(string text) => Tablet.Note(text);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AdminOnTablet(bool on) => Tablet.Admin(on);

    // While Vosk downloads, the tablet shows its progress; when it's done, a note asks for a restart.
    private static float _nextVosk;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VoskOnTablet()
    {
        if (VoskSetup.TakeFinished())
        {
            Tablet.Info("Wake word ready", new List<string> { "Vosk is downloaded.", "Restart the game to use the wake word." });
            Speaker.Chime(up: true);
        }
        else if (VoskSetup.Busy && UnityEngine.Time.unscaledTime >= _nextVosk)
        {
            _nextVosk = UnityEngine.Time.unscaledTime + 1f;
            Tablet.Refresh();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ChoiceOnTablet(uint id, string question, List<string> options) => Tablet.Choice(id, question, options);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InfoOnTablet(string title, List<string> lines) => Tablet.Info(title, lines);
}
