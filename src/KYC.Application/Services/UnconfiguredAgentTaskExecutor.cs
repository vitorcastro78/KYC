using KYC.Application.Interfaces;
using KYC.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace KYC.Application.Services;

/// <summary>
/// Executor default enquanto não há handlers de agente registados (fase 2).
/// Falha de forma explícita e não-retryable para que o run escale para revisão humana,
/// em vez de decidir autonomamente. Nunca simula sucesso.
/// </summary>
public sealed class UnconfiguredAgentTaskExecutor(ILogger<UnconfiguredAgentTaskExecutor> log) : IAgentTaskExecutor
{
    public Task<AgentTaskOutcome> ExecuteAsync(AgentTask task, CancellationToken ct = default)
    {
        log.LogWarning(
            "Nenhum handler de agente registado para {AgentType}; a task {TaskId} escala para revisão humana.",
            task.AgentType, task.Id);
        return Task.FromResult(AgentTaskOutcome.Fail(
            $"Nenhum handler de agente registado para {task.AgentType}.", retryable: false));
    }
}