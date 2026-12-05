using System;
using System.Collections.Generic;
using System.Linq;
using MelonLoader;
using UnityEngine;

namespace Heimdall;

internal static class ClientConfig
{
    private static MelonPreferences_Entry<bool> _on, _chimes, _cue, _buzz, _selfBifrost, _skyLook;
    private static MelonPreferences_Entry<float> _reach, _volume, _skyAngle;
    private static MelonPreferences_Entry<string> _microphone, _speaker, _key, _talkButton;
    private static MelonPreferences_Entry<int> _speechLevel;
    private static MelonPreferences_Entry<bool> _wakeWord, _wakeLog, _gesture;
    private static MelonPreferences_Entry<string> _wakeWords, _wakeSpellings, _wakeLearned;

    // Heimdall on this PC. Off: no wake word, talk button, key, gesture or sky look, and the mic stays closed.
    public static bool On => _on.Value;

    public static void SetOn(bool on)
    {
        _on.Value = on;
        MelonPreferences.Save();
    }

    // Also ask by looking up at the sky and speaking.
    public static bool SkyLook => _skyLook.Value;
    // How far above the horizon (degrees) the head must point for the sky look.
    public static float SkyAngle => Mathf.Clamp(_skyAngle.Value, 20f, 85f);
    public static bool Chimes => _chimes.Value;
    public static bool Cue => _cue.Value;
    public static bool Buzz => _buzz.Value;
    public static bool SelfBifrost => _selfBifrost.Value;
    // How close (metres) an empty hand must come to the mouth, where food is eaten.
    public static float Reach => Mathf.Clamp(_reach.Value, 0.02f, 0.3f);
    public static float Volume => Mathf.Clamp01(_volume.Value);
    public static string Microphone => _microphone.Value.Trim();
    public static string TalkButton => _talkButton.Value.Trim();

    public static void SetSpeaker(string name)
    {
        _speaker.Value = name ?? "";
        MelonPreferences.Save();
    }

    public static void SetMicrophone(string name)
    {
        _microphone.Value = name ?? "";
        MelonPreferences.Save();
    }
    public static string Speaker => _speaker.Value.Trim();
    // How loud (of 32767) a 50 ms stretch has to be to count as speech; quieter questions aren't sent.
    public static int SpeechLevel => Math.Max(1, _speechLevel.Value);
    public static bool WakeWord => _wakeWord.Value;
    // Also start a question with an empty hand at the mouth (off: the wake word only).
    public static bool Gesture => _gesture.Value;
    public static bool WakeLog => _wakeLog.Value;
    public static string[] WakeWords => List(_wakeWords.Value);
    // Other ways the recogniser writes the wake word for different voices, matched word for word.
    public static HashSet<string> WakeSpellings => new(List(_wakeSpellings.Value).Select(s => s.ToLowerInvariant()));
    public static HashSet<string> WakeLearned => new(List(_wakeLearned.Value).Select(s => s.ToLowerInvariant()));

    // Saves a spelling the listener learnt from this voice (it counts when said on its own).
    public static void AddLearned(string spelling)
    {
        if (WakeLearned.Contains(spelling)) return;
        _wakeLearned.Value = string.Join(", ", WakeLearned.Append(spelling));
        MelonPreferences.Save();
    }

    private static string[] List(string s) =>
        (s ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();

    public static KeyCode Key => Enum.TryParse(_key.Value.Trim(), true, out KeyCode k) ? k : KeyCode.None;

    public static void Init()
    {
        var c = MelonPreferences.CreateCategory("Heimdall");
        // A new name: "Enabled" was on by default, and turning Heimdall on is now each player's choice.
        _on = c.CreateEntry("On", false, description: "Heimdall on this PC. Off: no wake word, talk button, key, gesture or sky look, and the mic stays closed. The tablet app turns it on and off too.");
        _reach = c.CreateEntry("Reach", 0.08f, description: "How close (metres) the hand must come to the mouth.");
        _microphone = c.CreateEntry("Microphone", "", description: "Microphone name; empty uses the voice chat one, or the default.");
        _speaker = c.CreateEntry("Speaker", "", description: "Playback device for replies; empty uses the Windows default, which the game plays on too.");
        _speechLevel = c.CreateEntry("SpeechLevel", 300, description: "How loud speech must be to send a question (talking is ~400+, a quiet room ~50).");
        _volume = c.CreateEntry("Volume", 1f, description: "Reply volume, 0 to 1.");
        _chimes = c.CreateEntry("Chimes", true, description: "A chime when it starts and stops listening.");
        _selfBifrost = c.CreateEntry("SelfBifrost", true, description: "Experimental, admins: arms up in a V, hold, then clap above your head to open the Bifrost; on the bridge, point and pull the trigger to go down.");
        _buzz = c.CreateEntry("Buzz", true, description: "A short buzz in both controllers when it starts listening.");
        _cue = c.CreateEntry("Cue", false, description: "A small rune circle over your left hand while it listens, until the answer starts (only you see it).");
        _gesture = c.CreateEntry("Gesture", false, description: "Also start a question by holding an empty hand to the mouth (or the Key). Off: the wake word only.");
        _wakeWord = c.CreateEntry("WakeWord", true, description: "Listen for the wake word all the time (on this PC only; needs Vosk in UserData/Heimdall/vosk).");
        _wakeWords = c.CreateEntry("WakeWords", "Heimdall", description: "Wake words, matched by how they sound.");
        _wakeSpellings = c.CreateEntry("WakeSpellings", "haim doll, heim dall, heim doll, him dull, hime dull, hindle, i'm doll, hey m doll, high m doll",
            description: "Other ways the recogniser writes the wake word in different voices, matched word for word.");
        _wakeLearned = c.CreateEntry("WakeLearned", "", description: "Spellings the listener learnt from your voice (a short miss just before a hit, twice). They count when said on their own; delete any that misfire.");
        _wakeLog = c.CreateEntry("WakeLog", false, description: "Log what the wake word listener hears (stays on this PC), to tune the spellings.");
        _talkButton = c.CreateEntry("TalkButton", "DoubleTap", description: "DoubleTap: double-press the toggle-grab button (Index: trackpad; Touch: trigger) on an empty hand to ask, like saying the name. Off: no button.");
        _skyLook = c.CreateEntry("SkyLook", false, description: "Also ask by looking up at the sky and speaking, without the wake word.");
        _skyAngle = c.CreateEntry("SkyAngle", 55f, description: "Sky look: how far above the horizon you must look, degrees (20 to 85).");
        _key = c.CreateEntry("Key", "None", description: "Hold this key to talk, for flat screen (a Unity KeyCode such as V).");
    }
}
