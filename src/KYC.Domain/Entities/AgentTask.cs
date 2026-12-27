using KYC.Domain.Enums;

namespace KYC.Domain.Entities;

/// <summary>
/// Task unitária atribuída a um agente especializado dentro de um <see cref="AgentRun"/>.
/// Tem estado, dependências de outras tasks, contagem de tentativas (retries) e registo de fallback.
/// </summary>
public class AgentTask
{
    public Guid Id { get; private set; }
    public Guid AgentRunId { get; private set; }
    public Guid KycCaseId { get; private set; }
    public AgentType AgentType { get; private set; }
    public Guid? PartyId { get; private set; }
    public AgentTaskStatus Status { get; private set; }

    /// <summary>Ids das tasks que precisam terminar (Succeeded) antes desta poder executar.</summary>
    public List<Guid> DependsOn { get; private set; } = new();

    public string? InputHash { get; private set; }
    public string? OutputReference { get; private set; }
    public int Attempt { get; private set; }
    public int MaxAttempts { get; private set; } = 3;
    public string? Error { get; private set; }
    public bool FallbackUsed { get; private set; }
    public string? FallbackReason { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }

    private AgentTask()
    {
    }

    public static AgentTask Create(
        Guid agentRunId,
        Guid kycCaseId,
        AgentType agentType,
        Guid? partyId = null,
        string? inputHash = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            AgentRunId = agentRunId,
            KycCaseId = kycCaseId,
            AgentType = agentType,
            PartyId = partyId,
            InputHash = inputHash,
            Status = AgentTaskStatus.Pending
        };

    public void SetDependencies(IReadOnlyList<Guid> dependsOn) => DependsOn = dependsOn.ToList();

    public void Start()
    {
        EnsureStatus(AgentTaskStatus.Pending);
        Status = AgentTaskStatus.Running;
        StartedAt = DateTime.UtcNow;
    }

    public void Succeed(string? outputReference = null)
    {
        EnsureStatus(AgentTaskStatus.Running);
        Status = AgentTaskStatus.Succeeded;
        OutputReference = outputReference;
        CompletedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Regista falha. Se <paramref name="retryable"/> e ainda há tentativas, a task volta a <see cref="AgentTaskStatus.Pending"/>
    /// para retry; ao esgotar <see cref="MaxAttempts"/> passa a <see cref="AgentTaskStatus.Escalated"/> (revisão humana).
    /// </summary>
    public void Fail(string error, bool retryable = true)
    {
        EnsureStatus(AgentTaskStatus.Running);
        Attempt++;
        Error = error;
        if (!retryable)
        {
            Status = AgentTaskStatus.Failed;
            CompletedAt = DateTime.UtcNow;
        }
        else if (Attempt >= MaxAttempts)
        {
            Status = AgentTaskStatus.Escalated;
            CompletedAt = DateTime.UtcNow;
        }
        else
        {
            Status = AgentTaskStatus.Pending;
            CompletedAt = null;
        }
    }

    public void MarkFallbackUsed(string? reason)
    {
        FallbackUsed = true;
        FallbackReason = reason;
    }

    public void Skip()
    {
        Status = AgentTaskStatus.Skipped;
        CompletedAt = DateTime.UtcNow;
    }

    /// <summary>Recovery: uma task que ficou <see cref="AgentTaskStatus.Running"/> após uma interrupção volta a Pending.</summary>
    public void ResetToPendingForRecovery()
    {
        if (Status == AgentTaskStatus.Running)
        {
            Status = AgentTaskStatus.Pending;
            StartedAt = null;
        }
    }

    private void EnsureStatus(AgentTaskStatus expected)
    {
        if (Status != expected)
            throw new InvalidOperationException($"AgentTask {AgentType} está em {Status}; esperado {expected}.");
    }
}