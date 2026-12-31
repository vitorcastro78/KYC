using KYC.Application.Interfaces;
using KYC.Application.Models;
using KYC.Application.Services;
using KYC.Application.Tests.Support;
using KYC.Domain.Entities;
using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace KYC.Application.Tests;

/// <summary>
/// Fase 2 do plano eba88e49: handlers especializados fazem trabalho real via serviços de domínio,
/// gravam artefactos idempotentemente (retry não duplica) e não decidem (SEC-01).
/// </summary>
public class AgentSpecializedHandlersTests
{
    private static KycCase NovaCaso() =>
        KycCase.Start("123456789", "Acme Lda", "user-1", CreditAmount.Eur(5000));

    private static AgentTask ParaTarefa(KycCase kyc, AgentType tipo) =>
        AgentTask.Create(Guid.NewGuid(), kyc.Id, tipo);

    [Fact]
    public async Task Intake_valida_dados_de_entrada()
    {
        var kyc = NovaCaso();
        var handler = new IntakeAgentHandler();

        var ok = await handler.HandleAsync(kyc, ParaTarefa(kyc, AgentType.Intake));
        Assert.True(ok.Success);
        Assert.Contains("123456789", ok.OutputReference);

        var invalido = KycCase.Start("ab", "", "user-1", CreditAmount.Eur(5000));
        var fail = await handler.HandleAsync(invalido, ParaTarefa(invalido, AgentType.Intake));
        Assert.False(fail.Success);
        Assert.False(fail.Retryable); // dados inválidos não se resolvem com retry
    }

