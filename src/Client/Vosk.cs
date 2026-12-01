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

    [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    // The library's functions, taken from the loaded module (the game's Mono doesn't find it by name).
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetLogLevel(int level);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr ModelNew(string path);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr RecognizerNew(IntPtr model, float rate);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetMax(IntPtr rec, int max);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AcceptWaveform(IntPtr rec, short[] data, int length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Get(IntPtr rec);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Reset(IntPtr rec);

    private static SetLogLevel vosk_set_log_level;
    private static ModelNew vosk_model_new;
    private static RecognizerNew vosk_recognizer_new;
    private static SetMax vosk_recognizer_set_max_alternatives;
    private static AcceptWaveform vosk_recognizer_accept_waveform_s;
    private static Get vosk_recognizer_result, vosk_recognizer_partial_result, vosk_recognizer_final_result;
    private static Reset vosk_recognizer_reset;

    private static T Fn<T>(IntPtr lib, string name) where T : Delegate
    {
        var p = GetProcAddress(lib, name);
        if (p == IntPtr.Zero) throw new InvalidOperationException($"libvosk has no {name}");
        return (T)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
    }

    public static string Folder => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "Heimdall", "vosk");
    public static bool Installed => File.Exists(Path.Combine(Folder, "libvosk.dll")) && Directory.Exists(Path.Combine(Folder, "model"));

    private static IntPtr _model, _rec;

    // Loads the library (its own folder, so it finds the DLLs it needs beside it) and the model. Slow: about a
    // second. Throws with a reason.
    public static void Load(Action<string> step)
    {
        // LOAD_WITH_ALTERED_SEARCH_PATH: the DLLs libvosk needs are found next to it.
        var dll = Path.GetFullPath(Path.Combine(Folder, "libvosk.dll"));
        var lib = LoadLibraryExW(dll, IntPtr.Zero, 0x8);
        if (lib == IntPtr.Zero)
            throw new InvalidOperationException($"couldn't load {dll} (Windows error {Marshal.GetLastWin32Error()})");
        vosk_set_log_level = Fn<SetLogLevel>(lib, "vosk_set_log_level");
        vosk_model_new = Fn<ModelNew>(lib, "vosk_model_new");
        vosk_recognizer_new = Fn<RecognizerNew>(lib, "vosk_recognizer_new");
        vosk_recognizer_set_max_alternatives = Fn<SetMax>(lib, "vosk_recognizer_set_max_alternatives");
        vosk_recognizer_accept_waveform_s = Fn<AcceptWaveform>(lib, "vosk_recognizer_accept_waveform_s");
        vosk_recognizer_result = Fn<Get>(lib, "vosk_recognizer_result");
        vosk_recognizer_partial_result = Fn<Get>(lib, "vosk_recognizer_partial_result");
        vosk_recognizer_final_result = Fn<Get>(lib, "vosk_recognizer_final_result");
        vosk_recognizer_reset = Fn<Reset>(lib, "vosk_recognizer_reset");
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
