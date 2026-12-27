using KYC.Application.Dtos;
using KYC.Application.Interfaces;
using KYC.Domain.Enums;
using KYC.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KYC.Infrastructure.Agent;

/// <summary>
/// Métricas operacionais do agente master (OPS-01): retries, fallback e escalação.
/// </summary>
public sealed class AgentMetricsService(KycDbContext db) : IAgentMetricsService
{
    public async Task<AgentMetricsDto> GetMetricsAsync(CancellationToken ct = default)
    {
        var runs = await db.AgentRuns.AsNoTracking().ToListAsync(ct);
        var tasks = await db.AgentTasks.AsNoTracking().ToListAsync(ct);

        var completed = runs.Count(r => r.Status == AgentRunStatus.Completed);
        var completedWithFallback = runs.Count(r => r.Status == AgentRunStatus.CompletedWithFallback);
        var failed = runs.Count(r => r.Status == AgentRunStatus.Failed);
        var waitingHuman = runs.Count(r => r.Status == AgentRunStatus.WaitingHuman);
        var active = runs.Count(r => r.Status is AgentRunStatus.Pending or AgentRunStatus.Running);

        var tasksSucceeded = tasks.Count(t => t.Status == AgentTaskStatus.Succeeded);
        var tasksRetried = tasks.Count(t => t.Attempt > 1);
        var tasksEscalated = tasks.Count(t => t.Status == AgentTaskStatus.Escalated);
        var tasksFallbackUsed = tasks.Count(t => t.FallbackUsed);

        var fallbackRate = runs.Count == 0 ? 0m : Math.Round((decimal)completedWithFallback / runs.Count * 100, 2);
        var escalationRate = tasks.Count == 0 ? 0m : Math.Round((decimal)tasksEscalated / tasks.Count * 100, 2);

        return new AgentMetricsDto(
            runs.Count,
            completed,
            completedWithFallback,
            failed,
            waitingHuman,
            active,
            tasks.Count,
            tasksSucceeded,
            tasksRetried,
            tasksEscalated,
            tasksFallbackUsed,
            fallbackRate,
            escalationRate,
            DateTime.UtcNow);
    }
}