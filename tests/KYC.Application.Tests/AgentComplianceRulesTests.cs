using KYC.Application.Services;
using KYC.Domain.Entities;
using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;

namespace KYC.Application.Tests;

/// <summary>
/// Mapeia os requisitos do checklist de homologação (HM-01..HM-15) para os validadores
/// de domínio/aplicação que os agentes e o pipeline invocam.
/// </summary>
public class AgentComplianceRulesTests
{
    private readonly PolicyComplianceValidator _policy = new();
    private readonly DueDiligenceLevelEvaluator _dd = new();
    private readonly SarEligibilityEvaluator _sar = new();
    private readonly CustomerAcceptancePolicy _pac = CustomerAcceptancePolicy.CreateV1("test");

    private static CaseParty Party(Guid caseId, EntityType type, string name, EntityRole role,
        decimal ownership, int depth) =>
        CaseParty.Create(caseId, type, name, null, role, ownership, depth, null);

    [Fact]
    public void HM01_prohibited_cae_is_auto_rejected_by_pac()
    {
        var caseId = Guid.NewGuid();
        var target = Party(caseId, EntityType.Company, "Acme", EntityRole.Target, 100, 0);
        var result = _policy.Validate([target], "92000", _pac);
        Assert.True(result.AutoRejected);
        Assert.Contains(result.Violations, v => v.Contains("92000"));
    }

    [Fact]
    public void HM01_shell_company_without_individual_ubo_is_auto_rejected()
    {
        var caseId = Guid.NewGuid();
        var target = Party(caseId, EntityType.Company, "Acme", EntityRole.Target, 100, 0);
        var shareholder = Party(caseId, EntityType.Company, "HoldCo", EntityRole.Shareholder, 100, 1);
        var result = _policy.Validate([target, shareholder], "62010", _pac);
        Assert.True(result.AutoRejected);
        Assert.Contains(result.Violations, v => v.Contains("shell company"));
    }

    [Fact]
    public void HM02_ddc_levels_are_calculated_with_justification()
    {
        var caseId = Guid.NewGuid();
        var target = Party(caseId, EntityType.Company, "Acme", EntityRole.Target, 100, 0);

        Assert.Equal(DueDiligenceLevel.Simplified,
            _dd.Evaluate(5000m, RelationshipType.Occasional, [target], _pac).Level);
        Assert.Equal(DueDiligenceLevel.Standard,
            _dd.Evaluate(10000m, RelationshipType.Ongoing, [target], _pac).Level);
        Assert.Equal(DueDiligenceLevel.Enhanced,
            _dd.Evaluate(500000m, RelationshipType.Ongoing, [target], _pac).Level);
        Assert.NotEmpty(_dd.Evaluate(500000m, RelationshipType.Ongoing, [target], _pac).Justification);
    }

    [Fact]
    public void HM03_edd_requires_funds_origin_before_approval()
    {
        var kyc = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(10000));
        kyc.MarkInProgress();
        kyc.SetDueDiligenceLevel(DueDiligenceLevel.Enhanced, "PEP");

        Assert.False(kyc.CanApprove().IsSuccess);

