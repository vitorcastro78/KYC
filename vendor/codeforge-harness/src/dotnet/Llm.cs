using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public static class Llm
{
    private static readonly HttpClient Http = new() { Timeout = LlmTimeout() };

    private static TimeSpan LlmTimeout()
    {
        var raw = Environment.GetEnvironmentVariable("CODEFORGE_LLM_TIMEOUT_SEC");
        if (double.TryParse(raw, out var seconds) && seconds > 0) return TimeSpan.FromSeconds(seconds);
        return TimeSpan.FromSeconds(600);
    }

    public static async Task<JsonObject> ChatComplete(
        string baseUrl,
        string model,
        JsonArray messages,
        JsonArray? tools,
        string apiKey,
        string provider,
        CancellationToken cancel)
    {
        var kind = (provider ?? "openai").ToLowerInvariant();
        if (kind == "anthropic" && (baseUrl ?? "").Contains("anthropic.com", StringComparison.OrdinalIgnoreCase))
        {
            return await Anthropic(model, messages, tools, apiKey, cancel);
        }
        var url = baseUrl.TrimEnd('/') + "/chat/completions";
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages.DeepClone(),
            ["stream"] = false,
        };
        if (tools != null) payload["tools"] = tools.DeepClone();
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        if (!string.IsNullOrEmpty(apiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var resp = await Http.SendAsync(req, cancel);
        var raw = await resp.Content.ReadAsStringAsync(cancel);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"LLM HTTP {(int)resp.StatusCode}: {raw[..Math.Min(500, raw.Length)]}");
        var data = JsonNode.Parse(raw) as JsonObject ?? new JsonObject();
        var choice = (data["choices"] as JsonArray)?[0] as JsonObject ?? new JsonObject();
        var message = choice["message"] as JsonObject ?? new JsonObject();
        return new JsonObject
        {
            ["content"] = message["content"]?.GetValue<string>() ?? "",
            ["tool_calls"] = message["tool_calls"]?.DeepClone() ?? new JsonArray(),
            ["finish_reason"] = choice["finish_reason"]?.GetValue<string>() ?? "stop",
        };
    }

    public static List<(string Id, string Name, JsonObject Args)> ParseToolCalls(JsonObject message)
    {
        var calls = new List<(string, string, JsonObject)>();
        if (message["tool_calls"] is JsonArray arr)
        {
            foreach (var node in arr)
            {
                if (node is not JsonObject raw) continue;
                var fn = raw["function"] as JsonObject ?? raw;
                var argsNode = fn["arguments"];
                JsonObject args;
                if (argsNode is JsonObject obj) args = obj;
                else
                {
                    var text = argsNode?.GetValue<string>() ?? "{}";
                    args = JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject ?? new JsonObject();
                }
                calls.Add((raw["id"]?.GetValue<string>() ?? "", fn["name"]?.GetValue<string>() ?? "", args));
            }
        }
        if (calls.Count > 0) return calls;
        var content = message["content"]?.GetValue<string>()?.Trim() ?? "";
        if (content.StartsWith('{') && content.Contains("\"name\""))
        {
            try
            {
                var obj = JsonNode.Parse(content) as JsonObject;
                if (obj?["name"] != null)
                {
                    calls.Add(("prose", obj["name"]!.GetValue<string>(), obj["arguments"] as JsonObject ?? new JsonObject()));
                }
            }
            catch { /* not a tool call */ }
        }
        return calls;
    }

    private static async Task<JsonObject> Anthropic(string model, JsonArray messages, JsonArray? tools, string apiKey, CancellationToken cancel)
    {
        var converted = new JsonArray();
        var system = "";
        foreach (var node in messages)
        {
            if (node is not JsonObject msg) continue;
            if (msg["role"]?.GetValue<string>() == "system")
            {
                system += msg["content"]?.GetValue<string>() ?? "";
                continue;
            }
            converted.Add(new JsonObject { ["role"] = msg["role"]?.DeepClone(), ["content"] = msg["content"]?.DeepClone() ?? "" });
        }
        var body = new JsonObject { ["model"] = model, ["max_tokens"] = 4096, ["messages"] = converted };
        if (!string.IsNullOrEmpty(system)) body["system"] = system;
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await Http.SendAsync(req, cancel);
        var raw = await resp.Content.ReadAsStringAsync(cancel);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"LLM HTTP {(int)resp.StatusCode}: {raw}");
        var data = JsonNode.Parse(raw) as JsonObject ?? new JsonObject();
        var content = "";
        var toolCalls = new JsonArray();
        foreach (var block in data["content"] as JsonArray ?? [])
        {
            if (block is not JsonObject obj) continue;
            if (obj["type"]?.GetValue<string>() == "text") content += obj["text"]?.GetValue<string>() ?? "";
            if (obj["type"]?.GetValue<string>() == "tool_use")
            {
                toolCalls.Add(new JsonObject
                {
                    ["id"] = obj["id"]?.DeepClone(),
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = obj["name"]?.DeepClone(),
                        ["arguments"] = (obj["input"] ?? new JsonObject()).ToJsonString(),
                    },
                });
            }
        }
        return new JsonObject { ["content"] = content, ["tool_calls"] = toolCalls, ["finish_reason"] = data["stop_reason"]?.GetValue<string>() ?? "stop" };
    }
}
