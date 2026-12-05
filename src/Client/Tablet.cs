using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TabletUILib;

namespace Heimdall;

// Heimdall's tablet app (TabletUILib, optional); its pages are for admins only. It queues commands to Run or
// Cancel, questions to pick from and information to read, and offers the wake word's download.
internal static class Tablet
{
    private enum Kind { Confirm, Choice, Info }

    private sealed class Item
    {
        public Kind Kind;
        public uint Id;
        public string Title, Detail;
        public List<string> Lines = new();
    }

    private static readonly List<Item> Queue = new();
    private static Action<uint, bool> _answer;
    private static Action<uint, string> _pick;
    private static string _last = "Hold an empty hand to your mouth, or say \"Heimdall\", then speak.";
    private static Item _lastInfo;

    // TabletUILib opens the tablet itself only through this (it's internal there).
    private static readonly MethodInfo Toggle = AccessTools.Method(typeof(TabletUI), "Toggle");

    public static void Register(Action<uint, bool> answer, Action<uint, string> pick)
    {
        _answer = answer;
        _pick = pick;
        // A bubble of its own on the tablet, with the mod's icon (the text shows if the picture can't). Added now: the
        // wheel is built once, when the body spawns, before the server can say who's an admin.
        DoxBox.Bubble().App("Heimdall", "HMD", Home).Image("Heimdall.Tablet.png", "Heimdall");
    }

    private static bool _admin;

    // The server says whether this player is an admin: only admins get the app's pages.
    public static void Admin(bool on)
    {
        if (on && !_admin) Core.Log.Msg("You're an admin here: Heimdall's tablet app is yours to use.");
        _admin = on;
        Refresh();
    }

    public static void Refresh()
    {
        if (TabletUI.IsShowing(Home)) TabletUI.Refresh();
    }

    public static void Note(string text)
    {
        _last = text;
        if (TabletUI.IsShowing(Home)) TabletUI.Refresh();
    }

    public static void Confirm(uint id, string command, string reason) =>
        Add(new Item { Kind = Kind.Confirm, Id = id, Title = command, Detail = reason });

    public static void Choice(uint id, string question, List<string> options) =>
        Add(new Item { Kind = Kind.Choice, Id = id, Title = question, Lines = options });

    // A choice answered out loud: it leaves the queue (and the tablet closes if that was all it showed).
    public static void Dismiss(uint id)
    {
        bool showing = Queue.Count > 0 && Queue[0].Kind == Kind.Choice && Queue[0].Id == id && TabletUI.IsShowing(Home);
        if (Queue.RemoveAll(i => i.Kind == Kind.Choice && i.Id == id) == 0 || !showing) return;
        if (Queue.Count > 0) TabletUI.GoHome();
        else TabletUI.Close();
    }

    public static void Info(string title, List<string> lines) =>
        Add(new Item { Kind = Kind.Info, Title = title, Lines = lines });

    private static void Add(Item item)
    {
        Queue.Add(item);
        if (TabletUI.IsShowing(Home)) TabletUI.GoHome();
        else if (TabletUI.IsOpen) TabletUI.Go(Home);
        else if (Toggle != null && PlayerController.Current != null)
            Toggle.Invoke(null, new object[] { PlayerController.Current.LeftController, (Func<Page>)Home });
    }

    private static Page Home()
    {
        if (!_admin) return OnOff(new Page("HEIMDALL", "For this server's admins").Text("Heimdall answers this server's admins only."));
        if (Queue.Count == 0)
        {
            var home = OnOff(new Page("HEIMDALL", "Your last question"));
            foreach (var line in _last.Split('\n')) home.Text(line);
            if (_lastInfo != null) home.Link("last list", _lastInfo.Title, () => InfoPage(_lastInfo, closing: false));
            WakeWord(home);
            home.Link("Microphone", ClientConfig.Microphone.Length > 0 ? ClientConfig.Microphone : "the voice chat one", MicPage);
            home.Link("Replies play on", ClientConfig.Speaker.Length > 0 ? ClientConfig.Speaker : "the game's device", SpeakerPage);
            return home;
        }
        var item = Queue[0];
        var page = item.Kind switch
        {
            Kind.Confirm => new Page("RUN THIS?", string.IsNullOrWhiteSpace(item.Detail) ? "Heimdall wants to run a command" : item.Detail)
                .Text(item.Title)
                .Button("run", "do it", () => Done(item, () => _answer?.Invoke(item.Id, true)))
                .Button("cancel", "don't", () => Done(item, () => _answer?.Invoke(item.Id, false))),
            Kind.Choice => ChoicePage(item),
            _ => InfoPage(item, closing: true),
        };
        if (Queue.Count > 1) page.Text($"{Queue.Count - 1} more waiting");
        return page;
    }