        kyc.SetFundsOrigin("Salários e distribuição de lucros", true);
        Assert.True(kyc.CanApprove().IsSuccess);
    }

    [Fact]
    public void HM04_edd_requires_distinct_second_approver()
    {
        var kyc = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(10000));
        kyc.MarkInProgress();
        kyc.SetDueDiligenceLevel(DueDiligenceLevel.Enhanced, "PEP");
        kyc.SetFundsOrigin("Origem lícita", true);

        Assert.Throws<InvalidOperationException>(() => kyc.Approve("a1"));
        Assert.Throws<InvalidOperationException>(() => kyc.Approve("a1", "a1"));

        kyc.Approve("a1", "a2");
        Assert.Equal(KycStatus.Approved, kyc.Status);
        Assert.Equal("a2", kyc.SecondApproverId);
    }

    [Fact]
    public void HM05_unverified_ubo_blocks_approval()
    {
        var kyc = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(10000));
        kyc.MarkInProgress();
        var ubo = Party(kyc.Id, EntityType.Individual, "UBO", EntityRole.Ubo, 50, 1);
        kyc.AddParty(ubo);

        Assert.False(kyc.CanApprove().IsSuccess);
    }

    [Fact]
    public void HM14_auto_approve_only_low_risk_clean()
    {
        var ok = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(5000));
        ok.MarkInProgress();
        ok.SetScore(new RiskScore { Overall = 25, Justification = "ok" });
        Assert.True(ok.CanAutoApproveLowRisk());

        var medium = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(5000));
        medium.MarkInProgress();
        medium.SetScore(new RiskScore { Overall = 45, Justification = "médio" });
        Assert.False(medium.CanAutoApproveLowRisk());

        var highSignal = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(5000));
        highSignal.MarkInProgress();
        highSignal.SetScore(new RiskScore { Overall = 20, Justification = "ok" });
        highSignal.AddRiskSignal(RiskSignal.Create(
            highSignal.Id, null, SignalType.AdverseMedia, SignalSeverity.High, "x", "News"));
        Assert.False(highSignal.CanAutoApproveLowRisk());

        var sanctioned = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(5000));
        sanctioned.MarkInProgress();
        sanctioned.SetScore(new RiskScore { Overall = 20, Justification = "ok" });
        var party = Party(sanctioned.Id, EntityType.Company, "Acme", EntityRole.Target, 100, 0);
        party.SetFlags(false, true, false, null);
        sanctioned.AddParty(party);
        Assert.False(sanctioned.CanAutoApproveLowRisk());
    }

    [Fact]
    public void HM14_auto_approve_falls_back_to_human_review_when_identity_unverified()
    {
        var kyc = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(5000));
        kyc.MarkInProgress();
        kyc.SetScore(new RiskScore { Overall = 25, Justification = "ok" });
        var ubo = Party(kyc.Id, EntityType.Individual, "UBO", EntityRole.Ubo, 50, 1);
        kyc.AddParty(ubo);

        kyc.AutoApproveLowRisk("agent");

        Assert.Equal(KycStatus.UnderReview, kyc.Status);
        Assert.Contains(kyc.AuditTrail, a => a.Action == "ScanAwaitingHumanReview");
    }

    [Fact]
    public void HM11_periodic_review_is_scheduled_by_policy_and_capped_for_edd()
    {
        var low = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(5000));
        low.SetScore(new RiskScore { Overall = 25, Justification = "ok" });
        low.ScheduleNextReview(_pac);
        Assert.NotNull(low.NextReviewDue);
        Assert.True(low.NextReviewDue!.Value > DateTime.UtcNow.AddDays(360));

        var edd = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(5000));
        edd.SetScore(new RiskScore { Overall = 25, Justification = "ok" });
        edd.SetDueDiligenceLevel(DueDiligenceLevel.Enhanced, "PEP");
        edd.ScheduleNextReview(_pac);
        Assert.True(edd.NextReviewDue!.Value <= DateTime.UtcNow.AddDays(91));
    }

    [Fact]
    public void HM15_sar_suggestion_requires_risk_factors()
    {
        var sanctioned = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(1000));
        var party = Party(sanctioned.Id, EntityType.Company, "Acme", EntityRole.Target, 100, 0);
        party.SetFlags(false, true, false, null);
        sanctioned.AddParty(party);
        Assert.True(_sar.ShouldSuggestSar(sanctioned));

        var clean = KycCase.Start("123456789", "Acme", "u1", CreditAmount.Eur(1000));
        clean.SetScore(new RiskScore { Overall = 15, Justification = "Baixo" });
        Assert.False(_sar.ShouldSuggestSar(clean));
    }
}