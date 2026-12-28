using KYC.Application.Interfaces;
using Kortexio.CodeForge.Harness;
using Microsoft.Extensions.Configuration;

namespace KYC.Infrastructure.LLM;

/// <summary>
/// Persiste relatórios KYC na memória de projecto do harness CodeForge
/// (<c>.CodeForge/wiki/&lt;pageId&gt;.md</c>), substituindo o ContextMemory Global Wiki.
/// </summary>
public sealed class ReportWikiWriter(
    IConfiguration configuration,
    ILogger<ReportWikiWriter> log) : IReportWikiWriter
{
    public const string SourceId = "kyc:reports";

    public static string DocumentIdForCase(Guid kycCaseId) => $"kyc:report:{kycCaseId:N}";

    private string WorkspaceRoot =>
        configuration["Memory:WorkspaceRoot"] ?? "Data";

    public Task UpsertReportAsync(Guid kycCaseId, string markdownOrHtml, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(markdownOrHtml))
            return Task.CompletedTask;

        var pageId = DocumentIdForCase(kycCaseId);
        try
        {
            Memory.ProjectWikiWrite(WorkspaceRoot, pageId, $"KYC report {kycCaseId:N}", markdownOrHtml);
            log.LogInformation("Upserted KYC report {CaseId} to harness wiki ({PageId}).", kycCaseId, pageId);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Falha ao gravar relatório {CaseId} na memória do harness.", kycCaseId);
        }

        return Task.CompletedTask;
    }

    public Task ClearReportAsync(Guid kycCaseId, CancellationToken ct = default)
    {
        var pageId = DocumentIdForCase(kycCaseId);
        try
        {
            var path = Path.Combine(Memory.ProjectWikiDir(WorkspaceRoot), pageId + ".md");
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Falha ao limpar relatório {CaseId} da memória do harness.", kycCaseId);
        }

        return Task.CompletedTask;
    }
}