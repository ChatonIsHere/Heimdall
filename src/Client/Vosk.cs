using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Heimdall;

// Vosk (Apache 2.0, alphacephei.com/vosk): offline speech recognition, used only to hear the wake word. Its native
// library and model live in UserData/Heimdall/vosk; nothing is sent anywhere. All calls but Load come from one
// background thread.
internal static class Vosk
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

    [DllImport("libvosk")] private static extern void vosk_set_log_level(int level);
    [DllImport("libvosk")] private static extern IntPtr vosk_model_new(string path);
    [DllImport("libvosk")] private static extern IntPtr vosk_recognizer_new(IntPtr model, float rate);
    [DllImport("libvosk")] private static extern void vosk_recognizer_set_max_alternatives(IntPtr rec, int max);
    [DllImport("libvosk")] private static extern int vosk_recognizer_accept_waveform_s(IntPtr rec, short[] data, int length);
    [DllImport("libvosk")] private static extern IntPtr vosk_recognizer_result(IntPtr rec);
    [DllImport("libvosk")] private static extern IntPtr vosk_recognizer_partial_result(IntPtr rec);
    [DllImport("libvosk")] private static extern IntPtr vosk_recognizer_final_result(IntPtr rec);
    [DllImport("libvosk")] private static extern void vosk_recognizer_reset(IntPtr rec);

    public static string Folder => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "vosk");
    public static bool Installed => File.Exists(Path.Combine(Folder, "libvosk.dll")) && Directory.Exists(Path.Combine(Folder, "model"));

    private static IntPtr _model, _rec;

    // Loads the library (its own folder, so it finds the DLLs it needs beside it) and the model. Slow: about a
    // second. Throws with a reason.
    public static void Load(Action<string> step)
    {
        // LOAD_WITH_ALTERED_SEARCH_PATH: the DLLs libvosk needs are found next to it. Once loaded, "libvosk" in the
        // imports above resolves to it.
        var dll = Path.GetFullPath(Path.Combine(Folder, "libvosk.dll"));
        if (LoadLibraryExW(dll, IntPtr.Zero, 0x8) == IntPtr.Zero)
            throw new InvalidOperationException($"couldn't load {dll} (Windows error {Marshal.GetLastWin32Error()})");
        step("library loaded");
        vosk_set_log_level(-1);
        _model = vosk_model_new(Path.GetFullPath(Path.Combine(Folder, "model")));
        if (_model == IntPtr.Zero) throw new InvalidOperationException("couldn't load the model");
        step("model loaded");
        _rec = vosk_recognizer_new(_model, Wire.MicRate);
        vosk_recognizer_set_max_alternatives(_rec, 3);
    }

    // Feeds audio. Returns the finished result's JSON when Vosk decided an utterance ended inside it, else null.
    public static string Accept(short[] samples, int count) =>
        vosk_recognizer_accept_waveform_s(_rec, samples, count) != 0 ? Text(vosk_recognizer_result(_rec)) : null;

    public static string Partial() => Text(vosk_recognizer_partial_result(_rec));

    // Ends the utterance: its result's JSON, and a clean start for the next.
    public static string Final()
    {
        var json = Text(vosk_recognizer_final_result(_rec));
        vosk_recognizer_reset(_rec);
        return json;
    }

    private static string Text(IntPtr p) => p == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(p) ?? "";
}
