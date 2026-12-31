using KYC.Application.Common;
using KYC.Application.Interfaces;
using KYC.Application.Models;
using KYC.Domain.Entities;
using KYC.Domain.Enums;

namespace KYC.Application.Services;

/// <summary>
/// Handler especializado por <see cref="AgentType"/> (fase 2 do plano eba88e49). Faz o trabalho real
/// da task delegando nos serviços de domínio e gravando artefactos idempotentemente no agregado do
/// caso (retry não duplica sinais/partes/relatório). O <see cref="AgentMaster"/> persiste o agregado
/// após o handler terminar com sucesso.
///
/// <para>SEC-01: nenhum handler decide aprovação, rejeição, override, SAR ou congelamento — executa
/// apenas triagem/análise e grava artefactos factuais; a decisão fica nos handlers humanos.</para>
/// </summary>
public interface IAgentTaskHandler
{
    AgentType AgentType { get; }

    Task<AgentTaskOutcome> HandleAsync(KycCase kyc, AgentTask task, CancellationToken ct = default);
}

/// <summary>Escrita idempotante de artefactos de agente (retry sem duplicar artefactos).</summary>
internal static class AgentArtifactWriter
{
    public static bool AddSignalIfAbsent(KycCase kyc, RiskSignal signal)
    {
        if (kyc.RiskSignals.Any(s =>
                s.CasePartyId == signal.CasePartyId &&
                s.Type == signal.Type &&
                s.Source == signal.Source &&
                s.Description == signal.Description))
            return false;
        kyc.AddRiskSignal(signal);
        return true;
    }

    public static bool AddPartyIfAbsent(KycCase kyc, CaseParty party)
    {
        var key = PartyKey(party.Nif, party.Name);
        if (kyc.Parties.Any(p => PartyKey(p.Nif, p.Name) == key))
            return false;
        kyc.AddParty(party);
        return true;
    }

    private static string PartyKey(string? nif, string name) =>
        !string.IsNullOrWhiteSpace(nif) ? nif.Trim().ToUpperInvariant() : name.Trim().ToUpperInvariant();
}

/// <summary>Valida os dados de entrada do caso (NIF, denominação, montante, moeda).</summary>
public sealed class IntakeAgentHandler : IAgentTaskHandler
{
    public AgentType AgentType => AgentType.Intake;

    public Task<AgentTaskOutcome> HandleAsync(KycCase kyc, AgentTask task, CancellationToken ct = default)
    {
        var issues = new List<string>();
        if (!NifSanitizer.TryNormalize(kyc.Nif, out var nif))
            issues.Add($"NIF '{kyc.Nif}' não normaliza (6–20 alfanuméricos)");
        if (string.IsNullOrWhiteSpace(kyc.CompanyName))
            issues.Add("Denominação social em falta");
        if (kyc.RequestedCreditAmount <= 0)
            issues.Add("Montante pedido inválido");
        if (string.IsNullOrWhiteSpace(kyc.RequestedCreditCurrency))
            issues.Add("Moeda do montante em falta");

        if (issues.Count > 0)
            return Task.FromResult(AgentTaskOutcome.Fail(
                $"Intake inválido: {string.Join("; ", issues)}", retryable: false));

        return Task.FromResult(AgentTaskOutcome.Ok(
            $"intake:{nif}",
            analysisSummary: $"Intake válido: NIF {nif}; {kyc.Parties.Count} partes; montante {kyc.RequestedCreditAmount} {kyc.RequestedCreditCurrency}."));
    }
}

