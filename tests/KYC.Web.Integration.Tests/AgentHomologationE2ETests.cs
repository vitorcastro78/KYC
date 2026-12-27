using KYC.Application.Interfaces;
using KYC.Application.Services;
using KYC.Domain.Entities;
using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;
using KYC.Infrastructure.Persistence;
using KYC.Web.Integration.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KYC.Web.Integration.Tests;

/// <summary>
/// Item 5 do plano (evidência E2E gated): agente master end-to-end contra PostgreSQL real —
/// run, tasks, dependências e auditoria de agente persistidos. Salta sem KYC_DB_CONNECTION.
/// </summary>
public class AgentHomologationE2ETests
{
    [PostgresFact]
    public async Task Agent_run_persists_tasks_and_agent_audit()
    {
        await using var db = await PostgresDbContextFactory.CreateAsync();
        var cases = new KycCaseRepository(db);
        var orchestration = new AgentOrchestrationRepository(db);

        var kyc = KycCase.Start($"9{Guid.NewGuid():N}"[..9], "PG Agent Co", "pg-test", CreditAmount.Eur(5000));
        await cases.AddAsync(kyc, CancellationToken.None);

        var executor = new FakeExecutor();
        var master = new AgentMaster(orchestration, cases, executor, NullLogger<AgentMaster>.Instance);

        var run = await master.CreateRunAsync(kyc.Id, AgentRunTrigger.CaseStarted, CancellationToken.None);
        var result = await master.ExecuteRunAsync(run.Id, CancellationToken.None);

        Assert.Equal(AgentRunStatus.Completed, result.Status);

        await using var verify = PostgresDbContextFactory.Create();
        Assert.Equal(8, await verify.AgentTasks.CountAsync(t => t.AgentRunId == run.Id));
        var audits = await verify.AuditEntries
            .Where(a => a.KycCaseId == kyc.Id && a.ActorType == "Agent")
            .ToListAsync();
        Assert.Contains(audits, a => a.Action == "AgentRunStarted");
        Assert.Contains(audits, a => a.Action == "AgentRunCompleted");
    }

    private sealed class FakeExecutor : IAgentTaskExecutor
    {
        public Task<AgentTaskOutcome> ExecuteAsync(AgentTask task, CancellationToken ct = default) =>
            Task.FromResult(AgentTaskOutcome.Ok());
    }
}