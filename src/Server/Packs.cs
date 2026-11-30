using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Inventory;
using Alta.Networking;
using UnityEngine;

namespace Heimdall;

// Many of an item at once: in pouches (one stack each) or in a bag whose slots take it.
internal static class Packs
{
    public enum Pack { Auto, Loose, Pouch, Bag }

    // Bags by prefab hash, in the order they're picked: Ore, Timber, Wooden, Bag, Hoarder, Forage Basket (last, as it's
    // for food).
    private static readonly uint[] Bags = { 64560, 25122, 30060, 35324, 54214, 39880 };
    // Slots that take anything; a bag with only these isn't made for the item.
    private static readonly HashSet<string> Generic = new() { "Standard Storage Dock", "Hoarder Storage Dock" };
    // More pouches than this, and auto picks a bag if one takes them all.
    private const int MostPouches = 3;

    public static Pack Parse(string s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "loose" => Pack.Loose,
        "pouch" or "pouches" => Pack.Pouch,
        "bag" or "bags" => Pack.Bag,
        _ => Pack.Auto,
    };

    public static Item ItemOf(NetworkPrefab prefab) => prefab.GetComponentInChildren<Pickup>(true)?.Item;

    public static bool Stacks(Item item) => item != null && item.IsStackable && item.DockedStackSize > 1;

    // How many of the item one slot holds, or 0 if it won't take it.
    private static int Room(PickupDock dock, Item item)
    {
        if (dock?.Settings == null || dock.CheckAllowed(item) != PickupDock.AllowedResult.Ok) return 0;
        return Stacks(item) ? item.DockedStackSize * Math.Max(1, dock.Settings.MaxContainedStacks) : 1;
    }

    // The bag to use: one made for the item that holds them all, else any that holds them all, else the roomiest.
    public static NetworkPrefab Bag(Item item, int count)
    {
        var options = new List<(NetworkPrefab bag, int room, bool made)>();
        foreach (var hash in Bags)
        {
            var bag = PrefabManager.GetPrefab(hash);
            if (bag == null) continue;
            var docks = bag.GetComponentsInChildren<PickupDock>(true);
            int room = docks.Sum(d => Room(d, item));
            if (room > 0) options.Add((bag, room, docks.Any(d => Room(d, item) > 0 && !Generic.Contains(d.Settings.name))));
        }
        return options.FirstOrDefault(o => o.made && o.room >= count).bag
            ?? options.FirstOrDefault(o => o.room >= count).bag
            ?? options.OrderByDescending(o => o.room).FirstOrDefault().bag;
    }

    // What auto means for this many: pouches for a stack, a bag when that's a lot of pouches and one holds them all.
    public static Pack Choose(Pack asked, Item item, int count)
    {
        if (asked != Pack.Auto) return asked;
        if (count < 2 || !Stacks(item)) return Pack.Loose;
        if ((count + item.DockedStackSize - 1) / item.DockedStackSize <= MostPouches) return Pack.Pouch;
        var bag = Bag(item, count);
        return bag != null && bag.GetComponentsInChildren<PickupDock>(true).Sum(d => Room(d, item)) >= count ? Pack.Bag : Pack.Pouch;
    }

    // Spawns a container at a spot and fills it with up to count of the item. Returns it (null if none went in) and how
    // many went in.
    public static (NetworkEntity box, int put) Fill(NetworkPrefab container, Item item, int count, Vector3 at, Action<Pickup> modify)
    {
        var chunk = Alta.Chunks.LocationChunkHelper.GetBestContaining(at);
        var box = SpawnHelper.Spawn(container, SpawnData.Default, chunk, at, Quaternion.identity);
        if (box == null) return (null, 0);
        var docks = box.CommonPickup?.SubDocks?.Docks ?? Enumerable.Empty<PickupDock>();
        int put = 0;
        foreach (var dock in docks.ToList())
        {
            int n = Math.Min(count - put, Room(dock, item));
            if (n <= 0) continue;
            if (SpawnHelper.SpawnDocked(item, n, SpawnData.Default, dock, chunk, modify)) put += n;
            if (put >= count) break;
        }
        if (put > 0) return (box, put);
        // Nothing would go in: no empty container left lying about.
        box.SceneDestroy();
        return (null, 0);
    }
}