/// <summary>Resolve a entidade-alvo (GLEIF) e grava as partes do grafo UBO no caso (idempotente).</summary>
public sealed class EntityResolutionAgentHandler(
    IEntityResolutionService resolution) : IAgentTaskHandler
{
    public AgentType AgentType => AgentType.EntityResolution;

    public async Task<AgentTaskOutcome> HandleAsync(KycCase kyc, AgentTask task, CancellationToken ct = default)
    {
        if (!kyc.Parties.Any(p => p.Role == EntityRole.Target))
            kyc.AddParty(CaseParty.Create(kyc.Id, EntityType.Company, kyc.CompanyName, kyc.Nif,
                EntityRole.Target, ownershipPercentage: 100, uboDepthLevel: 0, parentPartyId: null));

        var graph = await resolution.BuildUboGraphAsync(kyc.Nif, 5, ct);
        var targetPartyId = kyc.Parties.FirstOrDefault(p => p.Role == EntityRole.Target)?.Id;
        var added = 0;

        foreach (var node in graph.Nodes.Where(n => n.Depth > 0))
        {
            var party = CaseParty.Create(
                kyc.Id,
                node.Type.Equals("Individual", StringComparison.OrdinalIgnoreCase) ? EntityType.Individual : EntityType.Company,
                node.Name,
                node.Nif,
                string.IsNullOrEmpty(node.GleifRelationshipKind) || node.GleifRelationshipKind.Equals("Self", StringComparison.OrdinalIgnoreCase)
                    ? EntityRole.Ubo
                    : EntityRole.Shareholder,
                node.OwnershipPct ?? 0,
                node.Depth,
                targetPartyId,
                node.CountryIso2);
            if (AgentArtifactWriter.AddPartyIfAbsent(kyc, party))
                added++;
        }

        var related = graph.Nodes.Count(n => n.Depth > 0);
        return AgentTaskOutcome.Ok(
            $"entity-resolution:relacionadas={related};novas={added}",
            analysisSummary: $"Entity resolution: {related} entidades relacionadas (GLEIF); {added} novas partes gravadas; {kyc.Parties.Count} no total.");
    }
}

/// <summary>Triagem de sanções, PEP e media adversa (+ financeira/judicial/offshore); grava sinais idempotente.</summary>
public sealed class ScreeningAgentHandler(
    ISanctionsScreeningService sanctions,
    IAdverseMediaService adverse,
    IFinancialHealthService financial,
    IJudicialIntelligenceService judicial,
    IIcijOffshoreService icij) : IAgentTaskHandler
{
    public AgentType AgentType => AgentType.Screening;

    public async Task<AgentTaskOutcome> HandleAsync(KycCase kyc, AgentTask task, CancellationToken ct = default)
    {
        var parties = task.PartyId is Guid partyId
            ? kyc.Parties.Where(p => p.Id == partyId).ToList()
            : kyc.Parties.ToList();
        var lookbackYears = kyc.DueDiligenceLevel == DueDiligenceLevel.Enhanced ? 5 : 2;
        var newSignals = 0;
        var sanctionsHits = 0;
        var adverseHits = 0;

        foreach (var party in parties)
        {
            var s = await sanctions.ScreenEntityAsync(party, ct);
            foreach (var m in s.Matches)
            {
                sanctionsHits++;
                if (AgentArtifactWriter.AddSignalIfAbsent(kyc, RiskSignal.Create(
                        kyc.Id, party.Id, SignalType.Sanction, SignalSeverity.High,
                        $"{m.ListName}: {m.MatchedName}", m.ListName)))
                    newSignals++;
            }

            var am = await adverse.ScanAsync(party.Name, party.Nif, lookbackYears, ct);
            foreach (var hit in am.Hits)
            {
                adverseHits++;
                if (AgentArtifactWriter.AddSignalIfAbsent(kyc, RiskSignal.Create(
                        kyc.Id, party.Id, SignalType.AdverseMedia, SignalSeverity.Medium,
                        hit.Title, hit.Url, hit.PublishedAt)))
                    newSignals++;
            }

            if (party.Nif is not null)
            {
                var fin = await financial.AnalyseAsync(party.Nif, ct);
                if (AgentArtifactWriter.AddSignalIfAbsent(kyc, RiskSignal.Create(
                        kyc.Id, party.Id, SignalType.Financial,
                        fin.IsAtPublicDebtor ? SignalSeverity.High : SignalSeverity.Low,
                        fin.Summary, fin.IsAtPublicDebtor ? "AT-Devedores" : "Financial")))
                    newSignals++;
            }

            var jud = await judicial.SearchAsync(party.Nif ?? kyc.Nif, party.Name, ct);
            foreach (var jc in jud.Cases)
                if (AgentArtifactWriter.AddSignalIfAbsent(kyc, RiskSignal.Create(
                        kyc.Id, party.Id, SignalType.Judicial, SignalSeverity.Medium,
                        $"{jc.Reference} @ {jc.Court}", jc.Court, jc.Date)))
                    newSignals++;

            var off = await icij.SearchAsync(party.Name, ct);
            foreach (var o in off)
                if (AgentArtifactWriter.AddSignalIfAbsent(kyc, RiskSignal.Create(
                        kyc.Id, party.Id, SignalType.UboAnomaly, SignalSeverity.High,
                        o.Details ?? o.EntityName, o.SourceDataset)))
                    newSignals++;
        }

        return AgentTaskOutcome.Ok(
            $"screening:parties={parties.Count};sanctions={sanctionsHits};adverse={adverseHits};novos={newSignals}",
            analysisSummary: $"Screening: {parties.Count} partes triadas; {sanctionsHits} correspondências em sanções; {adverseHits} hits de media adversa; {newSignals} sinais novos gravados.");
    }
}

