using KYC.Application.Interfaces;
using KYC.Application.Services;
using KYC.Domain.Entities;
using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace KYC.Application.Tests;

/// <summary>
/// Verifica que o executor agentic backed pelo harness CodeForge degrada com segurança:
/// quando o LLM está indisponível a task falha (retryable) e escala para revisão humana;
/// quando há resposta, devolve Ok com a referência do output. Não decide (SEC-01).
/// </summary>
public class KycHarnessAgentExecutorTests
{
    [Fact]
    public async Task Execute_fails_retryably_when_llm_unavailable()
    {
        var reasoner = new Mock<IKycAgentReasoner>();
        reasoner.Setup(r => r.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var cases = new Mock<IKycCaseRepository>();
        var executor = new KycHarnessAgentExecutor(cases.Object, reasoner.Object, NullLogger<KycHarnessAgentExecutor>.Instance);

        var task = AgentTask.Create(Guid.NewGuid(), Guid.NewGuid(), AgentType.Screening);
        var outcome = await executor.ExecuteAsync(task);

        Assert.False(outcome.Success);
        Assert.True(outcome.Retryable);
        Assert.Contains("LLM indisponível", outcome.Error);
        // Sem output: o agente não produz decisão nem referência quando o LLM está off.
        Assert.Null(outcome.OutputReference);
    }

    [Fact]
    public async Task Execute_fails_definitively_when_case_not_found()
    {
        var reasoner = new Mock<IKycAgentReasoner>();
        reasoner.Setup(r => r.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var cases = new Mock<IKycCaseRepository>();
        cases.Setup(c => c.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((KycCase?)null);
        var executor = new KycHarnessAgentExecutor(cases.Object, reasoner.Object, NullLogger<KycHarnessAgentExecutor>.Instance);

        var task = AgentTask.Create(Guid.NewGuid(), Guid.NewGuid(), AgentType.Screening);
        var outcome = await executor.ExecuteAsync(task);

        Assert.False(outcome.Success);
        Assert.False(outcome.Retryable); // caso inexistente não se resolve com retry
        Assert.Contains("não encontrado", outcome.Error);
    }

    [Fact]
    public async Task Execute_succeeds_when_llm_available_and_case_found()
    {
        var kyc = KycCase.Start("123456789", "Acme Lda", "user-1", CreditAmount.Eur(5000));
        var reasoner = new Mock<IKycAgentReasoner>();
        reasoner.Setup(r => r.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        reasoner.Setup(r => r.ReasonAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("Triagem: cliente não listado em sanções; 1 sinal de severidade média (fonte: EU FSF).");
        var cases = new Mock<IKycCaseRepository>();
        cases.Setup(c => c.GetByIdAsync(kyc.Id, It.IsAny<CancellationToken>())).ReturnsAsync(kyc);
        var executor = new KycHarnessAgentExecutor(cases.Object, reasoner.Object, NullLogger<KycHarnessAgentExecutor>.Instance);

        var task = AgentTask.Create(Guid.NewGuid(), kyc.Id, AgentType.Screening);
        var outcome = await executor.ExecuteAsync(task);

        Assert.True(outcome.Success);
        Assert.Contains("harness:Screening", outcome.OutputReference);
        Assert.False(outcome.FallbackUsed);
    }

    [Fact]
    public async Task Execute_fails_retryably_when_llm_returns_empty()
    {
        var kyc = KycCase.Start("123456789", "Acme Lda", "user-1", CreditAmount.Eur(5000));
        var reasoner = new Mock<IKycAgentReasoner>();
        reasoner.Setup(r => r.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        reasoner.Setup(r => r.ReasonAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        var cases = new Mock<IKycCaseRepository>();
        cases.Setup(c => c.GetByIdAsync(kyc.Id, It.IsAny<CancellationToken>())).ReturnsAsync(kyc);
        var executor = new KycHarnessAgentExecutor(cases.Object, reasoner.Object, NullLogger<KycHarnessAgentExecutor>.Instance);

        var task = AgentTask.Create(Guid.NewGuid(), kyc.Id, AgentType.RiskCompliance);
        var outcome = await executor.ExecuteAsync(task);

        Assert.False(outcome.Success);
        Assert.True(outcome.Retryable);
        Assert.Contains("vazia", outcome.Error);
    }
}