using KYC.Application.Interfaces;
using KYC.Application.Models;
using Microsoft.Extensions.Configuration;

namespace KYC.Infrastructure.LLM;

/// <summary>
/// Catálogo de modelos LLM. Sem ContextMemory: devolve o modelo configurado em <c>LLM:Model</c>
/// (o harness CodeForge fala diretamente com esse modelo em <c>LLM:BaseUrl</c>).
/// </summary>
public sealed class LlmModelCatalog(
    IConfiguration configuration,
    ILogger<LlmModelCatalog> log) : ILlmModelCatalog
{
    public Task<LlmModelsListResult> ListAsync(CancellationToken cancellationToken = default)
    {
        var configured = LlmOptions.GetModel(configuration);
        var result = new LlmModelsListResult { Provider = "codeforge-harness" };
        result.Data.Add(new LlmModelInfo { Id = configured, OwnedBy = "active" });
        return Task.FromResult(result);
    }
}