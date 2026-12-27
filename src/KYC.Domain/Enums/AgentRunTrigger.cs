namespace KYC.Domain.Enums;

/// <summary>Evento que originou uma execução de agentes.</summary>
public enum AgentRunTrigger
{
    CaseStarted = 0,
    Rescreen = 1,
    PeriodicReview = 2
}