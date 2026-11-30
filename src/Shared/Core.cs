using System;
using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace Heimdall;

// What both builds share: the log, and patching that warns instead of failing.
internal static class Core
{
    public const string Version = Build.Version;

    internal static MelonLogger.Instance Log { get; private set; }
    private static HarmonyLib.Harmony _harmony;

    internal static void Init(MelonLogger.Instance log, HarmonyLib.Harmony harmony)
    {
        Log = log;
        _harmony = harmony;
    }

    // Patches one method, or warns and carries on if the game doesn't have it.
    internal static bool Patch(MethodBase target, string name, Type patches, string prefix = null, string postfix = null)
    {
        if (target == null)
        {
            Log.Warning($"{name}: target not found, skipped.");
            return false;
        }
        HarmonyMethod Method(string m) => m == null ? null : new HarmonyMethod(patches, m);
        try
        {
            _harmony.Patch(target, Method(prefix), Method(postfix));
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"{name}: couldn't patch {target.DeclaringType?.Name}.{target.Name}, skipped. {e.Message}");
            return false;
        }
    }

    // Runs a callback from a game event or patch without letting an exception escape into the game.
    internal static void Guard(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            Log.Error($"{what}: {e}");
        }
    }
}
