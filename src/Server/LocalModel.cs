using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Heimdall;

// A self-hosted model through Ollama's chat API, for turning a request into function calls. The long, fixed context
// goes first as the system message, so Ollama reuses it between requests; what changes goes in the user message.
// The reply is held to a JSON schema, which also keeps it short. No game types here, so it's tested offline.
internal static class LocalModel
{
    public sealed class Reply
    {
        public bool ForMe = true;
        public string Say = "";
        public List<(string name, JObject args)> Calls = new();
    }

    // The reply's shape: whether it was meant for Heimdall, the calls to make in order, and anything to say.
    public static JObject Schema(IEnumerable<string> functions) => new()
    {
        ["type"] = "object",
        ["properties"] = new JObject
        {
            ["for_me"] = new JObject { ["type"] = "boolean" },
            ["calls"] = new JObject
            {
                ["type"] = "array",
                ["items"] = new JObject
                {
                    ["type"] = "object",
                    ["properties"] = new JObject
                    {
                        ["name"] = new JObject { ["type"] = "string", ["enum"] = new JArray(functions) },
                        ["args"] = new JObject { ["type"] = "object" },
                    },
                    ["required"] = new JArray("name", "args"),
                },
            },
            ["say"] = new JObject { ["type"] = "string" },
        },
        ["required"] = new JArray("for_me", "calls", "say"),
    };

    public static JObject Request(string model, string context, string now, string request, IEnumerable<string> functions, int numCtx, string keepAlive) => new()
    {
        ["model"] = model,
        ["stream"] = false,
        // Thinking on a CPU costs minutes and fights the schema.
        ["think"] = false,
        ["keep_alive"] = keepAlive,
        ["options"] = new JObject { ["num_ctx"] = numCtx, ["temperature"] = 0 },
        ["format"] = Schema(functions),
        ["messages"] = new JArray
        {
            new JObject { ["role"] = "system", ["content"] = context },
            new JObject { ["role"] = "user", ["content"] = $"{now}\n\nRequest: {request}\n/no_think" },
        },
    };

    // The model's message as a reply. Calls to functions it wasn't offered are dropped.
    public static Reply Parse(string response, ICollection<string> functions)
    {
        var content = (string)JObject.Parse(response)["message"]?["content"] ?? "";
        // Some models still wrap it in a think block or a code fence.
        int think = content.IndexOf("</think>", StringComparison.Ordinal);
        if (think >= 0) content = content.Substring(think + 8);
        int open = content.IndexOf('{'), close = content.LastIndexOf('}');
        if (open < 0 || close < open) throw new FormatException("The local model's reply has no JSON in it.");
        var json = JObject.Parse(content.Substring(open, close - open + 1));
        var reply = new Reply
        {
            ForMe = json["for_me"]?.Type != JTokenType.Boolean || (bool)json["for_me"],
            Say = ((string)json["say"] ?? "").Trim(),
        };
        foreach (var call in json["calls"] as JArray ?? new JArray())
        {
            var name = (string)call["name"];
            if (name == null || !functions.Contains(name)) continue;
            reply.Calls.Add((name, call["args"] as JObject ?? new JObject()));
        }
        return reply;
    }

    // Posts the request; null and why, when it fails or takes longer than the timeout.
    public static async Task<(string body, string error)> Post(string endpoint, JObject request, int timeoutSeconds)
    {
        using var client = new WebClient { Encoding = Encoding.UTF8 };
        client.Headers[HttpRequestHeader.ContentType] = "application/json";
        var url = endpoint.TrimEnd('/') + "/api/chat";
        var post = client.UploadStringTaskAsync(url, request.ToString(Formatting.None));
        if (await Task.WhenAny(post, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))) != post)
        {
            client.CancelAsync();
            _ = post.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); // seen, so it isn't unobserved
            return (null, $"no reply from {url} in {timeoutSeconds} s");
        }
        try
        {
            return (await post, null);
        }
        catch (Exception e)
        {
            return (null, $"{url}: {e.GetBaseException().Message}");
        }
    }
}
