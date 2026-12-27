namespace KYC.Application.Dtos;

/// <summary>Métricas operacionais do agente master (retries/fallback/escalação) — OPS-01.</summary>
public record AgentMetricsDto(
    int TotalRuns,
    int RunsCompleted,
    int RunsCompletedWithFallback,
    int RunsFailed,
    int RunsWaitingHuman,
    int RunsActive,
    int TotalTasks,
    int TasksSucceeded,
    int TasksRetried,
    int TasksEscalated,
    int TasksFallbackUsed,
    decimal FallbackRatePct,
    decimal EscalationRatePct,
    DateTime GeneratedAtUtc);