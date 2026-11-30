using UnityEngine;

namespace Heimdall;

// Carries the local player up the Bifrost before a teleport and lowers them after. Forced locomotion each frame
// resets the fall height (no fall damage) and tells the comfort vignette we moved.
internal static class Lift
{
    // How long to hold at the top waiting for the teleport, at most.
    private const float HoldSeconds = 4f;
    private static bool _on, _up;
    private static float _start, _seconds, _height;
    private static Vector3 _base, _last;

    // floor: where to land (the Bifrost hall's floor), else where we are now.
    public static void Begin(bool up, float seconds, float height, float? floor = null)
    {
        var pc = PlayerController.Current;
        if (pc == null || height <= 0f) return;
        _base = pc.PlayerFeetPosition;
        if (floor is { } y) _base.y = y + 0.05f;
        _up = up;
        _seconds = Mathf.Max(0.2f, seconds);
        _height = height;
        _start = Time.time;
        _on = true;
        _last = _base;
        // Arriving: up into the column at once, then down.
        if (!up) Move(pc, _base + Vector3.up * height);
    }

    public static void Tick()
    {
        if (!_on) return;
        var pc = PlayerController.Current;
        if (pc == null)
        {
            _on = false;
            return;
        }
        float t = (Time.time - _start) / _seconds;
        float k = Mathf.Clamp01(t);
        if (_up)
        {
            // The teleport came (the game put us somewhere else), or it never did: let go.
            if ((pc.PlayerFeetPosition - _last).sqrMagnitude > 25f || t > 1f + HoldSeconds / _seconds)
            {
                _on = false;
                return;
            }
            Move(pc, _base + Vector3.up * (_height * k * k));
        }
        else
        {
            // Fast at first, gently at the end.
            Move(pc, _base + Vector3.up * (_height * (1f - k) * (1f - k)));
            if (k >= 1f) _on = false;
        }
    }

    private static void Move(PlayerController pc, Vector3 feet)
    {
        _last = feet;
        pc.LocomotionController.MoveTo(feet, LocomotionFunction.ForcedLocomotion);
        pc.MarkMovedForViewComfort();
    }
}
