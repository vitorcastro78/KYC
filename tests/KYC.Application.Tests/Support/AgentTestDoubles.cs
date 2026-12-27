using KYC.Application.Interfaces;
using KYC.Application.Services;
using KYC.Domain.Entities;
using KYC.Domain.Enums;

namespace KYC.Application.Tests.Support;

/// <summary>
/// Fake in-memory do repositório de orquestração de agente, com a mesma semântica do repositório
/// real (<c>AgentOrchestrationRepository</c>): run ativo = mesmo caso+trigger em estado
/// Pending/Running/WaitingHuman (mais recente primeiro); recuperáveis = Pending/Running.
/// Partilhado pelos testes de agente para evitar drift de semântica entre ficheiros (G12/C3).
/// </summary>
public sealed class InMemoryAgentOrchestrationRepository : IAgentOrchestrationRepository
{
    public List<AgentRun> Runs { get; } = new();

    public Task<AgentRun?> GetRunByIdAsync(Guid runId, CancellationToken ct = default) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.Id == runId));

    public Task<AgentRun?> GetRunWithTasksAsync(Guid runId, CancellationToken ct = default) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.Id == runId));

    /// <summary>Simula a colisão do índice único filtrado (AM-07) no insert de um novo run ativo.</summary>
    public bool SimulateUniqueViolation { get; set; }

    /// <summary>Simula a corrida AM-07: a primeira verificação de run ativo não vê o run concorrente.</summary>
    public bool HideActiveRunOnFirstCheck { get; set; }

    private int _activeRunCheckCount;

    public Task<AgentRun?> GetActiveRunByCaseAsync(Guid caseId, AgentRunTrigger trigger, CancellationToken ct = default)
    {
        _activeRunCheckCount++;
        if (HideActiveRunOnFirstCheck && _activeRunCheckCount == 1)
            return Task.FromResult<AgentRun?>(null);
        return Task.FromResult(Runs
            .Where(r => r.KycCaseId == caseId && r.Trigger == trigger
                        && (r.Status == AgentRunStatus.Pending
                            || r.Status == AgentRunStatus.Running
                            || r.Status == AgentRunStatus.WaitingHuman))
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefault());
    }

    public Task AddRunAsync(AgentRun run, CancellationToken ct = default)
    {
        if (SimulateUniqueViolation)
            throw new ActiveRunConflictException(run.KycCaseId, run.Trigger);
        if (Runs.Any(r => r.KycCaseId == run.KycCaseId && r.Trigger == run.Trigger
                          && (r.Status == AgentRunStatus.Pending || r.Status == AgentRunStatus.Running
                              || r.Status == AgentRunStatus.WaitingHuman)))
            throw new ActiveRunConflictException(run.KycCaseId, run.Trigger);
        Runs.Add(run);
        return Task.CompletedTask;
    }

    public Task UpdateRunAsync(AgentRun run, CancellationToken ct = default) => Task.CompletedTask;

    public Task<IReadOnlyList<AgentRun>> GetRecoverableRunsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AgentRun>>(
            Runs.Where(r => r.Status == AgentRunStatus.Pending || r.Status == AgentRunStatus.Running)
                .OrderBy(r => r.CreatedAt)
                .ToList());
}

/// <summary>
/// Fake de executor de task de agente, configurável por handler; regista os tipos de task executados.
/// Por defeito conclui com sucesso (sem fallback).
/// </summary>
public sealed class FakeAgentTaskExecutor : IAgentTaskExecutor
{
    public Func<AgentTask, AgentTaskOutcome> Handler { get; set; } = _ => AgentTaskOutcome.Ok();
    public List<AgentType> Executed { get; } = new();

    public Task<AgentTaskOutcome> ExecuteAsync(AgentTask task, CancellationToken ct = default)
    {
        Executed.Add(task.AgentType);
        return Task.FromResult(Handler(task));
    }
}