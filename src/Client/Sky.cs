using System;
using System.Collections.Generic;
using UnityEngine;

namespace Heimdall;

// The sky look: head tipped up past SkyAngle for a moment, then speech, starts a question. It needs looking away
// again before it fires a second time, so talking on with your head up asks only once.
internal static class Sky
{
    private const int Window = Wire.MicRate / 20; // 50 ms
    private const float Settle = 0.3f;            // looking up this long first
    private const int Loud = 3;                   // 150 ms of speech

    private static float _upSince = -1f;
    private static bool _armed = true;
    private static int _n, _loud;
    private static double _sum;

    // Every frame with the new mic samples. True once: looking up, then talking.
    public static bool Heard(PlayerController body, List<short> fresh)
    {
        var head = body != null ? body.Head : null;
        bool up = head != null && Vector3.Angle(head.forward, Vector3.up) <= 90f - ClientConfig.SkyAngle;
        if (!up)
        {
            _upSince = -1f;
            _armed = true;
            _loud = 0;
            return false;
        }
        if (_upSince < 0f) _upSince = Time.unscaledTime;
        foreach (var s in fresh)
        {
            _sum += (double)s * s;
            if (++_n < Window) continue;
            bool loud = Math.Sqrt(_sum / Window) >= ClientConfig.SpeechLevel;
            _n = 0;
            _sum = 0;
            _loud = loud ? _loud + 1 : 0;
        }
        if (!_armed || Time.unscaledTime - _upSince < Settle || _loud < Loud) return false;
        _armed = false;
        _loud = 0;
        return true;
    }
}
