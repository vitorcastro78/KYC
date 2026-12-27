using KYC.Domain.Enums;

namespace KYC.Domain.Entities;

/// <summary>
/// Execução do agente master para um caso: cria o grafo de tasks, coordena o estado,
/// aplica retries/fallback e finaliza em concluído, concluído com fallback, falhança ou revisão humana.
/// </summary>
public class AgentRun
{
    public Guid Id { get; private set; }
    public Guid KycCaseId { get; private set; }
    public AgentRunTrigger Trigger { get; private set; }
    public AgentRunStatus Status { get; private set; }
    public string? PolicyVersion { get; private set; }
    public string? ScoringConfigVersion { get; private set; }
    public string? ModelName { get; private set; }
    public string? PromptHash { get; private set; }
    public bool FallbackUsed { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }

    private readonly List<AgentTask> tasks = new();

    /// <summary>Grafo de tasks por ordem de criação (indexável).</summary>
    public IReadOnlyList<AgentTask> Tasks => tasks;

    private AgentRun()
    {
    }

    public static AgentRun Create(Guid kycCaseId, AgentRunTrigger trigger) =>
        new()
        {
            Id = Guid.NewGuid(),
            KycCaseId = kycCaseId,
            Trigger = trigger,
            Status = AgentRunStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

    public AgentTask AddTask(
        AgentType agentType,
        IReadOnlyList<Guid> dependsOn,
        Guid? partyId = null,
        string? inputHash = null)
    {
        var task = AgentTask.Create(Id, KycCaseId, agentType, partyId, inputHash);
        task.SetDependencies(dependsOn);
        tasks.Add(task);
        return task;
    }

    public void Start()
    {
        EnsureStatus(AgentRunStatus.Pending);
        Status = AgentRunStatus.Running;
        StartedAt = DateTime.UtcNow;
    }

    public void MarkFallbackUsed() => FallbackUsed = true;

    /// <summary>
    /// Regista metadados de modelo/versão/prompt para explainability (RGPD Art. 22) e AM-08.
    /// Só sobrescreve quando o valor é fornecido (preserva informação já registada).
    /// </summary>
    public void RecordModelInfo(string? modelName, string? promptHash, string? policyVersion, string? scoringConfigVersion)
    {
        if (!string.IsNullOrWhiteSpace(modelName)) ModelName = modelName;
        if (!string.IsNullOrWhiteSpace(promptHash)) PromptHash = promptHash;
        if (!string.IsNullOrWhiteSpace(policyVersion)) PolicyVersion = policyVersion;
        if (!string.IsNullOrWhiteSpace(scoringConfigVersion)) ScoringConfigVersion = scoringConfigVersion;
    }

    public void Finalize(AgentRunStatus finalStatus)
    {
        Status = finalStatus;
        CompletedAt = DateTime.UtcNow;
    }

    /// <summary>Tasks Pending cujas dependências estão todas Succeeded.</summary>
    public IReadOnlyList<AgentTask> GetReadyTasks()
    {
        var succeeded = Tasks
            .Where(t => t.Status == AgentTaskStatus.Succeeded)
            .Select(t => t.Id)
            .ToHashSet();
        return Tasks
            .Where(t => t.Status == AgentTaskStatus.Pending
                        && t.DependsOn.All(d => succeeded.Contains(d)))
            .ToList();
    }

    /// <summary>Recovery: tasks que ficaram Running após uma interrupção voltam a Pending.</summary>
    public void ResetRunningTasksForRecovery()
    {
        foreach (var task in Tasks.Where(t => t.Status == AgentTaskStatus.Running))
            task.ResetToPendingForRecovery();
    }

    private void EnsureStatus(AgentRunStatus expected)
    {
        if (Status != expected)
            throw new InvalidOperationException($"AgentRun está em {Status}; esperado {expected}.");
    }
}