using System.Reflection;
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
/// Item 4 do plano: nenhum agente submete SAR, congela ativos ou aprova/rejeita autonomamente,
/// exceto auto-aprovação Low risk estritamente permitida pelo domínio.
/// </summary>
public class AgentAutonomyTests
{
    [Fact]
    public void Master_has_no_dependency_on_sar_freeze_or_mediator()
    {
        var ctor = typeof(AgentMaster).GetConstructors().Single();
        var paramTypes = ctor.GetParameters().Select(p => p.ParameterType).ToList();

        Assert.DoesNotContain(typeof(IUifReportingService), paramTypes);
        Assert.DoesNotContain(typeof(IAssetFreezeNotificationService), paramTypes);
        Assert.DoesNotContain(typeof(MediatR.IMediator), paramTypes);
    }

    [Fact]
    public void Master_exposes_no_approval_sar_or_freeze_operations()
    {
        var methodNames = typeof(AgentMaster)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(m => m.Name)
            .ToList();

        Assert.DoesNotContain("Approve", methodNames);
        Assert.DoesNotContain("Reject", methodNames);
        Assert.DoesNotContain(methodNames, n => n.Contains("Sar", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(methodNames, n => n.Contains("Freeze", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Graph_always_ends_with_human_review_task()
    {
        var (master, _, _, _, caseId) = CreateMaster();
        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);

        Assert.Contains(run.Tasks, t => t.AgentType == AgentType.HumanReview);
        Assert.Equal(AgentType.HumanReview, run.Tasks[^1].AgentType);
    }

    [Fact]
    public async Task Unconfigured_executor_never_succeeds_and_run_fails_explicitly()
    {
        var executor = new UnconfiguredAgentTaskExecutor(NullLogger<UnconfiguredAgentTaskExecutor>.Instance);
        var task = AgentTask.Create(Guid.NewGuid(), Guid.NewGuid(), AgentType.Intake);
        task.Start();

        var outcome = await executor.ExecuteAsync(task);

        Assert.False(outcome.Success);
        Assert.False(outcome.Retryable);
    }

    [Fact]
    public async Task Agent_run_never_approves_or_rejects_the_case()
    {
        var (master, _, _, kyc, caseId) = CreateMaster();
        var run = await master.CreateRunAsync(caseId, AgentRunTrigger.CaseStarted);
        await master.ExecuteRunAsync(run.Id);

        // SEC-01: o agente não decide — o caso nunca fica Approved/Rejected pelo agente.
        Assert.NotEqual(KycStatus.Approved, kyc.Status);
        Assert.NotEqual(KycStatus.Rejected, kyc.Status);
        Assert.Equal(KycStatus.UnderReview, kyc.Status);
    }

    [Fact]
    public void Executor_interface_exposes_no_decision_operations()
    {
        var methodNames = typeof(IAgentTaskExecutor)
            .GetMethods()
            .Select(m => m.Name)
            .ToList();

        // SEC-01: a superfície de extensão do executor não expõe aprovação/SAR/congelamento.
        Assert.DoesNotContain("Approve", methodNames);
        Assert.DoesNotContain("Reject", methodNames);
        Assert.DoesNotContain(methodNames, n => n.Contains("Sar", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(methodNames, n => n.Contains("Freeze", StringComparison.OrdinalIgnoreCase));
    }

    private static (AgentMaster Master, InMemoryAgentOrchestrationRepository Orchestration,
        FakeAgentTaskExecutor Executor, KycCase Case, Guid CaseId) CreateMaster()
    {
        var orchestration = new InMemoryAgentOrchestrationRepository();
        var executor = new FakeAgentTaskExecutor();
        var kyc = KycCase.Start("123456789", "Acme", "user-1", CreditAmount.Eur(1000));
        var caseId = kyc.Id;

        var cases = new Mock<IKycCaseRepository>();
        cases.Setup(c => c.GetByIdAsync(caseId, It.IsAny<CancellationToken>())).ReturnsAsync(kyc);
        cases.Setup(c => c.UpdateAsync(It.IsAny<KycCase>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var master = new AgentMaster(orchestration, cases.Object, executor, NullLogger<AgentMaster>.Instance);
        return (master, orchestration, executor, kyc, caseId);
    }

}