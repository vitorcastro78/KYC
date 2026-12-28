using KYC.Infrastructure.LLM;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace KYC.Infrastructure.Health;

/// <summary>
/// Verifica se o LLM (harness CodeForge, endpoint OpenAI-compatible) está acessível via GET /models.
/// Degrada em vez de falhar: a inferência cai para heurísticas determinísticas quando indisponível.
/// </summary>
public sealed class LlmHealthCheck(IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var ok = await KycHarnessChat.IsReachableAsync(configuration, cancellationToken);
            return ok
                ? HealthCheckResult.Healthy("LLM (harness CodeForge) acessível.")
                : HealthCheckResult.Degraded("LLM /models indisponível; inferência em modo heurístico.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Degraded("LLM indisponível.", ex);
        }
    }
}