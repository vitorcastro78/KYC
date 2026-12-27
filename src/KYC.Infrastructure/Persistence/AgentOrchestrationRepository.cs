using KYC.Application.Interfaces;
using KYC.Application.Services;
using KYC.Domain.Entities;
using KYC.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace KYC.Infrastructure.Persistence;

public class AgentOrchestrationRepository(KycDbContext db) : IAgentOrchestrationRepository
{
    public async Task<AgentRun?> GetRunByIdAsync(Guid runId, CancellationToken ct = default) =>
        await db.AgentRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);

    public async Task<AgentRun?> GetRunWithTasksAsync(Guid runId, CancellationToken ct = default) =>
        await db.AgentRuns
            .Include(r => r.Tasks)
            .FirstOrDefaultAsync(r => r.Id == runId, ct);

    public async Task<AgentRun?> GetActiveRunByCaseAsync(Guid caseId, AgentRunTrigger trigger, CancellationToken ct = default) =>
        await db.AgentRuns
            .Include(r => r.Tasks)
            .Where(r => r.KycCaseId == caseId
                        && r.Trigger == trigger
                        && (r.Status == AgentRunStatus.Pending
                            || r.Status == AgentRunStatus.Running
                            || r.Status == AgentRunStatus.WaitingHuman))
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public async Task AddRunAsync(AgentRun run, CancellationToken ct = default)
    {
        db.AgentRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // AM-07: o índice único filtrado rejeitou a criação (run ativo já existe para caso+trigger).
            throw new ActiveRunConflictException(run.KycCaseId, run.Trigger);
        }
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException pg && pg.SqlState == PostgresErrorCodes.UniqueViolation;

    public async Task UpdateRunAsync(AgentRun run, CancellationToken ct = default)
    {
        var entry = db.Entry(run);
        if (entry.State == EntityState.Detached)
            throw new InvalidOperationException(
                "AgentRun não está rastreado pelo DbContext. Carregue com GetRunWithTasksAsync no mesmo âmbito antes de UpdateAsync.");
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AgentRun>> GetRecoverableRunsAsync(CancellationToken ct = default) =>
        await db.AgentRuns
            .Include(r => r.Tasks)
            .Where(r => r.Status == AgentRunStatus.Pending || r.Status == AgentRunStatus.Running)
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(ct);
}