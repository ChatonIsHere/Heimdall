using Runeworks;
using UnityEngine;

namespace Heimdall;

// A small rune circle over your left hand while Heimdall listens, staying until the answer starts (or 15 s): only you
// see it, so you know it heard its name.
internal static class Cue
{
    private static int _handle;
    private static float _until;

    public static void Listening() => Show(float.MaxValue);

    // The question has gone; waiting for the answer.
    public static void Thinking()
    {
        if (_handle != 0) _until = Time.time + 15f;
    }

    public static void Done()
    {
        Fx.Stop(_handle);
        _handle = 0;
    }

    public static void Update()
    {
        if (_handle != 0 && Time.time > _until) Done();
    }

    private static void Show(float until)
    {
        _until = until;
        if (_handle != 0 || !ClientConfig.Cue) return;
        var hand = PlayerController.Current != null ? PlayerController.Current.LeftController : null;
        if (hand == null) return;
        var at = hand.GripPoint != null ? hand.GripPoint : hand.transform;
        _handle = Fx.Show("rune-halo", at.position, new FxOptions { Follow = at, Duration = -1f, Pattern = "heimdall" });
    }
}
