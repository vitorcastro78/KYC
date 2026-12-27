namespace KYC.Domain.Enums;

/// <summary>Estado de uma task atribuída a um agente especializado.</summary>
public enum AgentTaskStatus
{
    Pending = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Escalated = 4,
    Skipped = 5
}