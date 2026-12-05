using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Voice;
using UnityEngine;

namespace Heimdall;

// The microphone: Unity's Microphone when it can open one, else Windows' own wave API (Unity sees no device in
// some setups, while Vivox records through its own stack). It starts at the first question and keeps running with a
// short pre-roll, so the first word of the next one isn't lost; it stops after a few quiet minutes.
internal static class Mic
{
    private const float PreRoll = 0.4f, StopAfter = 300f;
    private static readonly int Chunk = Adpcm.SamplesIn(Wire.MaxData);

    private static AudioClip _clip;
    private static WaveIn _wave;
    private static string _device;
    private static int _rate, _read;
    private static float[] _scratch = new float[0];
    private static short[] _flat = new short[0];
    private static readonly List<short> Pending = new();
    private static int _predictor, _index;
    private static float _lastUsed;
    private static bool _listed, _voiced;
    // The speech check: the next 25 ms step to look at, where speech started (-1: not yet), the last loud step, how many.
    private static int _scanFrom, _firstLoud = -1, _lastLoud, _loudSteps;
    // Speech, not a click, a cough or a breath: about 150 ms of it before anything is sent.
    private const int MinLoudSteps = 6;
    private static long _sent;
    private static double _sumSquares;
    private static int _peak;

    public static bool Sending { get; private set; }
    // Every new sample, as it's recorded (the wake word listens here): the list, and where the new ones start.
    public static event Action<List<short>, int> Heard;
    // Don't close the mic when it's quiet (the wake word needs it).
    public static bool KeepOpen { get; set; }

    // Opens the mic if it isn't. False when none could be opened (logged).
    public static bool Open()
    {
        _lastUsed = Time.unscaledTime;
        return Running || Start();
    }

    // Starts a question with a sentence already recorded (the wake word's), and keeps sending what follows.
    public static bool BeginWith(short[] sentence)
    {
        if (!Begin()) return false;
        Pending.Clear();
        Pending.AddRange(sentence);
        _voiced = true;
        return true;
    }
    public static bool IsOpen => Running;
    // The question being recorded has had speech in it (so it went to the server).
    public static bool Voiced => Sending && _voiced;
    private static bool Running => _wave != null || (_clip != null && UnityEngine.Microphone.IsRecording(_device));

    // False when no microphone could be opened (logged).
    public static bool Begin()
    {
        _lastUsed = Time.unscaledTime;
        if (!Running && !Start()) return false;
        // Keep only the pre-roll from before the hand reached the mouth.
        int keep = (int)(PreRoll * Wire.MicRate);
        if (Pending.Count > keep) Pending.RemoveRange(0, Pending.Count - keep);
        _predictor = 0;
        _index = 0;
        _sent = 0;
        _sumSquares = 0;
        _peak = 0;
        _voiced = false;
        _scanFrom = _loudSteps = 0;
        _firstLoud = -1;
        Sending = true;
        return true;
    }

    // True if the question had speech in it (and so was sent).
    public static bool End(Action<byte[]> send)
    {
        Pull();
        bool voiced = _voiced;
        if (voiced) Flush(send, all: true);
        Sending = false;
        Pending.Clear();
        if (voiced)
            Core.Log.Msg($"Sent {_sent / (float)Wire.MicRate:F1} s of audio, level {Math.Sqrt(_sumSquares / Math.Max(1, _sent)):F0}, peak {_peak}.");
        else Core.Log.Msg($"Heard no speech (nothing above {ClientConfig.SpeechLevel}), so nothing was sent.");
        return voiced;
    }

    // voiced runs once, the moment speech is heard, before the first audio is sent.
    public static void Update(Action<byte[]> send, Action voiced)
    {
        if (_clip == null && _wave == null) return;
        if (!Sending && !KeepOpen && Time.unscaledTime - _lastUsed > StopAfter)
        {
            Stop();
            return;
        }
        Pull();
        if (Sending && !_voiced && HeardSpeech())
        {
            _voiced = true;
            voiced();
        }
        if (Sending && _voiced) Flush(send, all: false);
        else if (!Sending)
        {
            int keep = (int)(PreRoll * Wire.MicRate);
            if (Pending.Count > keep) Pending.RemoveRange(0, Pending.Count - keep);
        }
    }

    public static void Stop()
    {
        if (_clip != null) UnityEngine.Microphone.End(_device);
        _clip = null;
        _wave?.Dispose();
        _wave = null;
        Pending.Clear();
        Sending = false;
    }

    private static bool Start()
    {
        var unity = UnityEngine.Microphone.devices;
        var wanted = new[] { ClientConfig.Microphone, VoiceChatDevice() };
        if (!_listed)
        {
            _listed = true;
            Core.Log.Msg($"Voice chat uses \"{wanted[1] ?? "?"}\". Unity sees {unity.Length} microphone(s): {string.Join(", ", unity)}. "
                + $"Windows lists: {string.Join(", ", SafeWaveDevices())}. Windows default: {SafeDefault(false)}, "
                + $"communications default: {SafeDefault(true)}.");
        }
        // Unity, with a device named (it can't always open "the default").
        _device = wanted.Select(w => Match(unity, w)).FirstOrDefault(d => d != null) ?? unity.FirstOrDefault();
        if (_device != null)
        {
            try
            {
                UnityEngine.Microphone.GetDeviceCaps(_device, out int min, out int max);
                _rate = max == 0 ? Wire.MicRate : Mathf.Clamp(Wire.MicRate, min, max);
                _clip = UnityEngine.Microphone.Start(_device, true, 5, _rate);
                _read = 0;
                Core.Log.Msg($"Listening with {_device} (Unity) at {_rate} Hz.");
                return true;
            }
            catch (Exception e)
            {
                Core.Log.Warning($"Unity couldn't open {_device}: {e.Message}");
                _clip = null;
            }
        }
        try
        {
            _wave = WaveIn.Open(wanted);
            Core.Log.Msg($"Listening with {_wave.Name} (Windows) at {Wire.MicRate} Hz.");
            return true;
        }
        catch (Exception e)
        {
            Core.Log.Error($"No microphone could be opened: {e.Message}. Set Microphone in the [Heimdall] settings to one listed above.");
            return false;
        }
    }

