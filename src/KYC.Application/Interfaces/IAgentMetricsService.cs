using KYC.Application.Dtos;

namespace KYC.Application.Interfaces;

/// <summary>Métricas do agente master (retries/fallback/escalação) — OPS-01.</summary>
public interface IAgentMetricsService
{
    Task<AgentMetricsDto> GetMetricsAsync(CancellationToken ct = default);
}