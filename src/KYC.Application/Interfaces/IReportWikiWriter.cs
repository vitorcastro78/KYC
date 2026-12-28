namespace KYC.Application.Interfaces;

/// <summary>
/// Persists KYC report knowledge into the CodeForge harness project wiki.
/// </summary>
public interface IReportWikiWriter
{
    /// <summary>Upsert the case report into the harness project wiki.</summary>
    Task UpsertReportAsync(Guid kycCaseId, string markdownOrHtml, CancellationToken ct = default);

    /// <summary>Remove the case report document from the harness project wiki.</summary>
    Task ClearReportAsync(Guid kycCaseId, CancellationToken ct = default);
}