    // Looks for speech in what came in since the last look: about 150 ms of 50 ms stretches loud enough, with no
    // half-second gap. Once found, keeps the pre-roll before it and drops anything older (the hand reaching the mouth).
    private static bool HeardSpeech()
    {
        const int window = Wire.MicRate / 20, step = window / 2;
        int level = ClientConfig.SpeechLevel, preRoll = (int)(PreRoll * Wire.MicRate);
        int start = _scanFrom;
        for (; start + window <= Pending.Count; start += step)
        {
            double sum = 0;
            for (int i = start; i < start + window; i++) sum += (double)Pending[i] * Pending[i];
            if (Math.Sqrt(sum / window) < level)
            {
                // A lone click: forget it after half a second of quiet.
                if (_firstLoud >= 0 && start - _lastLoud > Wire.MicRate / 2) (_firstLoud, _loudSteps) = (-1, 0);
                continue;
            }
            if (_firstLoud < 0) _firstLoud = start;
            _lastLoud = start;
            if (++_loudSteps < MinLoudSteps) continue;
            Pending.RemoveRange(0, Math.Max(0, _firstLoud - preRoll));
            return true;
        }
        _scanFrom = start;
        // Not speech yet: keep the pre-roll (from where speech may have started) while waiting.
        int from = _firstLoud >= 0 ? _firstLoud - preRoll : Pending.Count - preRoll - window;
        if (from > 0)
        {
            Pending.RemoveRange(0, from);
            _scanFrom -= from;
            _firstLoud = _firstLoud >= 0 ? _firstLoud - from : -1;
            _lastLoud -= from;
        }
        return false;
    }

    private static string SafeDefault(bool communications)
    {
        try
        {
            return WaveIn.Default(communications) ?? "?";
        }
        catch (Exception e)
        {
            return $"(couldn't tell: {e.Message})";
        }
    }

    // Every microphone the tablet can offer: Unity's and Windows' names.
    public static List<string> Devices() =>
        UnityEngine.Microphone.devices.Concat(SafeWaveDevices().Where(d => !d.StartsWith("("))).Distinct().ToList();

    // Opens the mic again after the choice changed (only if it was open: the next question opens it otherwise).
    public static void Reopen()
    {
        if (!Running) return;
        Stop();
        Open();
    }

    private static List<string> SafeWaveDevices()
    {
        try
        {
            return WaveIn.Devices();
        }
        catch (Exception e)
        {
            return new List<string> { $"(couldn't list: {e.Message})" };
        }
    }

    private static string VoiceChatDevice()
    {
        try
        {
            return VivoxManager.Instance?.Client?.ActiveInputDevice?.Name;
        }
        catch
        {
            return null; // No voice chat.
        }
    }

    private static string Match(string[] devices, string name) => string.IsNullOrEmpty(name) ? null
        : devices.FirstOrDefault(d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase))
          ?? devices.FirstOrDefault(d => d.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0
                                         || name.IndexOf(d, StringComparison.OrdinalIgnoreCase) >= 0);

    // New samples since the last pull, at 16 kHz.
    private static void Pull()
    {
        if (_wave != null)
        {
            int before = Pending.Count;
            _wave.Pull(Pending);
            if (Pending.Count > before) Heard?.Invoke(Pending, before);
            return;
        }
        if (_clip == null) return;
        int at = UnityEngine.Microphone.GetPosition(_device);
        int total = _clip.samples;
        int count = (at - _read + total) % total;
        if (count == 0) return;
        if (_scratch.Length < count) _scratch = new float[count];
        _clip.GetData(_scratch, _read); // wraps round to the clip's start by itself
        _read = at;
        // At 16 kHz (linear between neighbours when the device records at another rate).
        int start = Pending.Count, n = (int)((long)count * Wire.MicRate / _rate);
        for (int i = 0; i < n; i++)
        {
            double src = (double)i * _rate / Wire.MicRate;
            int a = (int)src, b = Math.Min(a + 1, count - 1);
            float v = (float)(_scratch[a] + (_scratch[b] - _scratch[a]) * (src - a));
            Pending.Add((short)(Mathf.Clamp(v, -1f, 1f) * 32767f));
        }
        if (Pending.Count > start) Heard?.Invoke(Pending, start);
    }

    private static void Flush(Action<byte[]> send, bool all)
    {
        int length = Pending.Count;
        if (length == 0 || (length < Chunk && !all)) return;
        if (_flat.Length < length) _flat = new short[Math.Max(length, Chunk * 2)];
        Pending.CopyTo(0, _flat, 0, length);
        var samples = _flat;
        int at = 0;
        while (length - at >= Chunk || (all && at < length))
        {
            int count = Math.Min(Chunk, length - at);
            for (int i = at; i < at + count; i++)
            {
                _sumSquares += (double)samples[i] * samples[i];
                _peak = Math.Max(_peak, Math.Abs((int)samples[i]));
            }
            _sent += count;
            send(Adpcm.Encode(samples, at, count, ref _predictor, ref _index));
            at += count;
        }
        Pending.RemoveRange(0, at);
    }
}
