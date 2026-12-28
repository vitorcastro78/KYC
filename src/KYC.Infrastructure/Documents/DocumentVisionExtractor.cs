using System.Text.Json.Nodes;
using KYC.Infrastructure.LLM;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace KYC.Infrastructure.Documents;

public sealed class DocumentVisionExtractor(
    IConfiguration configuration,
    ILogger<DocumentVisionExtractor> logger)
{
    public async Task<string> ExtractTextFromImageAsync(byte[] imageBytes, string mimeType, CancellationToken ct = default)
    {
        if (!await KycHarnessChat.IsReachableAsync(configuration, ct))
        {
            logger.LogWarning("LLM indisponível para OCR de imagem.");
            return string.Empty;
        }

        var timeoutSeconds = Math.Clamp(configuration.GetValue("LLM:DocumentExtractionTimeoutSeconds", 120), 30, 600);
        var base64 = Convert.ToBase64String(imageBytes);
        var messages = new JsonArray
        {
            KycHarnessChat.VisionUserMessage(
                "Extrai todo o texto desta página de documento KYC, preservando números (NIF, IBAN). Responde só com o texto.",
                base64,
                string.IsNullOrWhiteSpace(mimeType) ? "image/png" : mimeType)
        };

        try
        {
            return (await KycHarnessChat.ChatAsync(configuration, messages, timeoutSeconds, ct).ConfigureAwait(false)).Trim();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha OCR visão via LLM OpenAI-compatible.");
            return string.Empty;
        }
    }
}