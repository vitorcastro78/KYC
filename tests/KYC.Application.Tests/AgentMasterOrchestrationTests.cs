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
/// Orquestração do agente master: grafo de tasks, dependências, idempotência,
/// retries/escalação, recovery e fallback auditado (sem tocar em aprovação/SAR).
/// </summary>
public class AgentMasterOrchestrationTests
{
    [Fact]
    public async Task CreateRun_builds_task_graph_with_dependencies()
    {
        var (master, _, _, _, caseId) = CreateMaster();

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);

        Assert.Equal(8, run.Tasks.Count);

        var intake = run.Tasks.Single(t => t.AgentType == AgentType.Intake);
        Assert.Empty(intake.DependsOn);

        var entity = run.Tasks.Single(t => t.AgentType == AgentType.EntityResolution);
        Assert.Contains(intake.Id, entity.DependsOn);

        var risk = run.Tasks.Single(t => t.AgentType == AgentType.RiskCompliance);
        Assert.Equal(3, risk.DependsOn.Count);
        Assert.Contains(run.Tasks.Single(t => t.AgentType == AgentType.Screening).Id, risk.DependsOn);
        Assert.Contains(run.Tasks.Single(t => t.AgentType == AgentType.Documents).Id, risk.DependsOn);
        Assert.Contains(run.Tasks.Single(t => t.AgentType == AgentType.Identity).Id, risk.DependsOn);