    [Fact]
    public async Task EntityResolution_grava_partes_gleif_idempotente()
    {
        var kyc = NovaCaso();
        var resolution = new Mock<IEntityResolutionService>();
        resolution.Setup(r => r.BuildUboGraphAsync(kyc.Nif, 5, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UboGraph(
                new[]
                {
                    new UboNode(Guid.NewGuid(), "Acme Lda", "123456789", "Company", 0, 100, "Self"),
                    new UboNode(Guid.NewGuid(), "João Silva", null, "Individual", 1, 60, "Director"),
                    new UboNode(Guid.NewGuid(), "Maria Costa", null, "Individual", 2, 40, "Shareholder")
                },
                Array.Empty<UboEdge>()));
        var handler = new EntityResolutionAgentHandler(resolution.Object);

        await handler.HandleAsync(kyc, ParaTarefa(kyc, AgentType.EntityResolution));
        await handler.HandleAsync(kyc, ParaTarefa(kyc, AgentType.EntityResolution)); // retry

        Assert.Equal(3, kyc.Parties.Count); // target + 2 relacionadas, sem duplicar
        Assert.Contains(kyc.Parties, p => p.Role == EntityRole.Target);
    }

    [Fact]
    public async Task Screening_grava_sinais_idempotente_no_retry()
    {
        var kyc = NovaCaso();
        var party = CaseParty.Create(kyc.Id, EntityType.Company, "Acme Lda", "123456789",
            EntityRole.Target, 100, 0, null);
        kyc.AddParty(party);

        var sanctions = new Mock<ISanctionsScreeningService>();
        sanctions.Setup(s => s.ScreenEntityAsync(party, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SanctionsResult(new[] { new SanctionsMatch("EU FSF", "Acme Lda", 0.9, "hit") }));
        var adverse = new Mock<IAdverseMediaService>();
        adverse.Setup(a => a.ScanAsync(party.Name, party.Nif, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AdverseMediaResult(new[] { new AdverseMediaHit("Notícia", "http://x", null, "Negativo") }));
        var financial = new Mock<IFinancialHealthService>();
        financial.Setup(f => f.AnalyseAsync(party.Nif!, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinancialHealthResult(party.Nif!, 1000, 500, 2.5m, "Saudável"));
        var judicial = new Mock<IJudicialIntelligenceService>();
        judicial.Setup(j => j.SearchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new JudicialResult(Array.Empty<JudicialCaseRef>()));
        var icij = new Mock<IIcijOffshoreService>();
        icij.Setup(i => i.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<IcijMatch>());

        var handler = new ScreeningAgentHandler(sanctions.Object, adverse.Object, financial.Object, judicial.Object, icij.Object);

        var first = await handler.HandleAsync(kyc, ParaTarefa(kyc, AgentType.Screening));
        var second = await handler.HandleAsync(kyc, ParaTarefa(kyc, AgentType.Screening)); // retry

        Assert.True(first.Success);
        Assert.Contains("sanctions=1", first.OutputReference);
        Assert.Equal(3, kyc.RiskSignals.Count); // sanção + media + financial, gravados uma vez
        Assert.Contains("novos=0", second.OutputReference);
    }

    [Fact]
    public async Task Documents_grava_inconsistências_idempotente()
    {
        var kyc = NovaCaso();
        var checker = new Mock<IDocumentConsistencyChecker>();
        checker.Setup(c => c.Check(kyc)).Returns(new[]
        {
            RiskSignal.Create(kyc.Id, null, SignalType.Inconsistency, SignalSeverity.Medium,
                "Montante divergente", "Documentos")
        });
        var handler = new DocumentsAgentHandler(checker.Object);

        await handler.HandleAsync(kyc, ParaTarefa(kyc, AgentType.Documents));
        await handler.HandleAsync(kyc, ParaTarefa(kyc, AgentType.Documents)); // retry

        Assert.Single(kyc.RiskSignals);
    }

    [Fact]
    public async Task Identity_verifica_partes_via_rcbe()
    {
        var kyc = NovaCaso();
        var party = CaseParty.Create(kyc.Id, EntityType.Company, "Acme Lda", "123456789",
            EntityRole.Target, 100, 0, null);
        kyc.AddParty(party);
        var rcbe = new Mock<IRcbePartyVerificationService>();
        rcbe.Setup(r => r.VerifyCasePartiesAsync(kyc, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .Callback<KycCase, CancellationToken>((c, _) => c.Parties.First().RecordRcbeVerification(false));

        var outcome = await new IdentityAgentHandler(rcbe.Object)
            .HandleAsync(kyc, ParaTarefa(kyc, AgentType.Identity));

        Assert.True(outcome.Success);
        Assert.Contains("rcbe=1", outcome.OutputReference);
    }

    [Fact]
    public async Task RiskCompliance_avalia_dd_pac_sar_e_reporta_versões()
    {
        var kyc = NovaCaso();
        var policyRepo = new Mock<ICustomerAcceptancePolicyRepository>();
        policyRepo.Setup(p => p.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((CustomerAcceptancePolicy?)null);
        var scoringRepo = new Mock<IScoringEngineConfigRepository>();
        scoringRepo.Setup(s => s.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScoringEngineConfig?)null);

        var handler = new RiskComplianceAgentHandler(
            policyRepo.Object, scoringRepo.Object,
            new DueDiligenceLevelEvaluator(), new PolicyComplianceValidator(), new SarEligibilityEvaluator());

        var outcome = await handler.HandleAsync(kyc, ParaTarefa(kyc, AgentType.RiskCompliance));
        await handler.HandleAsync(kyc, ParaTarefa(kyc, AgentType.RiskCompliance)); // retry

        Assert.True(outcome.Success);
        Assert.Equal("1.0.0", outcome.PolicyVersion); // AM-08
        // 5000 EUR ocasional sem factores de risco → Simplified (Art. 33.º), gravado uma só vez.
        Assert.Equal(DueDiligenceLevel.Simplified, kyc.DueDiligenceLevel);
        Assert.Single(kyc.AuditTrail, a => a.Action == "DueDiligenceLevelSet");
    }

    [Fact]
    public async Task Report_compõe_relatório_final_quando_há_score()
    {
        var kyc = NovaCaso();
        kyc.SetScore(new RiskScore { Overall = 45, Justification = "teste" });
        var composer = new Mock<IKycReportComposer>();
        composer.Setup(c => c.ComposeHtml(It.IsAny<KycReportComposeRequest>())).Returns("<html>relatório</html>");
        var wiki = new Mock<IReportWikiWriter>();

        var outcome = await new ReportAgentHandler(composer.Object, wiki.Object)
            .HandleAsync(kyc, ParaTarefa(kyc, AgentType.Report));

        Assert.True(outcome.Success);
        Assert.NotNull(kyc.FinalReport);
        Assert.Contains("relatório", kyc.FinalReport!.NarrativeHtml);
        wiki.Verify(w => w.UpsertReportAsync(kyc.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Report_adia_sem_score()
    {
        var kyc = NovaCaso();
        var composer = new Mock<IKycReportComposer>();
        var wiki = new Mock<IReportWikiWriter>();

        var outcome = await new ReportAgentHandler(composer.Object, wiki.Object)
            .HandleAsync(kyc, ParaTarefa(kyc, AgentType.Report));

        Assert.True(outcome.Success);
        Assert.Contains("adiado", outcome.OutputReference);
        Assert.Null(kyc.FinalReport);
        composer.Verify(c => c.ComposeHtml(It.IsAny<KycReportComposeRequest>()), Times.Never);
    }

    [Fact]
    public async Task HumanReview_prepara_pacote_sem_decidir()
    {
        var kyc = NovaCaso();
        kyc.AddRiskSignal(RiskSignal.Create(kyc.Id, null, SignalType.Sanction,
            SignalSeverity.Critical, "Match", "OFAC"));

        var outcome = await new HumanReviewAgentHandler(new SarEligibilityEvaluator())
            .HandleAsync(kyc, ParaTarefa(kyc, AgentType.HumanReview));

        Assert.True(outcome.Success);
        Assert.Contains("sinais-criticos=1", outcome.OutputReference);
        // SEC-01: handoff não decide — o caso não fica Approved/Rejected pelo handler.
        Assert.NotEqual(KycStatus.Approved, kyc.Status);
        Assert.NotEqual(KycStatus.Rejected, kyc.Status);
    }

    [Fact]
    public async Task Run_completo_com_handlers_grava_artefactos_e_encaminha_para_humano()
    {
        var kyc = NovaCaso();
        kyc.SetScore(new RiskScore { Overall = 45, Justification = "teste" });

        var orchestration = new InMemoryAgentOrchestrationRepository();
        var cases = new Mock<IKycCaseRepository>();
        cases.Setup(c => c.GetByIdAsync(kyc.Id, It.IsAny<CancellationToken>())).ReturnsAsync(kyc);
        cases.Setup(c => c.UpdateAsync(It.IsAny<KycCase>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var resolution = new Mock<IEntityResolutionService>();
        resolution.Setup(r => r.BuildUboGraphAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UboGraph(Array.Empty<UboNode>(), Array.Empty<UboEdge>()));
        var sanctions = new Mock<ISanctionsScreeningService>();
        sanctions.Setup(s => s.ScreenEntityAsync(It.IsAny<CaseParty>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SanctionsResult(Array.Empty<SanctionsMatch>()));
        var adverse = new Mock<IAdverseMediaService>();
        adverse.Setup(a => a.ScanAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AdverseMediaResult(Array.Empty<AdverseMediaHit>()));
        var financial = new Mock<IFinancialHealthService>();
        financial.Setup(f => f.AnalyseAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinancialHealthResult("n/a", null, null, null, "sem dados"));
        var judicial = new Mock<IJudicialIntelligenceService>();
        judicial.Setup(j => j.SearchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new JudicialResult(Array.Empty<JudicialCaseRef>()));
        var icij = new Mock<IIcijOffshoreService>();
        icij.Setup(i => i.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<IcijMatch>());
        var documents = new Mock<IDocumentConsistencyChecker>();
        documents.Setup(c => c.Check(It.IsAny<KycCase>())).Returns(Array.Empty<RiskSignal>());
        var rcbe = new Mock<IRcbePartyVerificationService>();
        rcbe.Setup(r => r.VerifyCasePartiesAsync(It.IsAny<KycCase>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var policyRepo = new Mock<ICustomerAcceptancePolicyRepository>();
        policyRepo.Setup(p => p.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((CustomerAcceptancePolicy?)null);
        var scoringRepo = new Mock<IScoringEngineConfigRepository>();
        scoringRepo.Setup(s => s.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScoringEngineConfig?)null);
        var composer = new Mock<IKycReportComposer>();
        composer.Setup(c => c.ComposeHtml(It.IsAny<KycReportComposeRequest>())).Returns("<html>ok</html>");
        var wiki = new Mock<IReportWikiWriter>();

        var handlers = new IAgentTaskHandler[]
        {
            new IntakeAgentHandler(),
            new EntityResolutionAgentHandler(resolution.Object),
            new ScreeningAgentHandler(sanctions.Object, adverse.Object, financial.Object, judicial.Object, icij.Object),
            new DocumentsAgentHandler(documents.Object),
            new IdentityAgentHandler(rcbe.Object),
            new RiskComplianceAgentHandler(policyRepo.Object, scoringRepo.Object,
                new DueDiligenceLevelEvaluator(), new PolicyComplianceValidator(), new SarEligibilityEvaluator()),
            new ReportAgentHandler(composer.Object, wiki.Object),
            new HumanReviewAgentHandler(new SarEligibilityEvaluator())
        };

        var reasoner = new Mock<IKycAgentReasoner>();
        var executor = new KycHarnessAgentExecutor(cases.Object, reasoner.Object,
            NullLogger<KycHarnessAgentExecutor>.Instance, handlers);
        var master = new AgentMaster(orchestration, cases.Object, executor, NullLogger<AgentMaster>.Instance);

        var run = await master.CreateRunAsync(kyc.Id, AgentRunTrigger.CaseStarted);
        var result = await master.ExecuteRunAsync(run.Id);

        Assert.Equal(AgentRunStatus.Completed, result.Status);
        Assert.All(run.Tasks, t => Assert.Equal(AgentTaskStatus.Succeeded, t.Status));
        Assert.NotNull(kyc.FinalReport); // artefacto real gravado pelo handler de Report
        Assert.Contains(kyc.Parties, p => p.Role == EntityRole.Target); // artefacto do EntityResolution
        // AM-05: o agente não decide, mas encaminha para revisão humana.
        Assert.Equal(KycStatus.UnderReview, kyc.Status);
        Assert.Contains(kyc.AuditTrail, a => a.Action == "AgentRoutedToHumanReview");
        // AM-08: audit de task inclui o resumo factual da análise.
        Assert.Contains(kyc.AuditTrail, a => a.Action == "AgentTaskCompleted" && a.Details!.Contains("Análise:"));
    }
}