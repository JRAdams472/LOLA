using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Lola.Application.Applications;
using Lola.Application.Audit;
using Lola.Application.Pricing;
using Lola.Application.Vendors;
using Lola.Domain.Applications;
using Lola.Domain.Credit;

namespace Lola.Application.Credit;

/// Credit completion processor (M26 P2) — invoked from the vendor-
/// completion flow when a kind=credit order lands. The report is the
/// canonical per-bureau shape (the stub IS that shape; real adapters
/// normalize MISMO wire XML into it). Pipeline:
///
/// 1. Hydrate bureau files → `TriMergeMerger.Merge` — merge rules are
///    the P1 domain engine, never re-implemented here.
/// 2. Persist ONE append-only `credit_reports` row — per-bureau score
///    lineage with model tags, queryable late columns, merged output +
///    raw report confined to the tenant file.
/// 3. Reconcile liabilities — enumerate `liability[i]` doc entries,
///    run `LiabilityReconciler`, compose writes with the late-count
///    normalization, and apply them as ONE append-only doc version
///    through `VendorDocWriter` (rate-freeze enforced, catalog-
///    validated, audit-attributed — invariant 6).
///
/// Events carry counts only; tradeline data never leaves the tenant
/// boundary (invariant 3).
public static class ProcessCreditCompletion
{
    private static readonly Regex LiabilityPath = new(
        @"^liability\[(\d+)\]\.(\w+)$", RegexOptions.Compiled);

    public static async Task<string?> Handle(
        string appId, string orderId, JsonObject report, string actor,
        ICreditReportStore store, IApplicationRepository apps,
        ITenantAuditLog audit, IRateLockRepository locks,
        CancellationToken ct)
    {
        var files = HydrateBureaus(report);
        if (files.Count == 0) return null;
        var merged = TriMergeMerger.Merge(files);

        int? Score(string bureau) => files
            .FirstOrDefault(f => f.Bureau == bureau)?.Score;
        string? Model(string bureau) => files
            .FirstOrDefault(f => f.Bureau == bureau)?.ScoreModel;

        var mergedJson = JsonSerializer.Serialize(new
        {
            scores = merged.Scores.Select(s => new
            { bureau = s.Bureau, score = s.Score, model = s.Model }),
            merged.RepresentativeScore,
            merged.RepresentativeModel,
            tradelines = merged.Tradelines.Select(t => new
            {
                t.Creditor,
                t.AccountMask,
                t.Type,
                t.Balance,
                t.MonthlyPayment,
                t.Status,
                t.LastReportedDate,
                bureaus = t.Bureaus,
                lates = t.Lates.Select(l => new
                { month = l.Month, severity = l.Severity }),
            }),
            lates = new
            { l30 = merged.Lates30, l60 = merged.Lates60, l90 = merged.Lates90 },
        });
        var reportHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(mergedJson)))
            .ToLowerInvariant();

        var row = await store.AddReportAsync(appId, orderId,
            files.Count, Score("equifax"), Score("transunion"),
            Score("experian"), Model("equifax"), Model("transunion"),
            Model("experian"), merged.RepresentativeScore,
            merged.RepresentativeModel, merged.Lates30, merged.Lates60,
            merged.Lates90, mergedJson, report.ToJsonString(),
            reportHash,
            // MPE-324: the normalized report states what product was
            // pulled — adapters stamp it at the boundary (real vendor
            // reports carry inquiry/product metadata). Absent means
            // the vendor didn't say, honestly 'unknown'.
            report["pullType"]?.GetValue<string>() ?? "unknown",
            actor, ct);

        // —— liability reconciliation into the doc ————————————————
        var app = await apps.GetAsync(appId, ct);
        if (app is null) return row.ReportId;
        var existing = EnumerateLiabilities(app.Doc);
        var reconcileWrites = LiabilityReconciler.Reconcile(
            existing, merged.Tradelines);
        var lateWrites = LiabilityReconciler.LateWrites(
            merged.Lates30, merged.Lates60, merged.Lates90);
        var writes = reconcileWrites
            .Select(w => (w.Path, w.Value))
            .Concat(lateWrites.Select(w => (w.Path, w.Value)))
            .ToList();
        await VendorDocWriter.ApplyAsync(appId, writes, apps, audit,
            locks, ct);
        return row.ReportId;
    }

    /// Hydrate canonical per-bureau JSON into domain bureau files.
    /// Malformed members degrade to absent values, never throws —
    /// the shape is adapter-normalized, but completion never trusts
    /// structure blindly.
    internal static IReadOnlyList<BureauFile> HydrateBureaus(
        JsonObject report)
    {
        if (report["bureaus"] is not JsonArray arr) return [];
        var files = new List<BureauFile>();
        foreach (var node in arr)
        {
            if (node is not JsonObject b) continue;
            var tradelines = new List<BureauTradeline>();
            if (b["tradelines"] is JsonArray tls)
            {
                foreach (var tlNode in tls)
                {
                    if (tlNode is not JsonObject t) continue;
                    var lates = new List<LateEvent>();
                    if (t["lates"] is JsonArray la)
                    {
                        foreach (var ln in la)
                        {
                            if (ln is not JsonObject le) continue;
                            var month = le["month"]?.GetValue<string>();
                            var sev = le["severity"]?.GetValue<int>() ?? 0;
                            if (month is not null && sev > 0)
                                lates.Add(new LateEvent(month, sev));
                        }
                    }
                    tradelines.Add(new BureauTradeline(
                        t["creditor"]?.GetValue<string>() ?? "UNKNOWN",
                        t["accountMask"]?.GetValue<string>(),
                        t["type"]?.GetValue<string>() ?? "other",
                        null,
                        t["balance"]?.GetValue<decimal>(),
                        t["monthlyPayment"]?.GetValue<decimal>(),
                        t["status"]?.GetValue<string>(),
                        t["reportedDate"]?.GetValue<string>(),
                        lates));
                }
            }
            files.Add(new BureauFile(
                b["bureau"]?.GetValue<string>()?.ToLowerInvariant()
                    ?? "unknown",
                b["score"]?.GetValue<int?>(),
                b["scoreModel"]?.GetValue<string>(),
                tradelines));
        }
        return files;
    }

    /// Enumerate borrower-entered liabilities from the flat doc —
    /// grouped by index, in index order.
    internal static IReadOnlyList<LiabilityReconciler.DocLiability>
        EnumerateLiabilities(ApplicationDocument doc)
    {
        var byIndex = new SortedDictionary<int, Dictionary<string, string>>();
        foreach (var (path, node) in doc.Leaves())
        {
            var m = LiabilityPath.Match(path);
            if (!m.Success) continue;
            var index = int.Parse(m.Groups[1].Value);
            var field = m.Groups[2].Value;
            if (!byIndex.TryGetValue(index, out var fields))
                byIndex[index] = fields = [];
            if (node is JsonValue v && v.TryGetValue<string>(out var s))
                fields[field] = s;
        }
        return byIndex.Select(kv =>
        {
            var f = kv.Value;
            return new LiabilityReconciler.DocLiability(
                kv.Key,
                f.GetValueOrDefault("liability_type"),
                f.GetValueOrDefault("creditor"),
                f.GetValueOrDefault("account_number"),
                TryDec(f.GetValueOrDefault("monthly_payment")),
                TryDec(f.GetValueOrDefault("balance")));
        }).ToList();
    }

    private static decimal? TryDec(string? raw)
        => decimal.TryParse(raw, out var v) ? v : null;
}
