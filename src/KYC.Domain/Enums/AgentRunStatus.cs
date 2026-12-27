namespace KYC.Domain.Enums;

/// <summary>Estado de uma execução do agente master.</summary>
public enum AgentRunStatus
{
    Pending = 0,
    Running = 1,
    WaitingHuman = 2,
    Completed = 3,
    CompletedWithFallback = 4,
    Failed = 5,
    Cancelled = 6
}