using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Heimdall;

// One Gemini Live API websocket. Messages arrive on a background thread and are handed to the main thread
// (MainThread.Post) before Received runs, so handlers can touch the game.
internal sealed class Live : IDisposable
{
    private const string Endpoint =
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _sending = new(1, 1);

    public event Action<JObject> Received;
    // Why it closed (the server's reason when it gave one).
    public event Action<string> Closed;

    public bool IsOpen => _socket.State == WebSocketState.Open;

    public async Task Open(string key, JObject setup)
    {
        await _socket.ConnectAsync(new Uri($"{Endpoint}?key={Uri.EscapeDataString(key)}"), _stop.Token);
        await Send(setup);
        _ = Task.Run(ReceiveLoop);
    }

    public async Task Send(JObject message)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToString(Formatting.None));
        await _sending.WaitAsync(_stop.Token);
        try
        {
            await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _stop.Token);
        }
        finally
        {
            _sending.Release();
        }
    }

    // Fire and forget, for audio: a failure shows up as the socket closing.
    public void Post(JObject message) => _ = Send(message).ContinueWith(t =>
    {
        if (t.IsFaulted && !_stop.IsCancellationRequested) Core.Log.Warning($"Gemini send failed: {t.Exception?.GetBaseException().Message}");
    });

    private async Task ReceiveLoop()
    {
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        string why = null;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _stop.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    why = $"{result.CloseStatus} {result.CloseStatusDescription}".Trim();
                    break;
                }
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;
                var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                JObject json;
                try
                {
                    json = JObject.Parse(text);
                }
                catch (Exception e)
                {
                    Core.Log.Warning($"Gemini sent something that isn't JSON ({e.Message}).");
                    continue;
                }
                MainThread.Post(() => Received?.Invoke(json));
            }
        }
        catch (Exception e) when (!_stop.IsCancellationRequested)
        {
            why = e.GetBaseException().Message;
        }
        catch
        {
            // Stopped by Dispose.
        }
        if (!_stop.IsCancellationRequested) MainThread.Post(() => Closed?.Invoke(why ?? "closed"));
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        try
        {
            if (_socket.State == WebSocketState.Open)
                _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        }
        catch
        {
            // Closing anyway.
        }
        _socket.Dispose();
    }
}
