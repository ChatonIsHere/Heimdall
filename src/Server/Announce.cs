using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Heimdall;

// Lines Heimdall says unasked, for other mods' events ("heimdall say"). Everyone sees the line on screen; players with
// the Heimdall client also hear it in Heimdall's voice, read out by a short Gemini session of its own.
internal static class Announce
{
    private const float ShowFor = 8f, ReadWithin = 20f;
    private static readonly int Chunk = Adpcm.SamplesIn(Wire.MaxData);

    private sealed class Out
    {
        public Player Player;
        public readonly Queue<Frame> Frames = new();
        public float Credit;
    }

    private static readonly List<Out> Sending = new();

    public static void Say(List<Player> to, string text)
    {
        foreach (var p in to) PlayerCommunicationManager.Instance?.SendMessageToPlayer(p, "Heimdall: " + text, ShowFor);
        Core.Log.Msg($"Heimdall says to {string.Join(", ", to.Select(p => p.UserInfo.Username))}: {text}");
        _ = Speak(to, text);
    }

    private static async Task Speak(List<Player> to, string text)
    {
        var key = Config.Key();
        if (key == null) return;
        var pcm = new List<short>();
        var done = new TaskCompletionSource<string>();
        using var live = new Live();
        live.Received += m =>
        {
            if (m["setupComplete"] != null)
                live.Post(new JObject
                {
                    ["clientContent"] = new JObject
                    {
                        ["turns"] = new JArray(new JObject { ["role"] = "user", ["parts"] = new JArray(new JObject { ["text"] = text }) }),
                        ["turnComplete"] = true,
                    },
                });
            if (m["serverContent"] is not JObject content) return;
            foreach (var part in content["modelTurn"]?["parts"] as JArray ?? new JArray())
            {
                if (part["inlineData"] is not JObject data || !((string)data["mimeType"] ?? "").StartsWith("audio/")) continue;
                var bytes = Convert.FromBase64String((string)data["data"] ?? "");
                var samples = new short[bytes.Length / 2];
                Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 2);
                pcm.AddRange(Conversation.Resample(samples, Conversation.Rate((string)data["mimeType"]), Wire.VoiceRate));
            }
            if ((bool?)content["turnComplete"] == true) done.TrySetResult(null);
        };
        live.Closed += why => done.TrySetResult(why ?? "closed");
        try
        {
            await live.Open(key, Setup());
        }
        catch (Exception e)
        {
            Core.Log.Warning($"Heimdall couldn't read the line out: {e.GetBaseException().Message}");
            return;
        }
        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(ReadWithin)));
        if (finished != done.Task || done.Task.Result != null || pcm.Count == 0)
        {
            Core.Log.Warning($"Heimdall couldn't read the line out: {(finished != done.Task ? "no answer in time" : done.Task.Result ?? "no audio")}.");
            return;
        }
        // Each chunk carries its own decoder state, so one encoding serves everyone.
        var all = pcm.ToArray();
        var frames = new List<Frame>();
        int predictor = 0, index = 0;
        for (int at = 0; at < all.Length; at += Chunk)
            frames.Add(new Frame { Kind = (uint)FrameKind.Voice, Data = Adpcm.Encode(all, at, Math.Min(Chunk, all.Length - at), ref predictor, ref index) });
        frames.Add(new Frame { Kind = (uint)FrameKind.Done });
        MainThread.Post(() =>
        {
            foreach (var p in to.Where(p => p != null))
            {
                var o = new Out { Player = p };
                frames.ForEach(o.Frames.Enqueue);
                Sending.Add(o);
            }
        });
    }

    // A session that only reads out what it's given, in Heimdall's voice.
    private static JObject Setup() => new()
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
            ["systemInstruction"] = new JObject
            {
                ["parts"] = new JArray(new JObject
                {
                    ["text"] = "You are Heimdall, watchman of the gods, speaking to the players of a game. Read the text you are given out loud, "
                        + "word for word, gravely and clearly. Say nothing else: no greeting, no comment, no question.",
                }),
            },
        },
    };

    // Every frame: at about twice real time, as replies go.
    public static void Pump()
    {
        for (int i = Sending.Count - 1; i >= 0; i--)
        {
            var o = Sending[i];
            o.Credit = Math.Min(o.Credit + 2f * Time.unscaledDeltaTime * Wire.VoiceRate / Chunk, 8f);
            while (o.Frames.Count > 0 && (o.Credit >= 1f || o.Frames.Peek().Kind != (uint)FrameKind.Voice))
            {
                var f = o.Frames.Dequeue();
                if (f.Kind == (uint)FrameKind.Voice) o.Credit -= 1f;
                Wire.SendTo(o.Player, f);
            }
            if (o.Frames.Count == 0) Sending.RemoveAt(i);
        }
    }
}
