namespace KYC.Domain.Enums;

/// <summary>Agente especializado que executa uma task do grafo.</summary>
public enum AgentType
{
    Intake = 0,
    EntityResolution = 1,
    Screening = 2,
    Documents = 3,
    Identity = 4,
    RiskCompliance = 5,
    Report = 6,
    HumanReview = 7
}