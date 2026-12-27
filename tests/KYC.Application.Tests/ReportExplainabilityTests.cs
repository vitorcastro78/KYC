using KYC.Application.Interfaces;
using KYC.Application.Models;
using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;
using KYC.Infrastructure.Reports;

namespace KYC.Application.Tests;

/// <summary>
/// Item 6 do plano: audit trail e explainability (RGPD Art. 22) preservados no relatório —
/// secção de transparência, limitações do modelo e decisão humana não substituída.
/// </summary>
public class ReportExplainabilityTests
{
    private static KycReportComposeRequest BuildRequest() => new(
        Guid.NewGuid(),
        "123456789",
        "Acme LDA",
        KycStatus.InProgress,
        10000m,
        "EUR",
        DateTime.UtcNow,
        [new PartyScanDto(null, "Acme LDA", "123456789", "Target", 0, false, false)],
        [new RiskSignalScanDto("AdverseMedia", "Medium", "exemplo", "News")],
        new RiskScore { Overall = 25, Justification = "Baixo" },
        DateTime.UtcNow,
        "PAC/1.0.0/Lei83/2017-Art24");

    [Fact]
    public void Report_contains_article22_explainability_section()
    {
        var html = new KycStructuredReportComposer().ComposeHtml(BuildRequest());

        Assert.Contains("Art. 22", html);
        Assert.Contains("Limitações do modelo de IA", html);
        Assert.Contains("revisão humana", html);
    }

    [Fact]
    public void Report_discloses_that_it_does_not_replace_human_decision()
    {
        var html = new KycStructuredReportComposer().ComposeHtml(BuildRequest()).ToLowerInvariant();

        Assert.Contains("não substitui a decisão", html);
        Assert.Contains("não substituem diligência humana", html);
    }

    [Fact]
    public void Report_includes_score_breakdown_by_dimension()
    {
        var html = new KycStructuredReportComposer().ComposeHtml(BuildRequest());

        Assert.Contains("Avaliação de risco", html);
        Assert.Contains("Sanções", html);
        Assert.Contains("Estrutura UBO", html);
    }
}