/// <summary>Ingestão/extracção documental e consistência; grava inconsistências como sinais (idempotente).</summary>
public sealed class DocumentsAgentHandler(
    IDocumentConsistencyChecker documentConsistency) : IAgentTaskHandler
{
    public AgentType AgentType => AgentType.Documents;

    public Task<AgentTaskOutcome> HandleAsync(KycCase kyc, AgentTask task, CancellationToken ct = default)
    {
        var docs = kyc.Documents.ToList();
        var completed = docs.Count(d => d.IngestionStatus == DocumentIngestionStatus.Completed);
        var facts = docs.Where(d => d.IngestionStatus == DocumentIngestionStatus.Completed)
            .Sum(d => d.ExtractedFacts.Count);

        var inconsistencies = documentConsistency.Check(kyc);
        var newSignals = inconsistencies.Count(sig => AgentArtifactWriter.AddSignalIfAbsent(kyc, sig));

        return Task.FromResult(AgentTaskOutcome.Ok(
            $"documents:total={docs.Count};completed={completed};factos={facts};inconsistências={inconsistencies.Count}",
            analysisSummary: $"Documents: {docs.Count} documentos ({completed} completos, {facts} factos extraídos); {inconsistencies.Count} inconsistências ({newSignals} novas gravadas)."));
    }
}

/// <summary>Verificação de identidade das partes (RCBE); grava o estado de verificação. Não decide.</summary>
public sealed class IdentityAgentHandler(
    IRcbePartyVerificationService rcbeVerification) : IAgentTaskHandler
{
    public AgentType AgentType => AgentType.Identity;

    public async Task<AgentTaskOutcome> HandleAsync(KycCase kyc, AgentTask task, CancellationToken ct = default)
    {
        await rcbeVerification.VerifyCasePartiesAsync(kyc, ct);

        var parties = kyc.Parties.ToList();
        var verified = parties.Count(p => p.VerificationStatus == IdentityVerificationStatus.Verified);
        var rcbeVerified = parties.Count(p => p.RcbeVerifiedAt is not null);
        var discrepancies = parties.Count(p => p.RcbeDiscrepancyDetected);

        return AgentTaskOutcome.Ok(
            $"identity:parties={parties.Count};verificadas={verified};rcbe={rcbeVerified};discrepâncias={discrepancies}",
            analysisSummary: $"Identity: {parties.Count} partes; {verified} verificadas; {rcbeVerified} com verificação RCBE; {discrepancies} discrepâncias RCBE.");
    }
}

/// <summary>Avaliação de risco/conformância: DD, PAC e elegibilidade SAR (avaliação; submissão é humana).</summary>
public sealed class RiskComplianceAgentHandler(
    ICustomerAcceptancePolicyRepository policyRepo,
    IScoringEngineConfigRepository scoringRepo,
    DueDiligenceLevelEvaluator ddEvaluator,
    PolicyComplianceValidator policyValidator,
    SarEligibilityEvaluator sarEvaluator) : IAgentTaskHandler
{
    public AgentType AgentType => AgentType.RiskCompliance;

    public async Task<AgentTaskOutcome> HandleAsync(KycCase kyc, AgentTask task, CancellationToken ct = default)
    {
        var policy = await policyRepo.GetActiveAsync(ct) ?? CustomerAcceptancePolicy.CreateV1("System");
        var parties = kyc.Parties.ToList();

        var dd = ddEvaluator.Evaluate(kyc.RequestedCreditAmount, kyc.RelationshipType, parties, policy);
        if (kyc.DueDiligenceLevel != dd.Level)
            kyc.SetDueDiligenceLevel(dd.Level, dd.Justification);

        var pac = policyValidator.Validate(parties, caeCode: null, policy);
        var sarSuggested = sarEvaluator.ShouldSuggestSar(kyc);
        var scoringConfig = await scoringRepo.GetActiveAsync(ct);
        var signals = kyc.RiskSignals.ToList();
        var highOrCritical = signals.Count(s => s.Severity >= SignalSeverity.High);

        return new AgentTaskOutcome(
            Success: true,
            OutputReference: $"risk-compliance:dd={dd.Level};pac-violations={pac.Violations.Count};sar={(sarSuggested ? "sugestão" : "não")}",
            AnalysisSummary: $"RiskCompliance: DD {dd.Level}; PAC {(pac.IsCompliant ? "conforme" : $"{pac.Violations.Count} violações")}; " +
                             $"{(sarSuggested ? "sugestão SAR para avaliação humana" : "sem sugestão SAR")}; " +
                             $"{signals.Count} sinais ({highOrCritical} High/Critical); score {(kyc.Score is { } score ? $"{score.Overall}/100 {score.Level}" : "por calcular")}.",
            PolicyVersion: pac.PolicyVersion,
            ScoringConfigVersion: scoringConfig?.Version);
    }
}

