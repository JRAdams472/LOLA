using Lola.Application.Credit;

namespace Lola.DataPlane;

/// Credit/AVM store (M26 P2, MPE-322): append-only `credit_reports` +
/// `avm_results` in the tenant file. Rows are never updated — a
/// re-order inserts the next row of the lineage. Merged tradelines and
/// raw report data are written here and ONLY here: they never cross
/// into events, logs, or posture DTOs (invariant 3).
public sealed class CreditRepository(TenantConnectionFactory factory)
    : TenantRepository(factory), ICreditReportStore, IAvmResultsStore
{
    private static string Now() => DateTimeOffset.UtcNow
        .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    public async Task<CreditReportRow> AddReportAsync(string appId,
        string? orderId, int bureausCount, int? scoreEquifax,
        int? scoreTransunion, int? scoreExperian, string? modelEquifax,
        string? modelTransunion, string? modelExperian,
        int? representativeScore, string? representativeModel,
        int lates30, int lates60, int lates90,
        string mergedJson, string? rawJson, string reportHash,
        string pullType, string actor, CancellationToken ct)
    {
        var id = $"cr-{Guid.NewGuid():N}";
        var created = Now();
        await ExecuteAsync(
            """
            INSERT INTO credit_reports
                (id, application_id, order_id, bureaus_count,
                 score_equifax, score_transunion, score_experian,
                 score_model_equifax, score_model_transunion,
                 score_model_experian,
                 representative_score, representative_model,
                 lates_30, lates_60, lates_90,
                 merged_json, raw_json, report_hash, pull_type,
                 created_utc, created_by)
            VALUES (@id, @appId, @orderId, @bureausCount,
                    @scoreEquifax, @scoreTransunion, @scoreExperian,
                    @modelEquifax, @modelTransunion, @modelExperian,
                    @representativeScore, @representativeModel,
                    @lates30, @lates60, @lates90,
                    @mergedJson, @rawJson, @reportHash,
                    @pullType,
                    @created, @actor)
            """,
            new
            {
                id,
                appId,
                orderId,
                bureausCount,
                scoreEquifax,
                scoreTransunion,
                scoreExperian,
                modelEquifax,
                modelTransunion,
                modelExperian,
                representativeScore,
                representativeModel,
                lates30,
                lates60,
                lates90,
                mergedJson,
                rawJson,
                reportHash,
                pullType,
                created,
                actor
            }, ct);
        return new CreditReportRow(id, appId, orderId, bureausCount,
            representativeScore, representativeModel, lates30, lates60,
            lates90, pullType, created, actor);
    }

    public async Task<IReadOnlyList<CreditReportRow>> ListReportsAsync(
        string appId, CancellationToken ct)
    {
        var rows = await QueryAsync<ReportRecord>(
            """
            SELECT id AS ReportId, application_id AS ApplicationId,
                   order_id AS OrderId, bureaus_count AS BureausCount,
                   representative_score AS RepresentativeScore,
                   representative_model AS RepresentativeModel,
                   lates_30 AS Lates30, lates_60 AS Lates60,
                   lates_90 AS Lates90, pull_type AS PullType,
                   created_utc AS CreatedUtc, created_by AS CreatedBy
            FROM credit_reports
            WHERE application_id=@appId
            ORDER BY created_utc DESC
            """,
            new { appId }, ct);
        return rows.Select(r => new CreditReportRow(r.ReportId,
            r.ApplicationId, r.OrderId, (int)r.BureausCount,
            r.RepresentativeScore is null ? null : (int)r.RepresentativeScore,
            r.RepresentativeModel, (int)r.Lates30, (int)r.Lates60,
            (int)r.Lates90, r.PullType, r.CreatedUtc, r.CreatedBy)).ToList();
    }

    public async Task<AvmResultRow> AddResultAsync(string appId,
        string? orderId, decimal? value, decimal? confidence,
        decimal? fsd, string? valuationDate, string? model,
        string? rawJson, string resultHash, string actor,
        CancellationToken ct)
    {
        var id = $"avm-{Guid.NewGuid():N}";
        var created = Now();
        await ExecuteAsync(
            """
            INSERT INTO avm_results
                (id, application_id, order_id, value, confidence, fsd,
                 valuation_date, model, raw_json, result_hash,
                 created_utc, created_by)
            VALUES (@id, @appId, @orderId, @value, @confidence, @fsd,
                    @valuationDate, @model, @rawJson, @resultHash,
                    @created, @actor)
            """,
            new
            {
                id,
                appId,
                orderId,
                value,
                confidence,
                fsd,
                valuationDate,
                model,
                rawJson,
                resultHash,
                created,
                actor
            }, ct);
        return new AvmResultRow(id, appId, orderId, value, confidence,
            valuationDate, model, created, actor);
    }

    public async Task<string?> GetLatestMergedJsonAsync(string appId,
        CancellationToken ct)
    {
        var rows = await QueryAsync<string>(
            """
            SELECT merged_json FROM credit_reports
            WHERE application_id=@appId
            ORDER BY created_utc DESC LIMIT 1
            """,
            new { appId }, ct);
        return rows.FirstOrDefault();
    }

    public async Task<IReadOnlyList<AvmResultRow>> ListResultsAsync(
        string appId, CancellationToken ct)
    {
        var rows = await QueryAsync<AvmRecord>(
            """
            SELECT id AS ResultId, application_id AS ApplicationId,
                   order_id AS OrderId, value AS Value,
                   confidence AS Confidence,
                   valuation_date AS ValuationDate, model AS Model,
                   created_utc AS CreatedUtc, created_by AS CreatedBy
            FROM avm_results
            WHERE application_id=@appId
            ORDER BY created_utc DESC
            """,
            new { appId }, ct);
        return rows.Select(r => new AvmResultRow(r.ResultId,
            r.ApplicationId, r.OrderId,
            r.Value is null ? null : (decimal)r.Value,
            r.Confidence is null ? null : (decimal)r.Confidence,
            r.ValuationDate, r.Model, r.CreatedUtc, r.CreatedBy)).ToList();
    }

    // SQLite INTEGER arrives Int64; REAL arrives double — the M24
    // lesson, mirrored from the other repositories.
    private sealed record ReportRecord(
        string ReportId, string ApplicationId, string? OrderId,
        long BureausCount, long? RepresentativeScore,
        string? RepresentativeModel, long Lates30, long Lates60,
        long Lates90, string PullType, string CreatedUtc, string CreatedBy);

    private sealed record AvmRecord(
        string ResultId, string ApplicationId, string? OrderId,
        double? Value, double? Confidence, string? ValuationDate,
        string? Model, string CreatedUtc, string CreatedBy);
}
