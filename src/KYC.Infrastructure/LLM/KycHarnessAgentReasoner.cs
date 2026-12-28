using System.Text.Json.Nodes;
using KYC.Application.Interfaces;
using KYC.Infrastructure.LLM;
using Microsoft.Extensions.Configuration;

namespace KYC.Infrastructure.LLM;

/// <summary>Raciocínio LLM dos agentes via o harness CodeForge (<see cref="KycHarnessChat"/>).</summary>
public sealed class KycHarnessAgentReasoner(IConfiguration configuration) : IKycAgentReasoner
{
    private const int ReasonTimeoutSeconds = 90;

    public async Task<string> ReasonAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        if (!await KycHarnessChat.IsReachableAsync(configuration, ct))
            return string.Empty;

        var messages = new JsonArray
        {
            KycHarnessChat.TextMessage("system", systemPrompt),
            KycHarnessChat.TextMessage("user", userPrompt)
        };

        try
        {
            return await KycHarnessChat.ChatAsync(configuration, messages, ReasonTimeoutSeconds, ct);
        }
        catch
        {
            return string.Empty;
        }
    }

    public Task<bool> IsAvailableAsync(CancellationToken ct = default) =>
        KycHarnessChat.IsReachableAsync(configuration, ct);
}