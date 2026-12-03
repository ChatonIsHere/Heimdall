using System;
using System.Collections.Concurrent;
using System.Linq;
using Alta.Console;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(Heimdall.ServerMod), "Heimdall", Heimdall.Core.Version, "ChatonIsHere", "https://github.com/ChatonIsHere/Heimdall")]
[assembly: MelonGame("Alta", "A Township Tale")]
[assembly: MelonAdditionalDependencies("Runeworks.Server")]

namespace Heimdall;

// Work from other threads (the Gemini socket), run on the game's main thread.
internal static class MainThread
{
    private static readonly ConcurrentQueue<Action> Queue = new();

    public static void Post(Action action) => Queue.Enqueue(action);

    public static void Run()
    {
        while (Queue.TryDequeue(out var action)) Core.Guard("main thread", action);
    }
}

// The server build. It does nothing in a client process: install Heimdall.Client there.
public class ServerMod : MelonMod
{
    public static bool IsServer { get; } =
        Environment.GetCommandLineArgs().Any(a => string.Equals(a, "/start_server", StringComparison.OrdinalIgnoreCase));

    private static float _nextTidy;
    private static int _tidies;

    public override void OnInitializeMelon()
    {
        Core.Init(LoggerInstance, HarmonyInstance);
        if (!IsServer)
        {
            LoggerInstance.Warning("This is Heimdall's server build, in a client: it does nothing here. Install Heimdall.Client.");
            return;
        }
        Config.Init();
        Places.Load();
        Wire.Start();
        Hall.Start();
        Wire.Received += Received;
        Player.OnPlayerRemoved += Conversation.End;
        CommandService.CommandCollection.Collect(typeof(ServerMod).Assembly);
        LoggerInstance.Msg($"Heimdall {Core.Version} (server). Gemini key {(Config.Key() != null ? "found" : $"missing: put it in {Config.KeyPath}")}.");
    }

    public override void OnUpdate()
    {
        if (!IsServer) return;
        MainThread.Run();
        Conversation.PumpAll();
        Announce.Pump();
        Core.Guard("bifrost", Hall.Tick);
        if (Time.realtimeSinceStartup < _nextTidy) return;
        _nextTidy = Time.realtimeSinceStartup + 10f;
        Conversation.Tidy();
        Core.Guard("admins", TellAdmins);
        // Shrines are learnt as their chunks load (players change their skills, too).
        if (++_tidies % (Conversation.Open ? 3 : 30) == 0) Core.Guard("shrines", () => Shrines.Scan());
    }

    private static readonly System.Collections.Generic.Dictionary<int, float> Refused = new();
    // What each player was last told about being an admin, by user id (players who left are dropped).
    private static readonly System.Collections.Generic.Dictionary<int, (bool admin, float since)> Told = new();
    // Told again for this long after a player turns up: their game may not be listening yet when the first one goes.
    private const float TellFor = 60f;

    // Every few seconds: tells each player whose admin status is new or changed (again for a minute), so the tablet app
    // shows only for admins.
    private static void TellAdmins()
    {
        var here = new System.Collections.Generic.HashSet<int>();
        foreach (var p in Player.AllPlayers)
        {
            if (p is not Player player || player.UserInfo == null || player.PlayerController == null) continue;
            int id = player.UserInfo.Identifier;
            here.Add(id);
            bool admin = Access.Allowed(player);
            float now = Time.realtimeSinceStartup;
            bool same = Told.TryGetValue(id, out var was) && was.admin == admin;
            if (same && now - was.since > TellFor) continue;
            if (!same) Told[id] = (admin, now);
            Wire.SendTo(player, new Frame { Kind = (uint)FrameKind.Admin, On = admin });
        }
        foreach (var id in System.Linq.Enumerable.ToList(Told.Keys)) if (!here.Contains(id)) Told.Remove(id);
    }

    private static void Received(Player from, Frame frame)
    {
        var kind = (FrameKind)frame.Kind;
        if (kind == FrameKind.Begin && !Access.Allowed(from))
        {
            // Once a minute per player at most, so a client that keeps asking can't fill the log.
            if (Refused.TryGetValue(from.UserInfo.Identifier, out float last) && Time.realtimeSinceStartup - last < 60f) return;
            Refused[from.UserInfo.Identifier] = Time.realtimeSinceStartup;
            Core.Log.Msg($"{from.UserInfo.Username} tried to use Heimdall without one of the roles {string.Join(", ", Config.Roles)}.");
            Wire.SendTo(from, new Frame
            {
                Kind = (uint)FrameKind.Status, On = true, Id = Wire.Refused,
                Text = $"Heimdall is for {string.Join(" and ", Config.Roles)} roles on this server.",
            });
            return;
        }
        if (kind != FrameKind.Begin && !Access.Allowed(from)) return;
        if (kind == FrameKind.SelfBifrost)
        {
            Core.Log.Msg($"{from.UserInfo.Username} opened the Bifrost with their arms.");
            _ = Hall.Take(from);
            return;
        }
        if (kind == FrameKind.BifrostTo)
        {
            Hall.Down(from, frame.Text);
            return;
        }
        var c = Conversation.For(from);
        switch (kind)
        {
            case FrameKind.Begin: c.Begin(); break;
            case FrameKind.Mic: c.Mic(frame.Data); break;
            case FrameKind.End: c.Finish(); break;
            case FrameKind.Answer: c.Answer(frame.Id, frame.On); break;
            case FrameKind.Pick: c.Pick(frame.Id, frame.Text); break;
        }
    }
}
