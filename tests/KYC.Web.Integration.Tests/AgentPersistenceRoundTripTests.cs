using KYC.Domain.Entities;
using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;
using KYC.Infrastructure.Persistence;
using KYC.Web.Integration.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace KYC.Web.Integration.Tests;

/// <summary>
/// Round-trip de persistência do agente master contra PostgreSQL real (gated por KYC_DB_CONNECTION).
/// Verifica o mapeamento List&lt;Guid&gt; → uuid[] de <see cref="AgentTask.DependsOn"/> (G10/G11) e a
/// recuperação do run com tasks (G11). Salta sem KYC_DB_CONNECTION.
/// </summary>
public class AgentPersistenceRoundTripTests
{
    [PostgresFact]
    public async Task AgentTask_DependsOn_round_trips_as_uuid_array()
    {
        await using var db = await PostgresDbContextFactory.CreateAsync();
        var cases = new KycCaseRepository(db);

        var kyc = KycCase.Start($"9{Guid.NewGuid():N}"[..9], "PG DependsOn Co", "pg-test", CreditAmount.Eur(5000));
        await cases.AddAsync(kyc, CancellationToken.None);

        var run = AgentRun.Create(kyc.Id, AgentRunTrigger.CaseStarted);
        var intake = run.AddTask(AgentType.Intake, Array.Empty<Guid>());
        var entity = run.AddTask(AgentType.EntityResolution, new[] { intake.Id });
        var risk = run.AddTask(AgentType.RiskCompliance, new[] { intake.Id, entity.Id });

        db.AgentRuns.Add(run);
        await db.SaveChangesAsync();

        await using var verify = PostgresDbContextFactory.Create();
        var loaded = await verify.AgentRuns
            .Include(r => r.Tasks)
            .FirstAsync(r => r.Id == run.Id);

        var loadedRisk = loaded.Tasks.Single(t => t.AgentType == AgentType.RiskCompliance);
        Assert.Equal(2, loadedRisk.DependsOn.Count);
        Assert.Contains(intake.Id, loadedRisk.DependsOn);
        Assert.Contains(entity.Id, loadedRisk.DependsOn);

        var loadedEntity = loaded.Tasks.Single(t => t.AgentType == AgentType.EntityResolution);
        Assert.Single(loadedEntity.DependsOn);
        Assert.Contains(intake.Id, loadedEntity.DependsOn);

        var loadedIntake = loaded.Tasks.Single(t => t.AgentType == AgentType.Intake);
        Assert.Empty(loadedIntake.DependsOn);
    }

    [PostgresFact]
    public async Task Agent_run_status_and_metadata_round_trip()
    {
        await using var db = await PostgresDbContextFactory.CreateAsync();
        var cases = new KycCaseRepository(db);

        var kyc = KycCase.Start($"9{Guid.NewGuid():N}"[..9], "PG Metadata Co", "pg-test", CreditAmount.Eur(5000));
        await cases.AddAsync(kyc, CancellationToken.None);

        var run = AgentRun.Create(kyc.Id, AgentRunTrigger.CaseStarted);
        run.RecordModelInfo("gpt-4o-mini", "prompt-hash-abc", "PAC-2026.1", "scoring-3");
        run.MarkFallbackUsed();
        run.Start();
        db.AgentRuns.Add(run);
        await db.SaveChangesAsync();

        await using var verify = PostgresDbContextFactory.Create();
        var loaded = await verify.AgentRuns.FirstAsync(r => r.Id == run.Id);

        Assert.Equal(AgentRunStatus.Running, loaded.Status);
        Assert.Equal("gpt-4o-mini", loaded.ModelName);
        Assert.Equal("prompt-hash-abc", loaded.PromptHash);
        Assert.Equal("PAC-2026.1", loaded.PolicyVersion);
        Assert.Equal("scoring-3", loaded.ScoringConfigVersion);
        Assert.True(loaded.FallbackUsed);
        Assert.NotNull(loaded.StartedAt);
    }
}