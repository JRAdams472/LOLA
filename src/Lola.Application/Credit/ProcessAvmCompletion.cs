using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Lola.Application.Applications;
using Lola.Application.Audit;
using Lola.Application.Pricing;
using Lola.Application.Vendors;

namespace Lola.Application.Credit;

/// AVM completion processor (M26 P2) — normalize the valuation into
/// ONE append-only `avm_results` row plus ONE append-only doc version
/// carrying the catalog avm.* fields, through the same vendor
/// write-path discipline as credit (rate-freeze enforced, invariant
/// 6). Missing/invalid values degrade to absent writes, never
/// invented numbers.
public static class ProcessAvmCompletion
{
    public static async Task<string?> Handle(
        string appId, string orderId, JsonObject report, string actor,
        IAvmResultsStore store, IApplicationRepository apps,
        ITenantAuditLog audit, IRateLockRepository locks,
        CancellationToken ct)
    {
        var value = report["value"]?.GetValue<decimal?>();
        if (value is null) return null;
        var confidence = report["confidence"]?.GetValue<decimal?>();
        var fsd = report["fsd"]?.GetValue<decimal?>();
        var valuationDate = report["valuationDate"]?.GetValue<string>();
        var model = report["model"]?.GetValue<string>();

        var hash = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(report.ToJsonString())))
            .ToLowerInvariant();
        var row = await store.AddResultAsync(appId, orderId, value,
            confidence, fsd, valuationDate, model,
            report.ToJsonString(), hash, actor, ct);

        var writes = new List<(string Path, string Value)>
        {
            ("avm.value", value.Value.ToString("0.##",
                System.Globalization.CultureInfo.InvariantCulture)),
        };
        if (confidence is { } conf)
            writes.Add(("avm.confidence", conf.ToString("0.##",
                System.Globalization.CultureInfo.InvariantCulture)));
        if (model is not null)
            writes.Add(("avm.model", model));
        if (valuationDate is not null)
            writes.Add(("avm.valuation_date", valuationDate));

        await VendorDocWriter.ApplyAsync(appId, writes, apps, audit,
            locks, ct);
        return row.ResultId;
    }
}
