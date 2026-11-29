namespace Lola.Application.Credit;

/// Tenant-file stores for append-only credit reports + AVM results
/// (M26). Merged tradelines and raw bureau responses are PII-bearing
/// and never leave the tenant boundary — the store is the boundary.
public interface ICreditReportStore
{
    Task<CreditReportRow> AddReportAsync(string appId, string? orderId,
        int bureausCount, int? scoreEquifax, int? scoreTransunion,
        int? scoreExperian, string? modelEquifax, string? modelTransunion,
        string? modelExperian, int? representativeScore,
        string? representativeModel, int lates30, int lates60, int lates90,
        string mergedJson, string? rawJson, string reportHash,
        string pullType, string actor, CancellationToken ct);

    Task<IReadOnlyList<CreditReportRow>> ListReportsAsync(string appId,
        CancellationToken ct);

    /// Latest report's merged JSON — staff posture rendering only;
    /// never leaves the API boundary unauthenticated, never logged.
    Task<string?> GetLatestMergedJsonAsync(string appId,
        CancellationToken ct);
}

public interface IAvmResultsStore
{
    Task<AvmResultRow> AddResultAsync(string appId, string? orderId,
        decimal? value, decimal? confidence, decimal? fsd,
        string? valuationDate, string? model, string? rawJson,
        string resultHash, string actor, CancellationToken ct);

    Task<IReadOnlyList<AvmResultRow>> ListResultsAsync(string appId,
        CancellationToken ct);
}

public sealed record CreditReportRow(
    string ReportId, string ApplicationId, string? OrderId,
    int BureausCount, int? RepresentativeScore,
    string? RepresentativeModel, int Lates30, int Lates60, int Lates90,
    string PullType, string CreatedUtc, string CreatedBy);

public sealed record AvmResultRow(
    string ResultId, string ApplicationId, string? OrderId,
    decimal? Value, decimal? Confidence, string? ValuationDate,
    string? Model, string CreatedUtc, string CreatedBy);
