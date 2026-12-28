namespace KYC.Application.Interfaces;

/// <summary>
/// Raciocínio LLM genérico para os agentes do grafo agentic, via o harness CodeForge
/// (endpoint OpenAI-compatible <c>LLM:BaseUrl</c>). Substitui o gateway ContextMemory.
/// </summary>
public interface IKycAgentReasoner
{
    /// <summary>Chat completion (system+user). Devolve o conteúdo do assistente (vazio se indisponível).</summary>
    Task<string> ReasonAsync(string systemPrompt, string userPrompt, CancellationToken ct = default);

    /// <summary>Sonda <c>{LLM:BaseUrl}/models</c> — gate de disponibilidade (false → tasks escalam para revisão humana).</summary>
    Task<bool> IsAvailableAsync(CancellationToken ct = default);
}