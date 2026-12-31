using KYC.Domain.Entities;

namespace KYC.Application.Interfaces;

/// <summary>Resultado da execução de uma task por um agente especializado.</summary>
/// <param name="Success">Se a task concluiu com sucesso.</param>
/// <param name="OutputReference">Referência do output (ex.: id do relatório, contagem de sinais).</param>
/// <param name="Error">Mensagem de erro quando <see cref="Success"/> é false.</param>
/// <param name="Retryable">Se a falha pode ser repetida (retries) ou é definitiva.</param>
/// <param name="FallbackUsed">Se o agente usou o fallback determinístico.</param>
/// <param name="FallbackReason">Motivo do fallback (ex.: Ollama indisponível).</param>
/// <param name="ModelName">Modelo usado (explainability Art. 22 / AM-08), quando aplicável.</param>
/// <param name="PromptHash">Hash do prompt (AM-08), quando aplicável.</param>
/// <param name="PolicyVersion">Versão da PAC aplicada, quando aplicável.</param>
/// <param name="ScoringConfigVersion">Versão da configuração de scoring, quando aplicável.</param>
/// <param name="AnalysisSummary">Resumo factual da análise gravada (audit AM-08 / explainability).</param>
public sealed record AgentTaskOutcome(
    bool Success,
    string? OutputReference = null,
    string? Error = null,
    bool Retryable = true,
    bool FallbackUsed = false,
    string? FallbackReason = null,
    string? ModelName = null,
    string? PromptHash = null,
    string? PolicyVersion = null,
    string? ScoringConfigVersion = null,
    string? AnalysisSummary = null)
{
    public static AgentTaskOutcome Ok(
        string? outputReference = null,
        bool fallbackUsed = false,
        string? fallbackReason = null,
        string? analysisSummary = null) =>
        new(true, outputReference, null, true, fallbackUsed, fallbackReason,
            AnalysisSummary: analysisSummary);

    public static AgentTaskOutcome Fail(string error, bool retryable = true) =>
        new(false, null, error, retryable);
}

/// <summary>
/// Executa uma task de um agente especializado. O agente master chama este executor por task;
/// a implementação concreta delega nos serviços de domínio/application (fase 2).
///
/// <para>SEC-01: um executor NÃO pode invocar operações de decisão (aprovação, rejeição, SAR,
/// override ou congelamento de ativos) nem agir como usuário humano. Executa apenas trabalho de
/// triagem/análise e devolve um <see cref="AgentTaskOutcome"/>; a decisão fica nos handlers humanos.</para>
/// </summary>
public interface IAgentTaskExecutor
{
    Task<AgentTaskOutcome> ExecuteAsync(AgentTask task, CancellationToken ct = default);
}