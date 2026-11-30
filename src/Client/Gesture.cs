using UnityEngine;

namespace Heimdall;

// An empty hand held at the mouth (the Eater trigger, where food is eaten) means "listen"; taking it away means
// "that's all". Or the key, held.
internal static class Gesture
{
    private const float HoldToStart = 0.25f, AwayToEnd = 0.3f, Longest = 30f, Slack = 0.05f;

    private static PlayerController _body;
    private static Collider _mouth;
    private static float _near, _away, _since;
    // After a stop or a failed start, the hand has to leave before it can start again.
    private static bool _mustLeave;

    public static bool Talking { get; private set; }

    // Returns +1 when listening should start, -1 when it should end, 0 otherwise.
    public static int Update()
    {
        bool at = AtMouth(Talking ? ClientConfig.Reach + Slack : ClientConfig.Reach) || KeyHeld();
        float now = Time.unscaledTime;
        if (!Talking)
        {
            if (_mustLeave)
            {
                _mustLeave = at;
                return 0;
            }
            _near = at ? _near + Time.unscaledDeltaTime : 0f;
            if (_near < HoldToStart && !(at && KeyHeld())) return 0;
            Talking = true;
            _since = now;
            _away = 0f;
            return 1;
        }
        _away = at ? 0f : _away + Time.unscaledDeltaTime;
        if (_away < AwayToEnd && !(!at && KeyUp()) && now - _since < Longest) return 0;
        Talking = false;
        _near = 0f;
        return -1;
    }

    public static void Cancel()
    {
        Talking = false;
        _near = 0f;
        _mustLeave = true;
    }

    private static bool KeyHeld() => ClientConfig.Key != KeyCode.None && Input.GetKey(ClientConfig.Key);
    private static bool KeyUp() => ClientConfig.Key != KeyCode.None && Input.GetKeyUp(ClientConfig.Key);

    private static bool AtMouth(float reach)
    {
        var body = PlayerController.Current;
        if (body == null) return false;
        if (body != _body || _mouth == null)
        {
            _body = body;
            var eater = body.GetComponentInChildren<Eater>(true);
            _mouth = eater != null ? eater.GetComponent<Collider>() : null;
            Core.Log.Msg(_mouth != null ? $"Found the mouth ({eater.name}, {_mouth.GetType().Name})." : "This body has no mouth (Eater) to listen at.");
            if (_mouth == null) return false;
        }
        return Near(body.LeftController, reach) || Near(body.RightController, reach);
    }

    private static bool Near(Controller hand, float reach)
    {
        if (hand == null || hand.Interactor == null || hand.Interactor.IsInteracting) return false;
        var palm = hand.GripPoint != null ? hand.GripPoint.position : hand.transform.position;
        var closest = _mouth.ClosestPoint(palm);
        return (closest - palm).sqrMagnitude <= reach * reach;
    }
}
