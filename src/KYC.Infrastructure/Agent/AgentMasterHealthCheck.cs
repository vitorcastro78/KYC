using KYC.Domain.Enums;
using KYC.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace KYC.Infrastructure.Agent;

/// <summary>
/// Health check do agente master (OPS-01): confirma que a orquestração está acessível e assinala
/// como <see cref="HealthStatus.Degraded"/> quando há tasks escaladas para revisão humana.
/// </summary>
public sealed class AgentMasterHealthCheck(KycDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var activeRuns = await db.AgentRuns.AsNoTracking()
                .CountAsync(r => r.Status == AgentRunStatus.Pending || r.Status == AgentRunStatus.Running, cancellationToken);

            var escalatedTasks = await db.AgentTasks.AsNoTracking()
                .CountAsync(t => t.Status == AgentTaskStatus.Escalated, cancellationToken);

            if (escalatedTasks > 0)
                return HealthCheckResult.Degraded(
                    $"Agente master com {escalatedTasks} task(s) escalada(s) para revisão humana; {activeRuns} run(s) activo(s).");

            return HealthCheckResult.Healthy(
                $"Agente master operacional; {activeRuns} run(s) activo(s).");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Agente master indisponível (falha na orquestração).", ex);
        }
    }
}