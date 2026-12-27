using KYC.Application.Interfaces;
using KYC.Application.Services;
using KYC.Domain.Entities;
using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using KYC.Application.Tests.Support;

namespace KYC.Application.Tests;

/// <summary>
/// Fallback determinístico: explícito (FallbackUsed/motivo na task), auditado (AgentFallbackUsed),
/// não oculta falhas definitivas e não contorna a revisão humana.
/// </summary>
public class AgentFallbackTests
{
    [Fact]
    public async Task Fallback_is_recorded_on_task_with_reason()
    {
        var (master, _, executor, _, caseId) = CreateMaster();
        executor.Handler = task => task.AgentType == AgentType.Report
            ? AgentTaskOutcome.Ok(fallbackUsed: true, fallbackReason: "Ollama indisponível")
            : AgentTaskOutcome.Ok();

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        await master.ExecuteRunAsync(run.Id);

        var report = run.Tasks.Single(t => t.AgentType == AgentType.Report);
        Assert.True(report.FallbackUsed);
        Assert.Equal("Ollama indisponível", report.FallbackReason);
    }

    [Fact]
    public async Task Fallback_finalizes_run_as_completed_with_fallback_and_audits()
    {
        var (master, _, executor, kyc, caseId) = CreateMaster();
        executor.Handler = _ => AgentTaskOutcome.Ok(fallbackUsed: true, fallbackReason: "LLM indisponível");

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        var result = await master.ExecuteRunAsync(run.Id);

        Assert.Equal(AgentRunStatus.CompletedWithFallback, result.Status);
        Assert.True(result.FallbackUsed);
        Assert.Contains(kyc.AuditTrail, a => a.Action == "AgentFallbackUsed");
    }

    [Fact]
    public async Task Non_retryable_failure_is_explicit_and_never_completes_as_success()
    {
        var (master, _, executor, kyc, caseId) = CreateMaster();
        executor.Handler = task => task.AgentType == AgentType.Intake
            ? AgentTaskOutcome.Fail("violação de política", retryable: false)
            : AgentTaskOutcome.Ok();

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        var result = await master.ExecuteRunAsync(run.Id);

        Assert.Equal(AgentRunStatus.Failed, result.Status);
        var intake = run.Tasks.Single(t => t.AgentType == AgentType.Intake);
        Assert.Equal(AgentTaskStatus.Failed, intake.Status);
        Assert.Equal(1, intake.Attempt);
        Assert.DoesNotContain(kyc.AuditTrail, a => a.Action == "AgentRunCompleted" && a.Details!.Contains("Completed)"));
    }

    [Fact]
    public async Task Fallback_does_not_bypass_human_review()
    {
        var (master, _, executor, _, caseId) = CreateMaster();
        executor.Handler = task => task.AgentType == AgentType.Report
            ? AgentTaskOutcome.Ok(fallbackUsed: true, fallbackReason: "template determinístico")
            : AgentTaskOutcome.Ok();

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        await master.ExecuteRunAsync(run.Id);

        Assert.Contains(executor.Executed, t => t == AgentType.HumanReview);
    }

    [Fact]
    public async Task Disabled_fallback_turns_fallback_outcome_into_explicit_failure()
    {
        var (master, _, executor, kyc, caseId) = CreateMaster(new AgentMasterOptions { FallbackEnabled = false });
        executor.Handler = _ => AgentTaskOutcome.Ok(fallbackUsed: true, fallbackReason: "x");

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        var result = await master.ExecuteRunAsync(run.Id);

        Assert.Equal(AgentRunStatus.Failed, result.Status);
        Assert.DoesNotContain(kyc.AuditTrail, a => a.Action == "AgentFallbackUsed");
        Assert.Contains(kyc.AuditTrail, a => a.Action == "AgentTaskFailed");
    }

    private static (AgentMaster Master, InMemoryAgentOrchestrationRepository Orchestration,
        FakeAgentTaskExecutor Executor, KycCase Case, Guid CaseId) CreateMaster(AgentMasterOptions? options = null)
    {
        var orchestration = new InMemoryAgentOrchestrationRepository();
        var executor = new FakeAgentTaskExecutor();
        var kyc = KycCase.Start("123456789", "Acme Unipessoal", "user-1", CreditAmount.Eur(1000));
        var caseId = kyc.Id;

        var cases = new Mock<IKycCaseRepository>();
        cases.Setup(c => c.GetByIdAsync(caseId, It.IsAny<CancellationToken>())).ReturnsAsync(kyc);
        cases.Setup(c => c.UpdateAsync(It.IsAny<KycCase>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var master = new AgentMaster(
            orchestration, cases.Object, executor, NullLogger<AgentMaster>.Instance, options);
        return (master, orchestration, executor, kyc, caseId);
    }

}