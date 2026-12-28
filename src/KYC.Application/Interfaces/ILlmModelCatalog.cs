using KYC.Application.Models;

namespace KYC.Application.Interfaces;

/// <summary>Lists configured LLM models (harness CodeForge).</summary>
public interface ILlmModelCatalog
{
    Task<LlmModelsListResult> ListAsync(CancellationToken cancellationToken = default);
}
