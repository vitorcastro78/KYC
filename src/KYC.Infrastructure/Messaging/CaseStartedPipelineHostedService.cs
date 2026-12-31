using KYC.Application.Interfaces;
using KYC.Application.Services;
using KYC.Domain.Enums;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KYC.Infrastructure.Messaging;

/// <summary>
/// Processa casos iniciados enfileirados em memória (desenvolvimento / single-node).
/// O pipeline determinístico (<see cref="IKycCasePipelineRunner"/>) corre sempre — produz os
/// artefactos base e reporta progresso; com <c>Agents:Enabled</c> a orquestração agentic
/// (<see cref="AgentMaster"/>) corre depois e os handlers especializados são idempotentes
/// (não duplicam artefactos). O flag ON não salta o pipeline.
/// </summary>
public sealed class CaseStartedPipelineHostedService(
    InMemoryCaseStartedQueue queue,
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<CaseStartedPipelineHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Processador in-memory de pipeline KYC iniciado.");

        if (configuration.GetValue("Agents:Enabled", false))
            await RecoverStuckRunsAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            CaseStartedWork work;
            try
            {
                work = await queue.Reader.ReadAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();

                // Pipeline determinístico primeiro (artefactos base + progresso/notificações);
                // com Agents:Enabled a orquestração agentic corre depois — os handlers são
                // idempotentes e não duplicam artefactos.
                var runner = scope.ServiceProvider.GetRequiredService<IKycCasePipelineRunner>();
                if (work.Kind == CasePipelineKind.Rescreen)
                    await runner.RunRescreenAsync(work.CaseId, work.ActorId, stoppingToken).ConfigureAwait(false);
                else
                    await runner.RunCaseStartedAsync(work.CaseId, stoppingToken).ConfigureAwait(false);

                if (configuration.GetValue("Agents:Enabled", false))
                {
                    var master = scope.ServiceProvider.GetRequiredService<AgentMaster>();
                    var trigger = work.Kind == CasePipelineKind.Rescreen
                        ? AgentRunTrigger.Rescreen
                        : AgentRunTrigger.CaseStarted;
                    var run = await master.CreateRunAsync(work.CaseId, trigger, stoppingToken).ConfigureAwait(false);
                    await master.ExecuteRunAsync(run.Id, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Falha ao executar o pipeline para o caso {CaseId}", work.CaseId);
                try
                {
                    await using var errorScope = scopeFactory.CreateAsyncScope();
                    var notifier = errorScope.ServiceProvider.GetRequiredService<IKycCaseRealtimeNotifier>();
                    await notifier.NotifyScanProgressAsync(
                        work.CaseId,
                        "Erro na triagem",
                        0,
                        stoppingToken).ConfigureAwait(false);
                }
                catch (Exception notifyEx)
                {
                    logger.LogWarning(notifyEx, "Não foi possível notificar erro de triagem para o caso {CaseId}", work.CaseId);
                }
            }
        }
    }

    /// <summary>Recovery: reexecuta AgentRuns interrompidos (ex.: após restart do consumer).</summary>
    private async Task RecoverStuckRunsAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var master = scope.ServiceProvider.GetRequiredService<AgentMaster>();
            var count = await master.RecoverStuckRunsAsync(ct);
            if (count > 0)
                logger.LogInformation("Recovery de agentes: {Count} run(s) reexecutados.", count);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Recovery de agent runs falhou.");
        }
    }
}