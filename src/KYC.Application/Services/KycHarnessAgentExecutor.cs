using KYC.Application.Interfaces;
using KYC.Domain.Entities;
using KYC.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace KYC.Application.Services;

/// <summary>
/// Executor agentic (fase 2 do plano eba88e49): dispatch para o handler especializado de cada
/// <see cref="AgentType"/>. O handler faz o trabalho real via serviços de domínio e grava artefactos
/// idempotentemente no agregado do caso; o executor persiste o agregado após o sucesso (sinais,
/// partes, relatório, DD, identidade).
///
/// <para>Sem handler registado para o tipo, degrada para o comentário LLM via harness (caminho
/// legado, coberto por testes); em produção os 8 AgentType têm handler registado em DI.</para>
///
/// <para>SEC-01: não decide aprovação/rejeição/SAR/congelamento — só triagem/análise com artefactos
/// factuals; nunca simula sucesso.</para>
/// </summary>
public sealed class KycHarnessAgentExecutor(
    IKycCaseRepository cases,
    IKycAgentReasoner reasoner,
    ILogger<KycHarnessAgentExecutor> log,
    IEnumerable<IAgentTaskHandler>? handlers = null) : IAgentTaskExecutor
{
    private readonly Dictionary<AgentType, IAgentTaskHandler> _handlers =
        (handlers ?? Array.Empty<IAgentTaskHandler>()).ToDictionary(h => h.AgentType);

    public async Task<AgentTaskOutcome> ExecuteAsync(AgentTask task, CancellationToken ct = default)
    {
        if (_handlers.TryGetValue(task.AgentType, out var handler))
        {
            var kyc = await cases.GetByIdAsync(task.KycCaseId, ct);
            if (kyc is null)
                return AgentTaskOutcome.Fail($"Caso {task.KycCaseId} não encontrado.", retryable: false);
            return await RunWithHandlerAsync(kyc, task, handler, ct);
        }

        return await RunLegacyLlmAsync(task, ct);
    }

    private async Task<AgentTaskOutcome> RunWithHandlerAsync(
        KycCase kyc, AgentTask task, IAgentTaskHandler handler, CancellationToken ct)
    {
        AgentTaskOutcome outcome;
        try
        {
            outcome = await handler.HandleAsync(kyc, task, ct);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Handler de {AgentType} falhou para a task {TaskId}.", task.AgentType, task.Id);
            outcome = AgentTaskOutcome.Fail($"Handler {task.AgentType} falhou: {ex.Message}", retryable: true);
        }

        if (outcome.Success)
        {
            // Persiste os artefactos gravados pelo handler (sinais/partes/relatório/DD/identidade).
            await cases.UpdateAsync(kyc, ct);
            log.LogInformation("Task {AgentType} do caso {CaseId} concluída ({Reference}).",
                task.AgentType, task.KycCaseId, outcome.OutputReference);
        }

        return outcome;
    }

    private static readonly Dictionary<AgentType, string> Goals = new()
    {
        [AgentType.Intake] = "Valida os dados de entrada do caso (NIF, nome, montante, CAE) e destaca inconsistências.",
        [AgentType.EntityResolution] = "Resolve a entidade-alvo (NIF/nome) contra fontes externas e confirma a identidade legal.",
        [AgentType.Screening] = "Triagem de sanções, PEP e media adversa para as partes do caso; lista sinais com severidade e fonte.",
        [AgentType.Documents] = "Ingestão e extracção de campos dos documentos submetidos; assinala inconsistências.",
        [AgentType.Identity] = "Verificação de identidade do titular/UBO; confirma método e estado.",
        [AgentType.RiskCompliance] = "Avaliação de risco e conformância: dimensões (sanções, PEP, media, financeira, judicial, UBO) e factores.",
        [AgentType.Report] = "Redacção da narrativa de risco com base nos sinais e no score; explica as dimensões não avaliadas.",
        [AgentType.HumanReview] = "Prepara o pacote para revisão humana: resume sinais críticos e recomendações; NÃO decide.",
    };

    private async Task<AgentTaskOutcome> RunLegacyLlmAsync(AgentTask task, CancellationToken ct)
    {
        if (!await reasoner.IsAvailableAsync(ct))
        {
            log.LogWarning("LLM indisponível; task {AgentType} do run {RunId} escala para revisão humana.",
                task.AgentType, task.AgentRunId);
            return AgentTaskOutcome.Fail("LLM indisponível (harness); task escala para revisão humana.", retryable: true);
        }

        var kyc = await cases.GetByIdAsync(task.KycCaseId, ct);
        if (kyc is null)
            return AgentTaskOutcome.Fail($"Caso {task.KycCaseId} não encontrado.", retryable: false);

        var goal = Goals.TryGetValue(task.AgentType, out var g) ? g : $"Realiza a triagem própria de {task.AgentType}.";
        var system =
            "És um agente KYC especializado. Realiza triagem/análise do caso atribuído. " +
            "NÃO decides aprovação, rejeição, override, SAR nem congelamento de activos — essas decisões " +
            "ficam para revisão humana e handlers dedicados (SEC-01). Devolve uma avaliação concisa e factual.";
        var user = BuildUserPrompt(kyc, task, goal);

        var analysis = await reasoner.ReasonAsync(system, user, ct);
        if (string.IsNullOrWhiteSpace(analysis))
            return AgentTaskOutcome.Fail("LLM devolveu resposta vazia.", retryable: true);

        var summary = analysis.Trim();
        if (summary.Length > 280) summary = summary[..280] + "…";
        log.LogInformation("Task {AgentType} do caso {CaseId} analisada via harness ({Chars} chars).",
            task.AgentType, task.KycCaseId, analysis.Length);

        return AgentTaskOutcome.Ok(outputReference: $"harness:{task.AgentType}:{task.KycCaseId:N}");
    }

    private static string BuildUserPrompt(KycCase kyc, AgentTask task, string goal)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Caso KYC {kyc.Id:N} (NIF {kyc.Nif}, estado {kyc.Status}).");
        sb.AppendLine($"Montante: {kyc.RequestedCreditAmount} {kyc.RequestedCreditCurrency}.");
        sb.AppendLine($"Partes: {kyc.Parties.Count}. Sinais: {kyc.RiskSignals.Count}.");
        if (kyc.Score is not null)
            sb.AppendLine($"Score actual: {kyc.Score.Overall}/100 ({kyc.Score.Level}).");
        if (task.PartyId is Guid partyId)
            sb.AppendLine($"Foco na parte {partyId:N}.");
        sb.AppendLine($"Objectivo da task ({task.AgentType}): {goal}");
        return sb.ToString();
    }
}