using UnityEngine;

namespace Heimdall;

// Experimental: the Bifrost without a word, for admins. Raise both arms up and out in a V and hold; the controllers
// rumble and spark; clap above your head and the Bifrost opens on you. On the bridge, a laser (only you see it) from the hand
// you point with, through the bridge to the ground below; pull that hand's trigger to go down there (everyone near you
// on the bridge goes too). Point up and pull it to go back where the Bifrost took you from.
internal static class SelfBifrost
{
    // The pose: each hand this far above level from the head, give or take Slack, both arms this far apart, held this
    // long. Then the clap has to come within ClapWithin seconds.
    private const float Raise = 45f, Apart = 90f, Slack = 22f, HoldSeconds = 2f, ClapWithin = 3f, Clap = 0.18f;
    // Aiming: the hand must be held out this far from the head; hits this close to the bridge's height are the bridge.
    private const float Reach = 0.4f, BridgeBand = 15f, Range = 800f;
    // Pointing more than this far above level means "back where I was".
    private const float UpAngle = 55f;
    private static readonly Color Cyan = new(0.4f, 0.95f, 1f, 0.9f), Red = new(1f, 0.35f, 0.35f, 0.5f), Gold = new(1f, 0.85f, 0.35f, 0.9f);

    private static float _posedSince = -1f, _armedUntil = -1f, _next;
    private static bool _onBridge, _wasPulling;
    private static float _bridgeY;
    private static LineRenderer _laser;
    private static Transform _dot;
    private static readonly RaycastHit[] Hits = new RaycastHit[32];

    public static bool Admin { get; set; }

    // The server says we're on the bridge (at that height).
    public static void OnBridge(float y)
    {
        _onBridge = true;
        _bridgeY = y;
    }

    public static void Tick(Player local)
    {
        var pc = PlayerController.Current;
        if (!ClientConfig.SelfBifrost || !Admin || pc == null || pc.Head == null)
        {
            Laser(false);
            return;
        }
        Pose(local, pc);
        Aim(local, pc);
    }

