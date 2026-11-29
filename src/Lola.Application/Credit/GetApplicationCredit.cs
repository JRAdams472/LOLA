using System.Text.Json;
using Lola.Application.Admin;
using Lola.Application.Applications;
using Lola.Application.Errors;
using Lola.Application.Security;

namespace Lola.Application.Credit;

/// GET …/applications/{id}/credit (M26 P2) — credit posture read:
/// latest merged report summary + append-only lineage. Counts and
/// scores only — merged tradelines NEVER leave this surface
/// (invariant 3; the officer detail view is a P3 concern with its
/// own masking discipline). Staff-facing at both layers.
public sealed record GetApplicationCreditQuery(
    string TenantId, string AppId, string ActorId, ActorScope Scope);

public static class GetApplicationCreditHandler
{
    public static async Task<CreditReportDto> Handle(
        GetApplicationCreditQuery q, IApplicationRepository apps,
        ICreditReportStore store, CancellationToken ct)
    {
        AdminGuards.RequireTenant(q.TenantId);
        if (q.Scope != ActorScope.Staff)
            throw DomainException.Forbidden("credit posture is staff-facing");
        await UpdateDraftHandler.RequireAppAsync(
            apps, q.AppId, q.ActorId, ActorScope.Staff, ct);

        var rows = await store.ListReportsAsync(q.AppId, ct);
        var latest = rows.Count > 0 ? rows[0] : null;

        // Staff rendering detail (M26 P3): per-bureau scores with model
        // tags + merged tradelines with bureau lineage. Account
        // identifiers are masked at the SOURCE — the normalized model
        // never carries full account numbers, so masking here is
        // structural (invariant 8), not a display choice.
        IReadOnlyList<BureauScoreDto> scores = [];
        IReadOnlyList<MergedTradelineDto> tradelines = [];
        if (latest is not null)
        {
            var mergedJson = await store.GetLatestMergedJsonAsync(
                q.AppId, ct);
            if (mergedJson is not null)
            {
                using var parsed = JsonDocument.Parse(mergedJson);
                var root = parsed.RootElement;
                if (root.TryGetProperty("scores", out var ss))
                    scores = ss.EnumerateArray().Select(s =>
                        new BureauScoreDto(
                            s.GetProperty("bureau").GetString() ?? "",
                            s.TryGetProperty("score", out var sc)
                                && sc.ValueKind != JsonValueKind.Null
                                ? sc.GetInt32() : null,
                            s.TryGetProperty("model", out var m)
                                && m.ValueKind != JsonValueKind.Null
                                ? m.GetString() : null)).ToList();
                if (root.TryGetProperty("tradelines", out var ts))
                    tradelines = ts.EnumerateArray().Select(t =>
                    {
                        var bureaus = t.TryGetProperty("bureaus", out var bs)
                            ? bs.EnumerateArray()
                                .Select(b => b.GetString() ?? "")
                                .Where(b => b.Length > 0).ToList()
                            : [];
                        int lates30 = 0, lates60 = 0, lates90 = 0;
                        if (t.TryGetProperty("lates", out var ls))
                            foreach (var l in ls.EnumerateArray())
                            {
                                var sev = l.TryGetProperty("severity", out var sv)
                                    ? sv.GetInt32() : 0;
                                if (sev >= 30) lates30++;
                                if (sev >= 60) lates60++;
                                if (sev >= 90) lates90++;
                            }
                        return new MergedTradelineDto(
                            t.TryGetProperty("Creditor", out var cr)
                                ? cr.GetString() ?? "" : "",
                            t.TryGetProperty("AccountMask", out var am)
                                && am.ValueKind != JsonValueKind.Null
                                ? am.GetString() : null,
                            t.TryGetProperty("Type", out var ty)
                                ? ty.GetString() ?? "" : "",
                            t.TryGetProperty("Balance", out var ba)
                                && ba.ValueKind != JsonValueKind.Null
                                ? ba.GetDecimal() : null,
                            t.TryGetProperty("MonthlyPayment", out var mp)
                                && mp.ValueKind != JsonValueKind.Null
                                ? mp.GetDecimal() : null,
                            t.TryGetProperty("Status", out var st)
                                && st.ValueKind != JsonValueKind.Null
                                ? st.GetString() : null,
                            bureaus,
                            // merge status derives from lineage: a
                            // tradeline multiple bureaus agree on vs
                            // one only a single bureau reports.
                            bureaus.Count > 1 ? "merged" : "single_bureau",
                            lates30, lates60, lates90);
                    }).ToList();
            }
        }

        return new CreditReportDto(
            latest is null ? null : new CreditSummary(
                latest.ReportId, latest.BureausCount,
                latest.RepresentativeScore, latest.RepresentativeModel,
                latest.Lates30, latest.Lates60, latest.Lates90,
                latest.PullType, latest.CreatedUtc),
            rows.Select(r => new CreditLineageEntry(r.ReportId,
                r.BureausCount, r.RepresentativeScore,
                r.RepresentativeModel, r.PullType, r.CreatedUtc)).ToList(),
            scores, tradelines);
    }
}

public sealed record BureauScoreDto(
    string Bureau, int? Score, string? Model);

public sealed record MergedTradelineDto(
    string Creditor, string? AccountMask, string Type,
    decimal? Balance, decimal? MonthlyPayment, string? Status,
    IReadOnlyList<string> Bureaus, string MergeStatus,
    int Lates30, int Lates60, int Lates90);

public sealed record CreditReportDto(
    CreditSummary? Latest, IReadOnlyList<CreditLineageEntry> Lineage,
    IReadOnlyList<BureauScoreDto> Scores,
    IReadOnlyList<MergedTradelineDto> Tradelines);

public sealed record CreditSummary(
    string ReportId, int BureausCount, int? RepresentativeScore,
    string? RepresentativeModel, int Lates30, int Lates60, int Lates90,
    string PullType, string CreatedUtc);

public sealed record CreditLineageEntry(
    string ReportId, int BureausCount, int? RepresentativeScore,
    string? RepresentativeModel, string PullType, string CreatedUtc);
