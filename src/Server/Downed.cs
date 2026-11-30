using System.Reflection;
using Alta.PlayerStates;

namespace Heimdall;

// Players knocked down: alive but down, until someone revives them with crystals (the revive orbs) or the timer runs
// out and they die. Healing doesn't lift it; the game only does when its revive activity completes, so a revive here
// completes it the same way (they come back with the game's revival health and debuffs).
internal static class Downed
{
    private static readonly MethodInfo Completed =
        typeof(DownedState).GetMethod("OnActivityCompleted", BindingFlags.Instance | BindingFlags.NonPublic);

    public static bool Is(Player p) => p?.StateManager?.CurrentState is DownedState;

    // "downed", "dead" or null when they're playing as usual.
    public static string State(Player p) =>
        p?.StateManager == null ? null
        : p.StateManager.CurrentStateType switch
        {
            PlayerStateType.Downed => "downed",
            PlayerStateType.Dead => "dead",
            _ => null,
        };

    // Null when it worked; else why not.
    public static string Revive(Player p)
    {
        if (p?.StateManager?.CurrentState is not DownedState state)
            return State(p) == "dead" ? "dead, not downed: they come back at their respawn point" : "isn't downed";
        if (Completed == null) return "can't be revived by this version of the game (no revive hook)";
        Completed.Invoke(state, null);
        return null;
    }
}
