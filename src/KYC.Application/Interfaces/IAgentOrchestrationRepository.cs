using KYC.Domain.Entities;
using KYC.Domain.Enums;

namespace KYC.Application.Interfaces;

/// <summary>Persistência de execuções do agente master (runs e tasks).</summary>
public interface IAgentOrchestrationRepository
{
    Task<AgentRun?> GetRunByIdAsync(Guid runId, CancellationToken ct = default);

    /// <summary>Carrega o run com as tasks (rastreado) para o master coordenar o estado.</summary>
    Task<AgentRun?> GetRunWithTasksAsync(Guid runId, CancellationToken ct = default);

    /// <summary>Run ativo (Pending/Running/WaitingHuman) para o mesmo caso e trigger — idempotência de criação.</summary>
    Task<AgentRun?> GetActiveRunByCaseAsync(Guid caseId, AgentRunTrigger trigger, CancellationToken ct = default);

    Task AddRunAsync(AgentRun run, CancellationToken ct = default);

    Task UpdateRunAsync(AgentRun run, CancellationToken ct = default);

    /// <summary>Runs Pending/Running (recuperáveis após uma interrupção).</summary>
    Task<IReadOnlyList<AgentRun>> GetRecoverableRunsAsync(CancellationToken ct = default);
}