    private static void Pose(Player local, PlayerController pc)
    {
        float now = Time.time;
        if (now < _next) return;
        var head = pc.Head.position;
        Vector3 l = Palm(pc.LeftController) - head, r = Palm(pc.RightController) - head;
        if (_armedUntil > now)
        {
            // Armed: a clap above the head opens it.
            if ((l - r).magnitude < Clap && l.y > 0.1f && r.y > 0.1f)
            {
                _armedUntil = -1f;
                _next = now + 10f;
                Core.Log.Msg("The Bifrost gesture: opening it.");
                Spark(pc, 0.5f);
                Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.SelfBifrost });
            }
            return;
        }
        bool posed = Up(l) && Up(r) && Mathf.Abs(Vector3.Angle(l, r) - Apart) <= Slack;
        if (!posed)
        {
            _posedSince = -1f;
            return;
        }
        if (_posedSince < 0f) _posedSince = now;
        else if (now - _posedSince >= HoldSeconds)
        {
            _posedSince = -1f;
            _armedUntil = now + ClapWithin;
            TalkButton.Buzz(0.25f, 0.2f);
            Spark(pc, 0.25f);
        }
    }

    // A little crackle of sparks on both hands (only we see it): armed, and bigger on the clap.
    private static void Spark(PlayerController pc, float size)
    {
        foreach (var c in new[] { pc.LeftController, pc.RightController })
        {
            if (c == null) continue;
            var at = c.GripPoint != null ? c.GripPoint : c.transform;
            Runeworks.Fx.Show("sparks", at.position, new Runeworks.FxOptions
            {
                Scale = size, Duration = 0.7f, Follow = at, Color = new Color(0.55f, 0.85f, 1f), Silent = size < 0.4f,
            });
        }
    }

    // Raised up and out: about Raise above level, at arm's length.
    private static bool Up(Vector3 v) =>
        v.magnitude > 0.35f && Mathf.Abs(Mathf.Asin(Mathf.Clamp(v.normalized.y, -1f, 1f)) * Mathf.Rad2Deg - Raise) <= Slack;

    private static void Aim(Player local, PlayerController pc)
    {
        if (_onBridge && Mathf.Abs(pc.PlayerFeetPosition.y - _bridgeY) > 3f) _onBridge = false;
        if (!_onBridge)
        {
            Laser(false);
            return;
        }
        // The hand held furthest out points, from the eye through the hand.
        var head = pc.Head.position;
        var left = pc.LeftController;
        var right = pc.RightController;
        var hand = (Palm(left) - head).sqrMagnitude >= (Palm(right) - head).sqrMagnitude ? left : right;
        var from = Palm(hand);
        var dir = from - head;
        // A hand holding something isn't pointing (Mjolnir's Hofund aims from the bridge itself).
        if (dir.magnitude < Reach || (hand.Interactor != null && hand.Interactor.IsInteracting))
        {
            Laser(false);
            _wasPulling = false;
            return;
        }
        dir.Normalize();
        // Pointing up: back where the Bifrost took us from. Otherwise down to where the laser lands.
        bool up = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg > UpAngle;
        var at = Vector3.zero;
        bool found = !up && Ground(from, dir, out at);
        if (up) Laser(true, from, from + dir * 20f, true, Gold);
        else Laser(true, from, found ? at : from + dir * 60f, found, found ? Cyan : Red);
        bool pulling = hand.PlayerInput?.RawInput != null && hand.PlayerInput.RawInput.GrabAssist.State;
        if (pulling && !_wasPulling && (up || found))
        {
            _onBridge = false;
            Laser(false);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var text = up ? "back" : $"{at.x.ToString("F1", inv)} {at.y.ToString("F1", inv)} {at.z.ToString("F1", inv)}";
            Wire.SendToServer(local, new Frame { Kind = (uint)FrameKind.BifrostTo, Text = text });
            Core.Log.Msg(up ? "Going back down the Bifrost." : $"Going down the Bifrost to {at.x:F0}, {at.y:F0}, {at.z:F0}.");
        }
        _wasPulling = pulling;
    }

    // The first solid thing along the ray well below the bridge (the bridge and its walls are skipped).
    private static bool Ground(Vector3 from, Vector3 dir, out Vector3 at)
    {
        at = Vector3.zero;
        int n = Physics.RaycastNonAlloc(from, dir, Hits, Range, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            var h = Hits[i];
            if (h.point.y > _bridgeY - BridgeBand || h.distance >= best || h.collider.GetComponentInParent<PlayerController>() != null) continue;
            best = h.distance;
            at = h.point;
        }
        return best < float.MaxValue;
    }

    private static Vector3 Palm(Controller c) => c == null ? Vector3.zero : c.GripPoint != null ? c.GripPoint.position : c.transform.position;

    // The laser and a dot where it lands: cyan when there's somewhere to go, faint red when there isn't, gold pointing
    // up (back where we were).
    private static void Laser(bool on, Vector3 from = default, Vector3 to = default, bool good = false, Color colour = default)
    {
        if (!on)
        {
            if (_laser != null) _laser.enabled = false;
            if (_dot != null) _dot.gameObject.SetActive(false);
            return;
        }
        if (_laser == null)
        {
            var go = new GameObject("Heimdall Bifrost laser");
            Object.DontDestroyOnLoad(go);
            _laser = go.AddComponent<LineRenderer>();
            _laser.material = new Material(Shader.Find("Sprites/Default"));
            _laser.positionCount = 2;
            _laser.startWidth = 0.012f;
            _laser.endWidth = 0.06f;
            _laser.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _laser.receiveShadows = false;
            var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.Destroy(dot.GetComponent<Collider>());
            dot.GetComponent<Renderer>().material = _laser.material;
            dot.transform.localScale = Vector3.one * 0.6f;
            Object.DontDestroyOnLoad(dot);
            _dot = dot.transform;
        }
        _laser.enabled = true;
        _laser.startColor = colour;
        _laser.endColor = new Color(colour.r, colour.g, colour.b, colour.a * 0.6f);
        _laser.SetPosition(0, from);
        _laser.SetPosition(1, to);
        _dot.gameObject.SetActive(good);
        _dot.position = to;
        _dot.localScale = Vector3.one * Mathf.Max(0.3f, Vector3.Distance(from, to) * 0.012f);
        _dot.GetComponent<Renderer>().material.color = colour;
    }
}
