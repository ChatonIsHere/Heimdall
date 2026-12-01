using System;
using System.Collections.Generic;
using UnityEngine;

namespace Heimdall;

// Plays the reply as it streams in, to you only, plus the chimes, through Windows (WaveOut). A reply starts once a
// quarter second is buffered (or it's finished), so network gaps don't cut it up.
internal static class Speaker
{
    private const int Rate = Wire.VoiceRate;
    private const int StartAfter = Rate / 4, Block = Rate / 10;

    private static WaveOut _out;
    private static bool _failed, _playing, _ending, _warned;
    private static int _lastQueued;
    private static float _lastProgress;
    private static readonly List<short> Pending = new();
    private static short[] _block = new short[0];

    // Something is playing or about to.
    public static bool Busy => _playing || Pending.Count > 0;

    public static string State => _out == null ? (_failed ? "No speaker (couldn't open one)." : "No speaker yet.")
        : $"Playing on {_out.Name}, {_out.Queued} buffer(s) queued.";

    private static bool Ensure()
    {
        if (_out != null) return true;
        if (_failed) return false;
        try
        {
            _out = WaveOut.Open(Rate, ClientConfig.Speaker);
            Core.Log.Msg($"Replies play on {_out.Name}.");
            return true;
        }
        catch (Exception e)
        {
            _failed = true;
            Core.Log.Error($"No speaker could be opened: {e.Message}. Windows lists: {string.Join(", ", WaveOut.Devices())}.");
            return false;
        }
    }

    // Plays on another device from the next reply on (the choice changed).
    public static void Reopen()
    {
        Clear();
        _out?.Dispose();
        _out = null;
        _failed = false;
    }

    // Stops whatever is playing (a new question cuts the last answer off).
    public static void Clear()
    {
        Pending.Clear();
        _playing = _ending = false;
        _out?.Reset();
    }

    public static void Push(float[] samples, int count)
    {
        float volume = ClientConfig.Volume;
        for (int i = 0; i < count; i++) Pending.Add((short)(Mathf.Clamp(samples[i] * volume, -1f, 1f) * 32767f));
    }

    // Nothing more is coming for now: play what's left.
    public static void Finish() => _ending = true;

    public static void Update()
    {
        if (Pending.Count == 0 && _out == null) return;
        if (!Ensure())
        {
            Pending.Clear();
            return;
        }
        _out.Reap();
        // A device that never finishes a buffer (a virtual one nobody listens to) would leave the speaker busy for
        // ever, and the wake word waits while it's busy: give up after 10 s without progress.
        if (_out.Queued != _lastQueued || _out.Queued == 0)
        {
            _lastQueued = _out.Queued;
            _lastProgress = Time.unscaledTime;
        }
        else if (Time.unscaledTime - _lastProgress > 10f)
        {
            if (!_warned) Core.Log.Warning($"{_out.Name} isn't playing what Heimdall sends it. Set Speaker in [Heimdall] to a device you hear: {string.Join(", ", WaveOut.Devices())}.");
            _warned = true;
            Clear();
            _lastProgress = Time.unscaledTime;
            return;
        }
        if (!_playing && (Pending.Count >= StartAfter || (_ending && Pending.Count > 0))) _playing = true;
        if (_playing && (Pending.Count >= Block || (_ending && Pending.Count > 0)))
        {
            if (_block.Length < Pending.Count) _block = new short[Pending.Count];
            Pending.CopyTo(_block);
            _out.Write(_block, 0, Pending.Count);
            Pending.Clear();
        }
        if (_playing && Pending.Count == 0 && _out.Queued == 0)
        {
            _playing = false;
            _ending = false;
        }
    }

    // Two soft notes: up when it starts listening, down when it stops, low twice for an error. Played at once.
    public static void Chime(bool up) => Notes(up ? new[] { 660f, 880f } : new[] { 880f, 660f }, 0.07f);

    public static void Error() => Notes(new[] { 220f, 0f, 220f }, 0.09f);

    private static void Notes(float[] frequencies, float each)
    {
        if (!ClientConfig.Chimes) return;
        int n = (int)(each * Rate);
        var tone = new float[n * frequencies.Length];
        for (int k = 0; k < frequencies.Length; k++)
        {
            if (frequencies[k] <= 0f) continue;
            for (int i = 0; i < n; i++)
            {
                float envelope = Mathf.Sin(Mathf.PI * i / n);
                tone[k * n + i] = 0.25f * envelope * Mathf.Sin(2f * Mathf.PI * frequencies[k] * i / Rate);
            }
        }
        Push(tone, tone.Length);
        Finish();
    }
}