        var human = run.Tasks.Single(t => t.AgentType == AgentType.HumanReview);
        Assert.Contains(run.Tasks.Single(t => t.AgentType == AgentType.Report).Id, human.DependsOn);
    }

    [Fact]
    public async Task CreateRun_is_idempotent_for_same_case_and_trigger()
    {
        var (master, orchestration, _, _, caseId) = CreateMaster();

        var run1 = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        var run2 = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);

        Assert.Equal(run1.Id, run2.Id);
        Assert.Single(orchestration.Runs);
    }

    [Fact]
    public async Task Concurrent_create_recovers_existing_run_on_unique_conflict()
    {
        var (master, orchestration, _, _, caseId) = CreateMaster();

        // AM-07: corrida — a verificação inicial do master não vê o run (criado por outra criação
        // concorrente após a verificação), mas o insert colide com o índice único filtrado e a
        // recuperação encontra o run ativo em vez de duplicar ou falhar.
        orchestration.SimulateUniqueViolation = true;
        orchestration.HideActiveRunOnFirstCheck = true;
        var winner = AgentRun.Create(caseId, AgentRunTrigger.CaseStarted);
        orchestration.Runs.Add(winner);

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);

        Assert.Equal(winner.Id, run.Id);
    }

    [Fact]
    public async Task ExecuteRun_respects_dependencies()
    {
        var (master, _, executor, _, caseId) = CreateMaster();
        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);

        await master.ExecuteRunAsync(run.Id);

        Assert.Equal(AgentType.Intake, executor.Executed.First());
        Assert.Equal(AgentType.HumanReview, executor.Executed.Last());

        var riskIndex = executor.Executed.IndexOf(AgentType.RiskCompliance);
        Assert.True(riskIndex > executor.Executed.IndexOf(AgentType.Screening));
        Assert.True(riskIndex > executor.Executed.IndexOf(AgentType.Documents));
        Assert.True(riskIndex > executor.Executed.IndexOf(AgentType.Identity));
    }

    [Fact]
    public async Task ExecuteRun_completes_when_all_tasks_succeed()
    {
        var (master, _, _, kyc, caseId) = CreateMaster();
        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);

        var result = await master.ExecuteRunAsync(run.Id);

        Assert.Equal(AgentRunStatus.Completed, result.Status);
        Assert.All(run.Tasks, t => Assert.Equal(AgentTaskStatus.Succeeded, t.Status));
        Assert.Contains(kyc.AuditTrail, a => a.Action == "AgentRunCompleted");
    }

    [Fact]
    public async Task Failing_task_retries_then_escalates_run_to_waiting_human()
    {
        var (master, _, executor, kyc, caseId) = CreateMaster();
        executor.Handler = task => task.AgentType == AgentType.Intake
            ? AgentTaskOutcome.Fail("falha simulada")
            : AgentTaskOutcome.Ok();

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        var result = await master.ExecuteRunAsync(run.Id);

        Assert.Equal(AgentRunStatus.WaitingHuman, result.Status);
        var intake = run.Tasks.Single(t => t.AgentType == AgentType.Intake);
        Assert.Equal(AgentTaskStatus.Escalated, intake.Status);
        Assert.Equal(3, intake.Attempt);
        Assert.Contains(kyc.AuditTrail, a => a.Action == "AgentEscalated");
    }

    [Fact]
    public async Task RecoverStuckRuns_resets_running_tasks_and_reexecutes()
    {
        var (master, orchestration, executor, _, caseId) = CreateMaster();
        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);

        // Simula execução interrompida: run em Running com uma task presa em Running.
        run.Start();
        run.Tasks.Single(t => t.AgentType == AgentType.Intake).Start();

        var recovered = await master.RecoverStuckRunsAsync();

        Assert.Equal(1, recovered);
        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(AgentTaskStatus.Succeeded, run.Tasks.Single(t => t.AgentType == AgentType.Intake).Status);
        Assert.Contains(executor.Executed, t => t == AgentType.Intake);
    }

    [Fact]
    public async Task Fallback_marks_run_completed_with_fallback_and_audit()
    {
        var (master, _, executor, kyc, caseId) = CreateMaster();
        executor.Handler = _ => AgentTaskOutcome.Ok(fallbackUsed: true, fallbackReason: "Ollama indisponível");

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        var result = await master.ExecuteRunAsync(run.Id);

        Assert.Equal(AgentRunStatus.CompletedWithFallback, result.Status);
        Assert.True(result.FallbackUsed);
        Assert.Contains(kyc.AuditTrail, a => a.Action == "AgentFallbackUsed");
    }

    [Fact]
    public async Task Escalated_run_routes_case_to_human_review()
    {
        var (master, _, executor, kyc, caseId) = CreateMaster();
        executor.Handler = task => task.AgentType == AgentType.Intake
            ? AgentTaskOutcome.Fail("falha")
            : AgentTaskOutcome.Ok();

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        await master.ExecuteRunAsync(run.Id);

        // AM-05: o agente não decide, mas encaminha o caso para revisão humana.
        Assert.Equal(AgentRunStatus.WaitingHuman, run.Status);
        Assert.Equal(KycStatus.UnderReview, kyc.Status);
        Assert.Contains(kyc.AuditTrail, a => a.Action == "AgentRoutedToHumanReview");
    }

    [Fact]
    public async Task Completed_run_also_routes_case_to_human_review()
    {
        var (master, _, _, kyc, caseId) = CreateMaster();
        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        await master.ExecuteRunAsync(run.Id);

        // Triagem concluída ainda exige revisão humana (o agente não aprova).
        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(KycStatus.UnderReview, kyc.Status);
        Assert.Contains(kyc.AuditTrail, a => a.Action == "AgentRoutedToHumanReview");
    }

    [Fact]
    public async Task Agent_audit_includes_task_id_prompt_hash_and_run_metadata()
    {
        var (master, _, executor, kyc, caseId) = CreateMaster();
        executor.Handler = _ => new AgentTaskOutcome(
            Success: true,
            OutputReference: "ref",
            ModelName: "qwen3.5:9b",
            PromptHash: "abc123",
            PolicyVersion: "PAC/1.0.0",
            ScoringConfigVersion: "scoring/2.1");

        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        await master.ExecuteRunAsync(run.Id);

        // AM-08 / Art. 22: metadados do modelo registados no run.
        Assert.Equal("qwen3.5:9b", run.ModelName);
        Assert.Equal("abc123", run.PromptHash);
        Assert.Equal("PAC/1.0.0", run.PolicyVersion);
        Assert.Equal("scoring/2.1", run.ScoringConfigVersion);

        // Audit de task inclui o task ID e o prompt hash (LlmPromptHash).
        var intakeId = run.Tasks.Single(t => t.AgentType == AgentType.Intake).Id;
        var taskAudit = kyc.AuditTrail.First(a => a.Action == "AgentTaskCompleted");
        Assert.Contains(intakeId.ToString(), taskAudit.Details!);
        Assert.Equal("abc123", taskAudit.LlmPromptHash);
    }

    private static (AgentMaster Master, InMemoryAgentOrchestrationRepository Orchestration,
        FakeAgentTaskExecutor Executor, KycCase Case, Guid CaseId) CreateMaster()
    {
        var orchestration = new InMemoryAgentOrchestrationRepository();
        var executor = new FakeAgentTaskExecutor();
        var kyc = KycCase.Start("123456789", "Acme Unipessoal", "user-1", CreditAmount.Eur(1000));
        var caseId = kyc.Id;

        var cases = new Mock<IKycCaseRepository>();
        cases.Setup(c => c.GetByIdAsync(caseId, It.IsAny<CancellationToken>())).ReturnsAsync(kyc);
        cases.Setup(c => c.UpdateAsync(It.IsAny<KycCase>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var master = new AgentMaster(
            orchestration, cases.Object, executor, NullLogger<AgentMaster>.Instance);
        return (master, orchestration, executor, kyc, caseId);
    }

}