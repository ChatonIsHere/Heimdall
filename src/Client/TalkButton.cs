using UnityEngine;
using Valve.VR;

namespace Heimdall;

// A talk button, and the buzz when listening starts. The button: a quick double-press of the toggle-grab button (Index: the trackpad; Touch: the trigger) on an empty
// hand starts a question, as the wake word does. Only an empty hand, so it never fights the game's grab lock.
internal static class TalkButton
{
    private const string Path = "/actions/a_township_tale/in/ToggleGrabDoubleTap";
    // The second press must come this soon after the first, seconds.
    private const float Gap = 0.4f;

    private const string HapticPath = "/actions/a_township_tale/out/Haptic";
    private static SteamVR_Action_Vibration _haptic;
    private static bool _noHaptics;
    private static SteamVR_Action_Boolean _action;
    private static bool _missing;
    private static readonly float[] Last = { -10f, -10f };

    // A short buzz in both hands: Heimdall is listening.
    public static void Buzz() => Buzz(0.45f, 0.08f);

    public static void Buzz(float amplitude, float seconds)
    {
        if (!ClientConfig.Buzz || _noHaptics) return;
        try
        {
            _haptic ??= SteamVR_Input.GetActionFromPath<SteamVR_Action_Vibration>(HapticPath, returnNulls: true);
            if (_haptic == null) return;
            _haptic.Execute(0f, seconds, 160f, amplitude, SteamVR_Input_Sources.LeftHand);
            _haptic.Execute(0f, seconds, 160f, amplitude, SteamVR_Input_Sources.RightHand);
        }
        catch (System.Exception)
        {
            _noHaptics = true; // No SteamVR here.
        }
    }

    public static bool Pressed(PlayerController pc)
    {
        if (ClientConfig.TalkButton != "DoubleTap" || pc == null) return false;
        if (_action == null && !_missing)
        {
            _action = SteamVR_Input.GetBooleanActionFromPath(Path);
            _missing = _action == null;
            if (_missing) Core.Log.Warning($"No SteamVR action {Path}: the talk button can't work here.");
        }
        if (_action == null) return false;
        for (int i = 0; i < 2; i++)
        {
            var c = i == 0 ? pc.LeftController : pc.RightController;
            if (c == null || c.Interactor == null || c.Interactor.IsInteracting)
            {
                Last[i] = -10f;
                continue;
            }
            bool down;
            try
            {
                down = _action[i == 0 ? SteamVR_Input_Sources.LeftHand : SteamVR_Input_Sources.RightHand].stateDown;
            }
            catch (System.Exception)
            {
                // No SteamVR input here (flat screen, or a bot): the button stays off.
                _action = null;
                _missing = true;
                return false;
            }
            if (!down) continue;
            float now = Time.unscaledTime;
            if (now - Last[i] <= Gap)
            {
                Last[i] = -10f;
                return true;
            }
            Last[i] = now;
        }
        return false;
    }
}
