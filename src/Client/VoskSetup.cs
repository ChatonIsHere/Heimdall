using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Threading;

namespace Heimdall;

// Downloads Vosk for the wake word into UserData/Heimdall/vosk, in the background: the library and its small English
// model, each checked against a known hash. It loads on the next start.
internal static class VoskSetup
{
    private const string LibUrl = "https://github.com/alphacep/vosk-api/releases/download/v0.3.45/vosk-win64-0.3.45.zip";
    private const string LibSha = "f1dcc9cca460630f81ea8f71794f69c80bed6556d2a4e6237b5785e1d2dff34b";
    private const string ModelUrl = "https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip";
    private const string ModelSha = "30f26242c4eb449f948e42cb302dd7a686cb29a3423a8367f99ff41780942498";

    private static volatile string _state = "";
    private static volatile bool _busy, _finished;

    public static bool Busy => _busy;
    public static string State => _state;

    // True once, after a download has finished (for the restart prompt).
    public static bool TakeFinished()
    {
        if (!_finished) return false;
        _finished = false;
        return true;
    }

    public static void Start()
    {
        if (_busy || Vosk.Installed) return;
        _busy = true;
        _state = "Starting the download...";
        new Thread(Run) { IsBackground = true, Name = "Heimdall Vosk download" }.Start();
    }

    private static void Run()
    {
        var temp = Vosk.Folder + ".download";
        try
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            Directory.CreateDirectory(temp);
            var lib = Fetch(LibUrl, LibSha, Path.Combine(temp, "vosk.zip"), "the speech recogniser");
            var model = Fetch(ModelUrl, ModelSha, Path.Combine(temp, "model.zip"), "its English model");
            _state = "Unpacking...";
            Directory.CreateDirectory(Vosk.Folder);
            // The library's DLLs go straight in the folder.
            using (var zip = ZipFile.OpenRead(lib))
                foreach (var e in zip.Entries)
                    if (e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) e.ExtractToFile(Path.Combine(Vosk.Folder, e.Name), true);
            // The model's single top folder becomes model/.
            var unpacked = Path.Combine(temp, "model");
            ZipFile.ExtractToDirectory(model, unpacked);
            var dirs = Directory.GetDirectories(unpacked);
            var target = Path.Combine(Vosk.Folder, "model");
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.Move(dirs.Length == 1 ? dirs[0] : unpacked, target);
            _state = "Downloaded. Restart the game to use the wake word.";
            _finished = true;
            Core.Log.Msg($"Vosk downloaded to {Vosk.Folder}; it loads on the next start.");
        }
        catch (Exception e)
        {
            _state = $"Couldn't download Vosk: {e.Message}";
            Core.Log.Warning(_state);
        }
        finally
        {
            try
            {
                if (Directory.Exists(temp)) Directory.Delete(temp, true);
            }
            catch (IOException)
            {
                // Left behind; the next try clears it.
            }
            _busy = false;
        }
    }

    // Downloads to a file, showing progress, and refuses it unless its hash matches.
    private static string Fetch(string url, string sha, string file, string what)
    {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.UserAgent = "Heimdall";
        using (var response = request.GetResponse())
        using (var input = response.GetResponseStream())
        using (var output = File.Create(file))
        {
            long total = response.ContentLength, done = 0;
            var buffer = new byte[81920];
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, n);
                done += n;
                _state = total > 0 ? $"Downloading {what}: {100 * done / total}% of {total / 1048576} MB" : $"Downloading {what}: {done / 1048576} MB";
            }
        }
        using var sha256 = SHA256.Create();
        using var check = File.OpenRead(file);
        var hash = BitConverter.ToString(sha256.ComputeHash(check)).Replace("-", "").ToLowerInvariant();
        if (hash != sha) throw new InvalidDataException($"{what} didn't match its known hash");
        return file;
    }
}
