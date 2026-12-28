using System.Text.Json.Serialization;

namespace KYC.Application.Models;

/// <summary>Resultado do catálogo de modelos LLM (harness CodeForge).</summary>
public sealed class LlmModelsListResult
{
    [JsonPropertyName("object")]
    public string Object { get; init; } = "list";

    [JsonPropertyName("data")]
    public List<LlmModelInfo> Data { get; init; } = [];

    public string? ActiveModelId =>
        Data.FirstOrDefault(m => m.IsActive)?.Id
        ?? Data.FirstOrDefault()?.Id;

    public string Provider { get; set; } = "codeforge-harness";
}

public sealed class LlmModelInfo
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("object")]
    public string Object { get; init; } = "model";

    [JsonPropertyName("created")]
    public long Created { get; init; }

    [JsonPropertyName("owned_by")]
    public string OwnedBy { get; init; } = string.Empty;

    public bool IsActive =>
        string.Equals(OwnedBy, "active", StringComparison.OrdinalIgnoreCase);
}