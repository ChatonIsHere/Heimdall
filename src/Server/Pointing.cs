using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Heimdall;

// Who "that guy" is: players in a cone from the eye through a held-out hand, or along the gaze with no hand out.
// PointAngle and PointDistance set the cone. Uses the synced head and hands, so clients need nothing.
internal static class Pointing
{
    private const float Reach = 0.45f; // a hand this far from the head is held out

    public struct Sample
    {
        public Player Target;
        public float Angle, Distance;
        public bool ByHand;
    }

    // Everyone in the cone right now, nearest the middle first.
    public static List<Sample> Now(Player speaker)
    {
        var found = new List<Sample>();
        var body = speaker?.PlayerController;
        if (body == null || body.Head == null) return found;
        var eye = body.Head.position;
        Vector3 from = eye, dir = body.Head.forward;
        bool byHand = false;
        float best = Reach;
        foreach (var hand in new[] { body.LeftController, body.RightController })
        {
            if (hand == null) continue;
            var at = hand.GripPoint != null ? hand.GripPoint.position : hand.transform.position;
            float extended = Vector3.Distance(at, eye);
            if (extended <= best) continue;
            best = extended;
            from = at;
            dir = (at - eye).normalized;
            byHand = true;
        }
        float cone = byHand ? Config.PointAngle : Config.PointAngle * 0.7f; // the eyes aim tighter than a hand
        foreach (var p in World.Online)
        {
            if (p == speaker || p.PlayerController?.Head == null) continue;
            // Their middle, between head and feet.
            var target = Vector3.Lerp(p.PlayerController.Head.position, p.PlayerController.PlayerFeetPosition, 0.4f);
            var to = target - from;
            float distance = to.magnitude;
            if (distance < 0.3f || distance > Config.PointDistance) continue;
            // A little more leeway up close, where a body is wide in view.
            float angle = Vector3.Angle(dir, to);
            if (angle > cone + Mathf.Rad2Deg * Mathf.Atan(0.4f / distance)) continue;
            found.Add(new Sample { Target = p, Angle = angle, Distance = distance, ByHand = byHand });
        }
        return found.OrderBy(s => s.Angle).ToList();
    }

    // Samples gathered while someone talks. Each sample counts once for everyone in the cone; whoever is in it most
    // often wins, unless others were nearly as often (then it's for the speaker to pick).
    public sealed class Tally
    {
        private readonly Dictionary<Player, (int hits, Sample last)> _hits = new();
        private float _nextSample;

        public bool Any => _hits.Count > 0;

        public void Clear() => _hits.Clear();

        public void Add(Player speaker)
        {
            if (Time.realtimeSinceStartup < _nextSample) return;
            _nextSample = Time.realtimeSinceStartup + 0.1f;
            foreach (var s in Now(speaker))
                _hits[s.Target] = (_hits.TryGetValue(s.Target, out var h) ? h.hits + 1 : 1, s);
        }

        // The likely ones, best first: one when it's clear, several when it isn't.
        public List<Sample> Candidates
        {
            get
            {
                var live = _hits.Where(x => x.Key != null && World.Online.Contains(x.Key))
                    .OrderByDescending(x => x.Value.hits).ThenBy(x => x.Value.last.Angle).ToList();
                if (live.Count == 0) return new List<Sample>();
                int top = live[0].Value.hits;
                return live.Where(x => x.Value.hits >= top * 0.6f).Select(x => x.Value.last).ToList();
            }
        }

        public int Hits(Player p) => p != null && _hits.TryGetValue(p, out var h) ? h.hits : 0;
    }
}
