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
        Lift.Patch();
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
        if (!ClientConfig.On || _refused)
        {
            if (_on) TurnOff();
            return;
        }
        _on = true;
        var local = Player.Current as Player;
        if (local == null || PlayerController.Current == null)
        {
            Cue.Done();
            if (Gesture.Talking || _asking) Stop(local);
            return;
        }
        Wake.Report();
        Core.Guard("self bifrost", () => SelfBifrost.Tick(local));
        if (ClientConfig.WakeWord && !_wakeStarted)
        {
            _wakeStarted = true;
            Mic.Heard += (samples, from) =>
            {
                for (int i = from; i < samples.Count; i++) Fresh.Add(samples[i]);
            };
            Wake.Start();
        }
        // The wake word and the sky look need the mic open all the time (one try: a failure is logged once, not every frame).
        if ((Wake.Running || ClientConfig.SkyLook) && !Mic.IsOpen && !_micFailed)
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
        else if (TalkButton.Pressed(PlayerController.Current)) Listen(local, "talk button");
        // Heimdall asked something: listen for the answer once it has finished saying it.
        else if (_followUp && !Speaker.Busy) Listen(local, "answer");
        // Not while a question or a reply is going (it would hear itself through speakers).
        else if (Mic.Sending || Speaker.Busy) Wake.Reset();
        else if (ClientConfig.SkyLook && Sky.Heard(PlayerController.Current, Fresh))
        {
            Wake.Reset();
            Listen(local, "sky look");
        }
        else if (Wake.Running && Wake.Feed(Fresh, out bool alone) is { } sentence) Ask(local, sentence, alone);
    }

    // Set when Heimdall's reply ended with a question.
    private static bool _followUp;
    // Heimdall was on last frame.
    private static bool _on;
    // Listening for the answer to Heimdall's question (the tablet may answer it instead).
    private static bool _answering;

    // Turned off (or refused): stop listening and close the mic.
    private static void TurnOff()
    {
        _on = false;
        if (Gesture.Talking || _asking) Stop(Player.Current as Player);
        _followUp = false;
        _micFailed = false;
        Mic.KeepOpen = false;
        Mic.Stop();
        Wake.Reset();
        Cue.Done();
        Core.Log.Msg(_refused ? "Heimdall stopped listening: it's for this server's admins." : "Heimdall is off: no wake word or talk button, and the mic is closed.");
    }

    // Listens for a question without the wake word (the talk button, or an answer Heimdall asked for). It goes to the
    // server once there's speech, and ends after four quiet seconds if nothing is said.
    private static void Listen(Player local, string why)
    {
        _answering = why == "answer";
        _followUp = false;
        if (!Mic.Begin())
        {
            Speaker.Error();
            return;
        }
        _turn++;
        _asking = true;
        _askAlone = true;
        _askSpoke = false;
        _askQuiet = _askLength = _askWindow = 0;
        _askSum = 0;
        Speaker.Clear();
        Speaker.Chime(up: true);
        TalkButton.Buzz();
        Cue.Listening();
        Core.Log.Msg($"Listening ({why}).");
    }

    // The wake word was heard: the sentence so far is the start of the question.
    private static void Ask(Player local, short[] sentence, bool alone)
    {
        _answering = false;
        _followUp = false;
        if (!Mic.BeginWith(sentence)) return;
        _turn++;
        _asking = true;
        _askAlone = alone;
        _askSpoke = false;
        _askQuiet = _askLength = _askWindow = 0;
        _askSum = 0;
        Speaker.Clear();
        Speaker.Chime(up: true);
        TalkButton.Buzz();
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

    // A tablet press for a choice. Heimdall asked it out loud too: a pick ends the spoken side (listening for the
    // answer stops if nothing was said yet), and "I'll say it" listens now.
    private static void Pick(uint id, string option)
    {
        if (Player.Current is not Player local) return;
        Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.Pick, Id = id, Text = option ?? "" });
        if (string.IsNullOrEmpty(option))
        {
            _followUp = true;
            return;
        }
        _followUp = false;
        if (_asking && _answering && !Mic.Voiced) Stop(local);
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
                break; // No tablet: Heimdall asks out loud as well.
            case FrameKind.Dismiss:
                // Answered out loud: the tablet's copy of the question goes.
                if (_tablet) DismissOnTablet(f.Id);
                break;
            case FrameKind.Lift:
                Lift.Begin(f.On, f.Id / 1000f, float.TryParse(f.Text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float metres) ? metres : 0f);
                break;
            case FrameKind.Admin:
                SelfBifrost.Admin = f.On;
                if (_tablet) AdminOnTablet(f.On);
                break;
            case FrameKind.Bridge:
                if (float.TryParse(f.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float bridge))
                    SelfBifrost.OnBridge(bridge);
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
                else
                {
                    Core.Log.Msg(f.Text);
                    var said = f.Text ?? "";
                    int at = said.IndexOf("\nHeimdall: ", System.StringComparison.Ordinal);
                    _followUp = at >= 0 && said.TrimEnd().EndsWith("?");
                }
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
    private static void DismissOnTablet(uint id) => Tablet.Dismiss(id);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InfoOnTablet(string title, List<string> lines) => Tablet.Info(title, lines);
}
