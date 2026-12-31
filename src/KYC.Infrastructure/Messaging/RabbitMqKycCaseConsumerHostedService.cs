using KYC.Application.Cases;
using KYC.Application.Interfaces;
using KYC.Application.Services;
using KYC.Domain.Enums;
using KYC.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text;
using System.Text.Json;

namespace KYC.Infrastructure.Messaging;

public sealed class RabbitMqKycCaseConsumerHostedService(
    IConfiguration configuration,
    IServiceScopeFactory scopeFactory,
    ILogger<RabbitMqKycCaseConsumerHostedService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // AM-06: recupera runs Pending/Running interrompidos no arranque (provider RabbitMq).
        if (configuration.GetValue("Agents:Enabled", false))
            await RecoverStuckRunsAsync(stoppingToken);

        var cs = configuration["KYC_RABBITMQ_CONNECTION"] ?? configuration["RabbitMq:ConnectionString"];
        if (string.IsNullOrWhiteSpace(cs))
        {
            log.LogInformation("RabbitMQ not configured; consumer idle.");
            return;
        }

        var factory = new ConnectionFactory { Uri = new Uri(cs) };
        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        foreach (var queue in new[] { "kyc-case-started", "kyc-case-rescreen" })
        {
            await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
                cancellationToken: stoppingToken);
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, ea) =>
            {
                try
                {
                    var json = Encoding.UTF8.GetString(ea.Body.ToArray());
                    var msg = JsonSerializer.Deserialize<CasePipelineMessage>(json,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (msg is null || msg.CaseId == Guid.Empty)
                        return;

                    await using var scope = scopeFactory.CreateAsyncScope();
                    var isRescreen = string.Equals(msg.Kind, "rescreen", StringComparison.OrdinalIgnoreCase);
                    if (configuration.GetValue("Agents:Enabled", false))
                    {
                        // 1) Pipeline determinístico: produz os artefactos de compliance (sinais,
                        //    score, relatório, progresso) e conclui o caso — a UI navega para o
                        //    caso quando o relatório existe (kyc_reports) e a barra usa o progresso.
                        // 2) Orquestração agentic: análise por task via harness + garantia de
                        //    revisão humana (AM-05). Corre depois do pipeline porque o run do
                        //    agente encaminha o caso (UnderReview) e as transições de conclusão
                        //    do pipeline exigem InProgress. Falha da orquestração não fica o caso
                        //    preso: os artefactos já foram finalizados (pipeline = rollback).
                        var runner = scope.ServiceProvider.GetRequiredService<IKycCasePipelineRunner>();
                        if (isRescreen)
                            await runner.RunRescreenAsync(msg.CaseId, msg.ActorId ?? "System", stoppingToken);
                        else
                            await runner.RunCaseStartedAsync(msg.CaseId, stoppingToken);

                        try
                        {
                            var master = scope.ServiceProvider.GetRequiredService<AgentMaster>();
                            var trigger = isRescreen
                                ? AgentRunTrigger.Rescreen
                                : AgentRunTrigger.CaseStarted;
                            var run = await master.CreateRunAsync(msg.CaseId, trigger, stoppingToken);
                            await master.ExecuteRunAsync(run.Id, stoppingToken);
                        }
                        catch (Exception ex)
                        {
                            log.LogError(ex,
                                "Orquestração agentic falhou para o caso {CaseId}; triagem finalizada pelo pipeline determinístico.",
                                msg.CaseId);
                        }
                    }
                    else
                    {
                        var runner = scope.ServiceProvider.GetRequiredService<IKycCasePipelineRunner>();
                        if (isRescreen)
                            await runner.RunRescreenAsync(msg.CaseId, msg.ActorId ?? "System", stoppingToken);
                        else
                            await runner.RunCaseStartedAsync(msg.CaseId, stoppingToken);
                    }

                    await channel.BasicAckAsync(ea.DeliveryTag, false, stoppingToken);
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "Failed processing RabbitMQ message.");
                    await channel.BasicNackAsync(ea.DeliveryTag, false, true, stoppingToken);
                }
            };
            await channel.BasicConsumeAsync(queue, autoAck: false, consumer, stoppingToken);
        }

        await Task.Delay(Timeout.Infinite, stoppingToken);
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
                log.LogInformation("Recovery de agentes (RabbitMq): {Count} run(s) reexecutados.", count);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Recovery de agent runs falhou.");
        }
    }
}
