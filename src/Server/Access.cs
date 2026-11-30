using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Heimdall;

// Who may use Heimdall: players with one of Config.Roles in users.json, read through TavernLib's Roles by
// reflection (so Heimdall builds without TavernLib). Without TavernLib nobody may.
internal static class Access
{
    private static MethodInfo _getRoles;
    private static bool _looked;

    public static IReadOnlyList<string> RolesOf(string username)
    {
        if (!_looked)
        {
            _looked = true;
            _getRoles = AccessTools.TypeByName("TavernLib.ModdingApi.Roles")?.GetMethod("GetRoles", new[] { typeof(string) });
            if (_getRoles == null) Core.Log.Warning("TavernLib's Roles not found: nobody can use Heimdall.");
        }
        if (_getRoles == null || string.IsNullOrEmpty(username)) return Array.Empty<string>();
        try
        {
            return (_getRoles.Invoke(null, new object[] { username }) as IEnumerable<string>)?.ToList() ?? new List<string>();
        }
        catch (Exception e)
        {
            Core.Log.Warning($"Reading {username}'s roles failed: {e.InnerException?.Message ?? e.Message}");
            return Array.Empty<string>();
        }
    }

    public static bool Allowed(Player player)
    {
        var roles = RolesOf(player?.UserInfo?.Username);
        return roles.Any(r => Config.Roles.Any(a => string.Equals(a, r, StringComparison.OrdinalIgnoreCase)));
    }
}
