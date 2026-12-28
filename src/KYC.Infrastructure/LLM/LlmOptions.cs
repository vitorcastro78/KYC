using Microsoft.Extensions.Configuration;

namespace KYC.Infrastructure.LLM;

/// <summary>Reads LLM runtime settings (model id served by the CodeForge harness / OpenAI-compatible endpoint).</summary>
internal static class LlmOptions
{
    public static string GetModel(IConfiguration configuration) =>
        configuration["LLM:Model"] ?? "qwen4-35b-a3b-gsq-rco-iq3_xxs";
}
