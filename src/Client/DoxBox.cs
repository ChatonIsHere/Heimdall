using System.Collections;
using System.Reflection;
using TabletUILib;

namespace Heimdall;

// The Dox Box bubble on the tablet wheel (the golden swirl), shared by all of Dox Box's mods: the first to ask makes
// it, the rest find it by name and add their apps inside. TabletUILib keeps a bubble's entries to itself, so they're
// read by reflection; if a later version moves them, the app goes straight on the wheel as before. The same file is
// in each of the mods (embed the logo as <Mod>.DoxBox.png). Add apps at startup: the wheel is built once per hand menu.
internal static class DoxBox
{
    public const string Name = "Dox Box";
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly FieldInfo Entries = typeof(TabletBubble).GetField("Entries", Any);

    public static TabletBubble Bubble()
    {
        var wheel = TabletUI.Wheel;
        if (Entries?.GetValue(wheel) is not IList entries) return wheel;
        foreach (var e in entries)
        {
            var type = e?.GetType();
            if (type?.GetField("Name", Any)?.GetValue(e) as string == Name && type.GetField("Sub", Any)?.GetValue(e) is TabletBubble sub)
                return sub;
        }
        TabletBubble made = null;
        wheel.Bubble(Name, "DOX", b => made = b).Image("DoxBox.png", Name);
        return made ?? wheel;
    }
}
