using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TabletUILib;

namespace Heimdall;

// Heimdall on the in-game tablet, with TabletUILib (optional: this class only loads when it's there). The server
// sends three things, queued and shown one at a time: a command to Run or Cancel, a question with options to pick
// from, and information to read. The home page shows the last exchange.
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
        TabletUI.AddApp("Heimdall", "HMD", Home);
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
        if (Queue.Count == 0)
        {
            var home = new Page("HEIMDALL", "Your last question");
            foreach (var line in _last.Split('\n')) home.Text(line);
            if (_lastInfo != null) home.Link("last list", _lastInfo.Title, () => InfoPage(_lastInfo, closing: false));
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
