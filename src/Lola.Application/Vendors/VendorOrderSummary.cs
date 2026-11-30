using System.Text.Json.Nodes;

namespace Lola.Application.Vendors;

/// Normalized one-line summaries for the officer Steps surface
/// (MPE-229) — the report's decision-grade fields rendered as text.
/// The report envelope carries no PII-tagged members; the summary
/// picks only the outcome fields officers scan for.
public static class VendorOrderSummary
{
    /// `report` is the `report` member of the stored result envelope
    /// ({outcome, failure_reason, report}). Null report → status
    /// vocabulary only.
    public static string? Summarize(VendorKind kind, JsonObject? report)
    {
        if (report is null) return null;
        string? Str(string key) =>
            report[key]?.GetValue<string>() is { Length: > 0 } v
                ? v : null;
        long? Num(string key)
        {
            try { return report[key]?.GetValue<long>(); }
            catch { }
            try { return report[key]?.GetValue<int>(); }
            catch { }
            try
            {
                return report[key]?.GetValue<decimal>() is { } d
                    ? (long)d : null;
            }
            catch { return null; }
        }
        bool? Bool(string key)
        {
            try { return report[key]?.GetValue<bool>(); }
            catch { return null; }
        }
        long? NodeNum(JsonNode? node)
        {
            if (node is null) return null;
            try { return node.GetValue<int>(); }
            catch { }
            try { return node.GetValue<long>(); }
            catch { }
            try { return (long)node.GetValue<decimal>(); }
            catch { return null; }
        }
        // Canonical tri-merge reports carry per-bureau scores, not a
        // pre-computed top-level decision score. Mirror the domain
        // representative-score rule (middle of three, lower of two,
        // sole of one) while accepting legacy/vendor-precomputed
        // fields when an adapter supplies them.
        long? CreditScore()
        {
            var direct = NodeNum(report["decisionScore"])
                ?? NodeNum(report["representativeScore"]);
            if (direct is not null) return direct;
            if (report["bureaus"] is not JsonArray arr) return null;
            var scores = arr
                .Select(n => n is JsonObject b ? NodeNum(b["score"]) : null)
                .Where(s => s is not null)
                .Select(s => s!.Value)
                .Order()
                .ToList();
            return scores.Count switch
            {
                0 => null,
                1 => scores[0],
                2 => scores[0],
                _ => scores[1],
            };
        }
        return kind switch
        {
            VendorKind.Credit =>
                $"score {CreditScore()?.ToString() ?? "—"} · " +
                $"{(report["bureaus"] is JsonArray b ? b.Count : 0)} bureaus",
            VendorKind.Voe =>
                $"employment {Str("employmentStatus") ?? "—"} · " +
                $"{Num("tenureMonths")?.ToString() ?? "—"}mo tenure",
            VendorKind.Voi =>
                $"{(Num("annualizedBaseIncome") is { } i
                    ? $"${i:N0}/yr" : "income")} " +
                (Bool("incomeVerified") == true ? "verified" : "unverified"),
            VendorKind.Flood =>
                $"zone {Str("floodZone") ?? "—"} · " +
                (Bool("insuranceRequired") == true
                    ? "insurance required" : "no insurance required"),
            VendorKind.Fraud =>
                $"{(Bool("ofacMatch") == true ? "OFAC match"
                    : "OFAC clear")} · " +
                $"identity {Num("identityScore")?.ToString() ?? "—"}",
            VendorKind.Aus =>
                $"{Str("recommendation") ?? "—"} · " +
                $"{Str("riskClassification") ?? "—"} risk",
            _ => Str("status")
        };
    }
}
