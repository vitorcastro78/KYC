using KYC.Application.Interfaces;
using KYC.Domain.Entities;
using KYC.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace KYC.Application.Services;

/// <summary>
/// Orquestrador determinístico do KYC agentic. Cria o <see cref="AgentRun"/> e o grafo de tasks
/// (estado, dependências), coordena a execução via <see cref="IAgentTaskExecutor"/>, aplica retries,
/// escala para revisão humana e recupera runs interrompidos. Não decide aprovação, rejeição, SAR
/// ou congelamento — esses ficam nos handlers humanos e no domínio. Após o run, o master encaminha
/// o caso para revisão humana (AM-05): o agente não decide, mas garante que um humano revê.
/// </summary>
public class AgentMaster(
    IAgentOrchestrationRepository orchestration,
    IKycCaseRepository cases,
    IAgentTaskExecutor executor,
    ILogger<AgentMaster> log,
    AgentMasterOptions? options = null)
{
    private const int ExecutionLoopGuard = 500;

    /// <summary>
    /// Cria (ou reutiliza, se já existir um run ativo) o run para o caso e trigger, e constrói o grafo de tasks.
    /// Idempotente: duas mensagens para o mesmo caso+trigger não duplicam o run.
    /// </summary>
    public async Task<AgentRun> CreateRunAsync(Guid caseId, AgentRunTrigger trigger, CancellationToken ct = default)
    {
        var existing = await orchestration.GetActiveRunByCaseAsync(caseId, trigger, ct);
        if (existing is not null)
        {
            log.LogInformation("AgentRun {RunId} já ativo para o caso {CaseId} (trigger {Trigger}).",
                existing.Id, caseId, trigger);
            return existing;
        }

        var run = AgentRun.Create(caseId, trigger);
        BuildTaskGraph(run);
        try
        {
            await orchestration.AddRunAsync(run, ct);
        }
        catch (ActiveRunConflictException)
        {
            // AM-07: corrida — outra criação criou o run ativo entre a verificação e o insert.
            // Recupera o run existente em vez de duplicar ou falhar.
            var winner = await orchestration.GetActiveRunByCaseAsync(caseId, trigger, ct);
            if (winner is not null)
            {
                log.LogInformation("Corrida de criação de run recuperada: run {RunId} ativo para o caso {CaseId}.",
                    winner.Id, caseId);
                return winner;
            }
            throw;
        }
        await AppendAuditAsync(caseId, "AgentRunStarted",
            $"Run {run.Id} criado (trigger {trigger}) com {run.Tasks.Count} tasks.", ct);
        log.LogInformation("AgentRun {RunId} criado para o caso {CaseId} com {Count} tasks.",
            run.Id, caseId, run.Tasks.Count);
        return run;
    }

    /// <summary>Executa as tasks do run respeitando dependências, com retries e escalação.</summary>
    public async Task<AgentRun> ExecuteRunAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await orchestration.GetRunWithTasksAsync(runId, ct)
                  ?? throw new KeyNotFoundException($"AgentRun {runId} não encontrado.");

        if (run.Status is AgentRunStatus.Completed or AgentRunStatus.CompletedWithFallback
                          or AgentRunStatus.Failed or AgentRunStatus.Cancelled
                          or AgentRunStatus.WaitingHuman)
        {
            log.LogInformation("AgentRun {RunId} já está em {Status}; nada a executar.", run.Id, run.Status);
            return run;
        }

        if (run.Status == AgentRunStatus.Pending)
        {
            run.Start();
            await orchestration.UpdateRunAsync(run, ct);
        }

        var guard = 0;
        while (true)
        {
            var ready = run.GetReadyTasks();
            if (ready.Count == 0)
                break;

            foreach (var task in ready)
                await RunTaskAsync(run, task, ct);

            if (++guard >= ExecutionLoopGuard)
            {
                log.LogWarning("Loop de execução do run {RunId} excedeu a proteção ({Guard}); a terminar.",
                    runId, ExecutionLoopGuard);
                break;
            }
        }

        var final = ComputeFinalStatus(run);
        run.Finalize(final);
        await orchestration.UpdateRunAsync(run, ct);

        if (final == AgentRunStatus.WaitingHuman)
            await AppendAuditAsync(run.KycCaseId, "AgentEscalated",
                $"Run {run.Id} escalado para revisão humana.", ct, run.PromptHash);
        else
            await AppendAuditAsync(run.KycCaseId, "AgentRunCompleted",
                $"Run {run.Id} concluído ({final}).", ct, run.PromptHash);

        // AM-05: o agente não decide, mas garante que um humano revê o caso (exceto Cancelled).
        if (final != AgentRunStatus.Cancelled)
            await RouteCaseToHumanReviewAsync(run, final, ct);

        log.LogInformation("AgentRun {RunId} finalizado em {Status}.", run.Id, final);
        return run;
    }

    /// <summary>Recupera runs Pending/Running interrompidos (ex.: após restart do consumer).</summary>
    public async Task<int> RecoverStuckRunsAsync(CancellationToken ct = default)
    {
        var runs = await orchestration.GetRecoverableRunsAsync(ct);
        foreach (var run in runs)
        {
            run.ResetRunningTasksForRecovery();
            await orchestration.UpdateRunAsync(run, ct);
            await ExecuteRunAsync(run.Id, ct);
        }
        return runs.Count;
    }

    private async Task RunTaskAsync(AgentRun run, AgentTask task, CancellationToken ct)
    {
        task.Start();
        await orchestration.UpdateRunAsync(run, ct);

        AgentTaskOutcome outcome;
        try
        {
            outcome = await executor.ExecuteAsync(task, ct);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Executor falhou para a task {TaskId} ({AgentType}).", task.Id, task.AgentType);
            outcome = AgentTaskOutcome.Fail(ex.Message, retryable: true);
        }

        // Fallback é opcional: se desativado, um outcome com fallback torna-se falha explícita (auditada).
        var fallbackEnabled = options?.FallbackEnabled ?? true;
        if (outcome.Success && outcome.FallbackUsed && !fallbackEnabled)
        {
            task.Fail("Fallback determinístico desativado (Agents:FallbackEnabled=false).", retryable: false);
            await AppendAuditAsync(run.KycCaseId, "AgentTaskFailed",
                $"Task {task.Id} ({task.AgentType}) falhou: fallback determinístico desativado por configuração.",
                ct, outcome.PromptHash ?? run.PromptHash);
            await orchestration.UpdateRunAsync(run, ct);
            return;
        }

        if (outcome.Success)
        {
            task.Succeed(outcome.OutputReference);
            // AM-08 / Art. 22: regista modelo/versão/prompt do agente no run.
            run.RecordModelInfo(outcome.ModelName, outcome.PromptHash, outcome.PolicyVersion, outcome.ScoringConfigVersion);
            if (outcome.FallbackUsed)
            {
                task.MarkFallbackUsed(outcome.FallbackReason);
                run.MarkFallbackUsed();
                await AppendAuditAsync(run.KycCaseId, "AgentFallbackUsed",
                    $"Task {task.Id} ({task.AgentType}) usou fallback determinístico: {outcome.FallbackReason}",
                    ct, outcome.PromptHash ?? run.PromptHash);
            }
            await AppendAuditAsync(run.KycCaseId, "AgentTaskCompleted",
                $"Task {task.Id} ({task.AgentType}) concluída (tentativa {task.Attempt + 1})." +
                AuditAnalysisSuffix(outcome.AnalysisSummary),
                ct, outcome.PromptHash ?? run.PromptHash);
        }
        else
        {
            task.Fail(outcome.Error ?? "Erro desconhecido", outcome.Retryable);
            await AppendAuditAsync(run.KycCaseId,
                task.Status == AgentTaskStatus.Escalated ? "AgentEscalated" : "AgentTaskFailed",
                $"Task {task.Id} ({task.AgentType}) falhou (tentativa {task.Attempt}): {outcome.Error}",
                ct, outcome.PromptHash ?? run.PromptHash);
        }

        await orchestration.UpdateRunAsync(run, ct);
    }

    private static AgentRunStatus ComputeFinalStatus(AgentRun run)
    {
        if (run.Tasks.Any(t => t.Status == AgentTaskStatus.Escalated))
            return AgentRunStatus.WaitingHuman;
        if (run.Tasks.Any(t => t.Status == AgentTaskStatus.Failed))
            return AgentRunStatus.Failed;
        if (run.Tasks.Any(t => t.Status is AgentTaskStatus.Pending or AgentTaskStatus.Running))
            return AgentRunStatus.Failed;
        return run.FallbackUsed ? AgentRunStatus.CompletedWithFallback : AgentRunStatus.Completed;
    }

    /// <summary>
    /// Grafo de tasks do plano: Intake → EntityResolution → {Screening, Documents, Identity}
    /// → RiskCompliance → Report → HumanReview. Screening por parte (paralelo) é fase 2.
    /// </summary>
    private static void BuildTaskGraph(AgentRun run)
    {
        var intake = run.AddTask(AgentType.Intake, Array.Empty<Guid>(), inputHash: "intake");
        var entity = run.AddTask(AgentType.EntityResolution, new[] { intake.Id }, inputHash: "entity-resolution");
        var screening = run.AddTask(AgentType.Screening, new[] { entity.Id }, inputHash: "screening");
        var documents = run.AddTask(AgentType.Documents, new[] { entity.Id }, inputHash: "documents");
        var identity = run.AddTask(AgentType.Identity, new[] { entity.Id }, inputHash: "identity");
        var risk = run.AddTask(AgentType.RiskCompliance,
            new[] { screening.Id, documents.Id, identity.Id }, inputHash: "risk-compliance");
        var report = run.AddTask(AgentType.Report, new[] { risk.Id }, inputHash: "report");
        run.AddTask(AgentType.HumanReview, new[] { report.Id }, inputHash: "human-review");
    }

    /// <summary>
    /// AM-05: encaminha o caso para revisão humana após o run (Completed/CompletedWithFallback/
    /// WaitingHuman/Failed). O agente não decide; garante que um humano revê. Não reabre casos já decididos.
    /// </summary>
    private async Task RouteCaseToHumanReviewAsync(AgentRun run, AgentRunStatus final, CancellationToken ct)
    {
        var kyc = await cases.GetByIdAsync(run.KycCaseId, ct);
        if (kyc is null)
            return;

        var reason = final switch
        {
            AgentRunStatus.WaitingHuman => "Run do agente escalado (retries esgotados); revisão humana necessária.",
            AgentRunStatus.Failed => "Run do agente falhou; revisão humana necessária.",
            _ => "Triagem do agente concluída; revisão humana necessária."
        };
        kyc.RouteToHumanReviewByAgent("AgentMaster", reason);
        await cases.UpdateAsync(kyc, ct);
    }

    private static string AuditAnalysisSuffix(string? summary) =>
        string.IsNullOrWhiteSpace(summary)
            ? string.Empty
            : $" Análise: {summary[..Math.Min(summary.Length, 300)]}";

    private async Task AppendAuditAsync(Guid caseId, string action, string details, CancellationToken ct, string? promptHash = null)
    {
        var kyc = await cases.GetByIdAsync(caseId, ct);
        if (kyc is null)
            return;
        kyc.AppendAudit(AuditEntry.Create(caseId, action, "AgentMaster", "Agent", details, promptHash));
        await cases.UpdateAsync(kyc, ct);
    }
}