    // Heimdall on or off on this PC: off, nothing listens and the mic is closed.
    private static Page OnOff(Page page) => page.Button(ClientConfig.On ? "Heimdall is on" : "Heimdall is off",
        ClientConfig.On ? "listening for you; tap to turn off" : "not listening, mic closed; tap to turn on", () =>
        {
            ClientConfig.SetOn(!ClientConfig.On);
            TabletUI.Refresh();
        });

    // The wake word: on, waiting for a restart, downloading, or a button to download Vosk.
    private static void WakeWord(Page page)
    {
        if (Wake.Running) page.Text("Wake word", "on");
        else if (VoskSetup.Busy) page.Text("Wake word", VoskSetup.State);
        else if (Vosk.Installed) page.Text("Wake word", "restart the game to turn it on");
        else page.Button("Wake word", "download Vosk, the speech recogniser (56 MB)", () =>
        {
            VoskSetup.Start();
            TabletUI.Refresh();
        });
    }

    // Picks the microphone Heimdall listens with; it switches straight away and is saved.
    private static Page MicPage()
    {
        var page = new Page("MICROPHONE", "What Heimdall listens with");
        void Use(string name)
        {
            ClientConfig.SetMicrophone(name);
            Mic.Reopen();
            TabletUI.Refresh();
        }
        string now = ClientConfig.Microphone;
        page.Button(now.Length == 0 ? "voice chat's (in use)" : "voice chat's", "the one the game's voice chat uses", () => Use(""));
        foreach (var d in Mic.Devices())
        {
            // Windows cuts names to 31 characters, so a saved name may be part of one.
            bool used = now.Length > 0 && (d.IndexOf(now.Trim(), System.StringComparison.OrdinalIgnoreCase) >= 0
                                           || now.IndexOf(d.Trim(), System.StringComparison.OrdinalIgnoreCase) >= 0);
            page.Button(used ? $"{d} (in use)" : d, () => Use(d));
        }
        return page;
    }

    // Picks where replies play; the default is the game's own device (the Windows default).
    private static Page SpeakerPage()
    {
        var page = new Page("REPLIES", "Where Heimdall's voice plays");
        void Use(string name)
        {
            ClientConfig.SetSpeaker(name);
            Speaker.Reopen();
            TabletUI.Refresh();
        }
        string now = ClientConfig.Speaker;
        page.Button(now.Length == 0 ? "the game's device (in use)" : "the game's device", "the Windows default, where the game plays", () => Use(""));
        foreach (var d in WaveOut.Devices())
        {
            bool used = now.Length > 0 && (d.IndexOf(now.Trim(), System.StringComparison.OrdinalIgnoreCase) >= 0
                                           || now.IndexOf(d.Trim(), System.StringComparison.OrdinalIgnoreCase) >= 0);
            page.Button(used ? $"{d} (in use)" : d, () => Use(d));
        }
        return page;
    }

    private static Page ChoicePage(Item item)
    {
        var page = new Page("PICK ONE", item.Title);
        foreach (var option in item.Lines)
            page.Button(option, () => Done(item, () => _pick?.Invoke(item.Id, option)));
        return page.Button("none of these", "I'll say it", () => Done(item, () => _pick?.Invoke(item.Id, "")));
    }

    private static Page InfoPage(Item item, bool closing)
    {
        var page = new Page(item.Title.ToUpperInvariant(), $"{item.Lines.Count} line(s)");
        foreach (var line in item.Lines) page.Text(line);
        if (closing) page.Button("done", () => Done(item, null));
        return page;
    }

    private static void Done(Item item, Action then)
    {
        Queue.Remove(item);
        if (item.Kind == Kind.Info) _lastInfo = item;
        then?.Invoke();
        if (Queue.Count > 0) TabletUI.GoHome();
        else TabletUI.Close();
    }
}
