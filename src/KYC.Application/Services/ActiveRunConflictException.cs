using KYC.Domain.Enums;

namespace KYC.Application.Services;

/// <summary>
/// Lançada quando a criação de um run ativo colide com um run já existente para o mesmo
/// caso+trigger (AM-07). Ocorre em corrida: duas criações concorrentes passam a verificação de
/// idempotência e o índice único filtrado da <c>agent_runs</c> rejeita a segunda. O chamador deve
/// recuperar o run ativo existente em vez de tratar como erro definitivo.
/// </summary>
public sealed class ActiveRunConflictException : Exception
{
    public Guid KycCaseId { get; }
    public AgentRunTrigger Trigger { get; }

    public ActiveRunConflictException(Guid kycCaseId, AgentRunTrigger trigger)
        : base($"Já existe um run ativo para o caso {kycCaseId} (trigger {trigger}).")
    {
        KycCaseId = kycCaseId;
        Trigger = trigger;
    }
}