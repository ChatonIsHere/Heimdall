using HarmonyLib;
using UnityEngine;

namespace Heimdall;

// The Bifrost's float. Leaving: up off the ground, held at the top until the teleport. Arriving (told before the
// teleport): caught as soon as the game puts us at the other end and held in the air until the ground below has
// loaded, then lowered onto it, so a slow load can't drop us through. A height of 0 holds in place instead (caves).
// While it runs, a walking modifier turns off walking's gravity and input, the infinite-fall check is skipped, and
// each frame's move is a Reposition, which walking follows and which resets the fall height (no fall damage).
internal static class Lift
{
    private enum Phase { Idle, Rising, Top, Holding, Lowering }

    // At most: waiting at the top for the teleport, waiting for the teleport after being told we'll arrive, and
    // holding for the ground to load.
    private const float TopSeconds = 6f, ArriveWithin = 15f, HoldSeconds = 30f;
    // The ground must be there this long before we go down onto it (colliders arrive over a few frames).
    private const float SteadySeconds = 0.5f;

    private static Phase _phase;
    private static bool _arriving;
    private static float _start, _riseSeconds, _lowerSeconds, _height, _arriveHeight, _arriveBy, _groundSince;
    private static Vector3 _base, _hold, _seen;
    private static SmoothLocomotion _walking;
    private static readonly Modifier Still = new();
    private static int _ground = -1;

    public static void Patch() => Core.Patch(AccessTools.Method(typeof(SmoothLocomotion), "CheckForInfiniteFall"),
        "Bifrost lift", typeof(Lift), prefix: nameof(SkipFallCheck));

    // up: float up now. Not up: we're about to be teleported; float down (from height metres; 0 holds in place) once
    // we arrive.
    public static void Begin(bool up, float seconds, float height)
    {
        var pc = PlayerController.Current;
        if (pc == null) return;
        _seen = pc.PlayerFeetPosition;
        if (up)
        {
            if (height <= 0f) return;
            _base = pc.PlayerFeetPosition;
            _riseSeconds = Mathf.Max(0.2f, seconds);
            _height = height;
            Start(pc, Phase.Rising);
        }
        else
        {
            _arriving = true;
            _arriveBy = Time.time + ArriveWithin;
            _lowerSeconds = Mathf.Max(0.2f, seconds);
            _arriveHeight = Mathf.Max(0f, height);
        }
        Core.Log.Msg($"Bifrost: {(up ? "up" : "arriving, then down")} {height:F0} m.");
    }

    public static void Tick()
    {
        if (_phase == Phase.Idle && !_arriving) return;
        var pc = PlayerController.Current;
        if (pc == null)
        {
            Finish(null);
            _arriving = false;
            return;
        }
        var feet = pc.PlayerFeetPosition;
        bool jumped = (feet - _seen).sqrMagnitude > 400f;
        if (jumped && _arriving)
        {
            // Just put at the other end: catch it before anything falls.
            _arriving = false;
            _hold = feet + Vector3.up * _arriveHeight;
            _groundSince = -1f;
            Start(pc, Phase.Holding);
            Move(pc, _hold);
            return;
        }
        if (_arriving && Time.time > _arriveBy) _arriving = false;
        float t = Time.time - _start;
        switch (_phase)
        {
            case Phase.Rising:
            case Phase.Top:
                // Teleported with no arrival to make (onto the Bifrost bridge), or it never came.
                if (jumped || t > _riseSeconds + TopSeconds)
                {
                    Finish(pc);
                    break;
                }
                float k = Mathf.Clamp01(t / _riseSeconds);
                Move(pc, _base + Vector3.up * (_height * k * k));
                break;
            case Phase.Holding:
                Move(pc, _hold);
                if (Ground(_hold, out float y))
                {
                    if (_groundSince < 0f) _groundSince = Time.time;
                    if (Time.time - _groundSince < SteadySeconds) break;
                    _base = new Vector3(_hold.x, y + 0.05f, _hold.z);
                    Core.Log.Msg($"Bifrost: ground loaded after {t:F1} s; down {_hold.y - _base.y:F0} m.");
                    // A roof between (a cave, a building): straight onto the floor rather than down through it.
                    bool roof = Physics.Raycast(_base + Vector3.up * 2f, Vector3.up, Mathf.Max(0f, _hold.y - _base.y - 2f), _ground, QueryTriggerInteraction.Ignore);
                    if (roof) Move(pc, _base);
                    if (roof || _hold.y - _base.y < 0.5f) Finish(pc);
                    else Start(pc, Phase.Lowering);
                }
                else
                {
                    _groundSince = -1f;
                    if (t > HoldSeconds)
                    {
                        Core.Log.Warning("Bifrost: no ground loaded below; letting go.");
                        Finish(pc);
                    }
                }
                break;
            case Phase.Lowering:
                // Fast at first, gently at the end.
                float d = Mathf.Clamp01(t / _lowerSeconds);
                Move(pc, Vector3.Lerp(_base, _hold, (1f - d) * (1f - d)));
                if (d >= 1f) Finish(pc);
                break;
        }
    }

    private static void Start(PlayerController pc, Phase phase)
    {
        if (_phase == Phase.Idle)
        {
            _walking = (pc as SmoothLocomotionPlayerController)?.SmoothLocomotion;
            _walking?.InitializeModifier(Still);
        }
        _phase = phase;
        _start = Time.time;
    }

    private static void Move(PlayerController pc, Vector3 feet)
    {
        pc.LocomotionController.MoveTo(feet, LocomotionFunction.Reposition);
        pc.MarkMovedForViewComfort();
        _seen = pc.PlayerFeetPosition;
    }

    private static void Finish(PlayerController pc)
    {
        if (_phase == Phase.Idle) return;
        _phase = Phase.Idle;
        _walking?.RemoveModifier(Still);
        _walking = null;
        if (pc != null)
        {
            _seen = pc.PlayerFeetPosition;
            Core.Log.Msg($"Bifrost: done at {pc.PlayerFeetPosition.y:F1}.");
        }
    }

    // Standable ground below, loaded: terrain or the ground layer.
    private static bool Ground(Vector3 from, out float y)
    {
        if (_ground < 0) _ground = LayerMask.GetMask("Terrain", "Ground");
        y = 0f;
        if (!Physics.Raycast(from + Vector3.up * 0.5f, Vector3.down, out var hit, 600f, _ground, QueryTriggerInteraction.Ignore)) return false;
        y = hit.point.y;
        return true;
    }

    private static bool SkipFallCheck() => _phase == Phase.Idle;

    // Holds walking still: no gravity or stick input while the Bifrost moves the body.
    private sealed class Modifier : ISmoothLocomotionModifier
    {
        public bool CanOverrideMovement => true;
        public bool MovementOverride() => _phase != Phase.Idle;
        public bool IsOverridingMovement() => _phase != Phase.Idle;
        public void GetFrictionMultiplier(ref float friction) { }
        public void GetHeight(ref float height) { }
        public void GetUpwardGrip(ref float upwardGrip) { }
        public void LocomotionUpdate() { }
        public void IsBlockingTeleportation(ref bool isBlocking) { }
    }
}