/// <summary>Narrativa de risco determinística (compositor) + relatório final + wiki. Não decide.</summary>
public sealed class ReportAgentHandler(
    IKycReportComposer composer,
    IReportWikiWriter reportWiki) : IAgentTaskHandler
{
    public AgentType AgentType => AgentType.Report;

    public async Task<AgentTaskOutcome> HandleAsync(KycCase kyc, AgentTask task, CancellationToken ct = default)
    {
        if (kyc.Score is not { } score)
            return AgentTaskOutcome.Ok(
                "report:adiado-sem-score",
                analysisSummary: "Report adiado: ainda não há score de risco para compor a narrativa.");

        var request = new KycReportComposeRequest(
            kyc.Id, kyc.Nif, kyc.CompanyName, kyc.Status,
            kyc.RequestedCreditAmount, kyc.RequestedCreditCurrency, kyc.CreatedAt,
            kyc.Parties.Select(p => new PartyScanDto(p.Id, p.Name, p.Nif, p.Role.ToString(), p.UboDepthLevel, p.IsPep, p.IsSanctioned)).ToList(),
            kyc.RiskSignals.Select(s => new RiskSignalScanDto(s.Type.ToString(), s.Severity.ToString(), s.Description, s.Source)).ToList(),
            score, DateTime.UtcNow, kyc.LegalBasisRef);

        var html = composer.ComposeHtml(request);
        var report = KycReport.Create(kyc.Id, html, "deterministic-composer");
        kyc.SetFinalReport(report);

        try
        {
            await reportWiki.UpsertReportAsync(kyc.Id, html, ct);
        }
        catch
        {
            // wiki é melhor-effort; o HTML do relatório já foi gravado no agregado.
        }

        return AgentTaskOutcome.Ok($"report:{report.Id}",
            analysisSummary: $"Report: narrativa composta ({html.Length} chars) com score {score.Overall}/100 {score.Level}; relatório final gravado.");
    }
}

/// <summary>Prepara o pacote de revisão humana (sinais críticos + recomendações). NÃO decide.</summary>
public sealed class HumanReviewAgentHandler(
    SarEligibilityEvaluator sarEvaluator) : IAgentTaskHandler
{
    public AgentType AgentType => AgentType.HumanReview;

    public Task<AgentTaskOutcome> HandleAsync(KycCase kyc, AgentTask task, CancellationToken ct = default)
    {
        var critical = kyc.RiskSignals.Where(s => s.Severity >= SignalSeverity.High).ToList();
        var unverified = kyc.Parties.Count(p =>
            p.Role is EntityRole.Ubo or EntityRole.BoardMember or EntityRole.Proxy
            && p.VerificationStatus != IdentityVerificationStatus.Verified);

        var recommendations = new List<string> { "Decisão final (aprovar/rejeitar) é exclusiva do revisor humano." };
        if (kyc.DueDiligenceLevel == DueDiligenceLevel.Enhanced)
            recommendations.Add("EDD: validar origem de fundos e verificação reforçada (Art. 37.º Lei 83/2017).");
        if (sarEvaluator.ShouldSuggestSar(kyc))
            recommendations.Add("Avaliar a sugestão SAR — submissão é exclusiva de handler humano/UIF.");
        if (unverified > 0)
            recommendations.Add($"Verificar identidade de {unverified} entidade(s) UBO/conselho pendente(s).");

        return Task.FromResult(AgentTaskOutcome.Ok(
            $"human-review:sinais-criticos={critical.Count};recomendações={recommendations.Count}",
            analysisSummary: $"Pacote de revisão humana: {critical.Count} sinais High/Critical; {recommendations.Count} recomendações; decisão fica com o revisor."));
    }
}