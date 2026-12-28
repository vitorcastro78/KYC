using System.Text.Json.Nodes;
using Kortexio.CodeForge.Harness;
using Microsoft.Extensions.Configuration;

namespace KYC.Infrastructure.LLM;

/// <summary>
/// Inferência LLM via o harness CodeForge (OpenAI-compatible <c>/chat/completions</c>).
/// Substitui o gateway ContextMemory: fala diretamente com o modelo configurado em <c>LLM:BaseUrl</c>.
/// </summary>
public static class KycHarnessChat
{
    public static string GetBaseUrl(IConfiguration configuration) =>
        configuration["LLM:BaseUrl"] ?? "https://server.kortexio.io/v1";

    public static string GetApiKey(IConfiguration configuration) =>
        configuration["LLM:ApiKey"] ?? string.Empty;

    public static JsonObject TextMessage(string role, string content) =>
        new() { ["role"] = role, ["content"] = content };

    public static JsonObject VisionUserMessage(string text, string base64Image, string mimeType = "image/png")
    {
        var dataUrl = $"data:{mimeType};base64,{base64Image}";
        var content = new JsonArray
        {
            new JsonObject { ["type"] = "text", ["text"] = text },
            new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = dataUrl }
            }
        };
        return new JsonObject { ["role"] = "user", ["content"] = content };
    }

    /// <summary>Chat completion OpenAI-compatível com timeout próprio. Devolve o conteúdo do assistente.</summary>
    public static async Task<string> ChatAsync(
        IConfiguration configuration,
        JsonArray messages,
        int timeoutSeconds,
        CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 3600)));
        var result = await Llm.ChatComplete(
            GetBaseUrl(configuration),
            LlmOptions.GetModel(configuration),
            messages,
            tools: null,
            GetApiKey(configuration),
            provider: "openai",
            cts.Token).ConfigureAwait(false);
        return result["content"]?.GetValue<string>() ?? string.Empty;
    }

    /// <summary>Sonda <c>{LLM:BaseUrl}/models</c> para saber se o modelo está acessível (gate de fallback).</summary>
    public static async Task<bool> IsReachableAsync(IConfiguration configuration, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var url = GetBaseUrl(configuration).TrimEnd('/') + "/models";
            using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}