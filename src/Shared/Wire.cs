using System;
using System.Collections.Generic;
using Alta.Networking;
using Alta.Networking.Scripts.Player;
using Alta.Serialization;

namespace Heimdall;

internal enum FrameKind : uint
{
    // Client to server.
    Begin = 1,    // The hand is at the mouth: a new question starts. Id = the turn.
    Mic = 2,      // A chunk of the question's audio (16 kHz ADPCM). Id = the turn.
    End = 3,      // The hand left the mouth: that's the whole question. Id = the turn.
    Answer = 4,   // A tablet press for a confirmation. Id = the confirmation, On = run it.
    Pick = 5,     // A tablet press for a choice. Id = the choice, Text = the option picked (empty: none of them).
    SelfBifrost = 6, // The arms-up-and-clap gesture: open the Bifrost on me.
    BifrostTo = 7,   // From the Bifrost bridge, pointed and pulled the trigger: take me down there. Text = "x y z".
    // Server to client.
    Voice = 8,    // A chunk of the reply's audio (24 kHz ADPCM).
    Done = 9,     // The reply is finished.
    Confirm = 10, // Show this command on the tablet and send an Answer. Id = the confirmation, Text = what it is.
    Status = 11,  // A short line to log and show: refused, thinking, or something went wrong. On = it's an error.
    Choice = 12,  // Offer options on the tablet and send a Pick. Id = the choice, Text = the question, then one option a line.
    Show = 13,    // Show information on the tablet. Text = a title, then one line each.
    Lift = 14,    // The Bifrost carries you up (On), or (not On, sent before the teleport) holds you on arrival until the ground loads, then lowers you. Id = ms, Text = metres (0: hold in place).
    Admin = 15,   // You can use Heimdall here (On), or not: the tablet app shows only for admins.
    Bridge = 16,  // You're on the Bifrost bridge (On): aim to go down. Text = the bridge's height.
    Dismiss = 17, // A choice was answered out loud: take it off the tablet. Id = the choice.
}

internal struct Frame
{
    public uint Kind;
    public uint Id;
    public bool On;
    public string Text;
    public byte[] Data;
}

// Messages on each player's own Player entity. 105 isn't used by the game on Player, and Mjolnir has 104. A
// client without the mod logs "Unsupported message type" and carries on.
internal static class Wire
{
    public const EntityMessageType Type = (EntityMessageType)105;

    // A chunk of audio: well under the game's ~1100-byte message limit.
    public const int MaxData = 900;

    // A Status with this id: the player doesn't have the role on this server.
    public const uint Refused = 1;

    public const int MicRate = 16000;
    public const int VoiceRate = 24000;

    private static readonly Dictionary<Player, MethodSyncStruct<Frame>> Syncs = new();

    // Server: from which player. Client: from the server (the player is the local one).
    public static event Action<Player, Frame> Received;

    public static void Start()
    {
        Player.OnPlayerAdded += Added;
        Player.OnPlayerRemoved += Removed;
    }

    private static void Added(Player player) => Core.Guard("wire add", () =>
    {
        if (player == null) return;
        Syncs[player] = new MethodSyncStruct<Frame>(player, Type, (sender, stream, frame) => Handle(player, sender, stream, frame));
    });

    private static void Removed(Player player)
    {
        if (player != null) Syncs.Remove(player);
    }

    // Server: to that player's game.
    public static void SendTo(Player player, Frame frame)
    {
        if (player == null || !Syncs.TryGetValue(player, out var sync)) return;
        Core.Guard("wire send", () => sync.SendToPlayer(player, frame));
    }

    // Client: to the server, on the local player's entity.
    public static void SendToServer(Player local, Frame frame)
    {
        if (local == null || !Syncs.TryGetValue(local, out var sync)) return;
        Core.Guard("wire send", () => sync.SendToChunks(frame));
    }

    // Text cut to fit a message (the game's limit is about 1100 bytes), at a character boundary.
    public static string Fit(string text, int maxBytes = 900)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;
        int n = Math.Min(text.Length, maxBytes - 3);
        while (n > 0 && System.Text.Encoding.UTF8.GetByteCount(text.ToCharArray(), 0, n) > maxBytes - 3) n--;
        if (n > 0 && char.IsHighSurrogate(text[n - 1])) n--;
        return text.Substring(0, n) + "...";
    }

    private static void Handle(Player owner, IPlayer sender, Stream stream, Frame frame)
    {
        // Five bits: kinds 0 to 31 (both sides must agree on the width).
        stream.SerializeBits(ref frame.Kind, 5);
        stream.SerializeUnsignedInt(ref frame.Id);
        stream.SerializeBool(ref frame.On);
        var kind = (FrameKind)frame.Kind;
        if (kind is FrameKind.Confirm or FrameKind.Status or FrameKind.Choice or FrameKind.Show or FrameKind.Pick or FrameKind.Lift
            or FrameKind.BifrostTo or FrameKind.Bridge)
        {
            frame.Text = Fit(frame.Text ?? "");
            stream.SerializeString(ref frame.Text, Stream.StringEncoding.UTF8);
        }
        if (kind is FrameKind.Mic or FrameKind.Voice)
        {
            uint length = (uint)(frame.Data?.Length ?? 0);
            stream.SerializeBits(ref length, 11);
            if (stream.IsReading) frame.Data = new byte[Math.Min(length, 2047)];
            for (int i = 0; i < frame.Data.Length; i++) stream.SerializeByte(ref frame.Data[i]);
        }
        if (!stream.IsReading) return;
        if (NetworkSceneManager.IsServer)
        {
            // Only a player's own game may speak for them, and only the client kinds.
            if (!ReferenceEquals(sender, owner) || frame.Kind >= (uint)FrameKind.Voice)
            {
                StreamAuthorityHelper.LogUnauthorizedMessage(sender);
                return;
            }
        }
        else if (frame.Kind < (uint)FrameKind.Voice) return;
        var received = Received;
        if (received != null) Core.Guard("wire receive", () => received(owner, frame));
    }
}
