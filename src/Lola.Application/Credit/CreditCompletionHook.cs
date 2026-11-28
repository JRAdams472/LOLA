using Lola.Application.Applications;
using Lola.Application.Audit;
using Lola.Application.Pricing;
using Lola.Application.Vendors;

namespace Lola.Application.Credit;

/// Shared hook invoked at every vendor-order completion site
/// (in-band opportunistic, poll drain, webhook) — when the completed
/// order is kind=credit or kind=avm with a successful outcome, the
/// normalized report flows into the append-only stores and the doc
/// reconciliation write-path. Same discipline as the AUS hook.
public static class CreditCompletionHook
{
    public static async Task TryProcessAsync(VendorKind kind,
        string appId, string orderId, VendorResult result,
        string actor, ICreditReportStore creditStore,
        IAvmResultsStore avmStore, IApplicationRepository apps,
        ITenantAuditLog audit, IRateLockRepository locks,
        CancellationToken ct)
    {
        if (result.Outcome != "completed") return;
        if (kind == VendorKind.Credit)
            await ProcessCreditCompletion.Handle(appId, orderId,
                result.Report, actor, creditStore, apps, audit, locks, ct);
        else if (kind == VendorKind.Avm)
            await ProcessAvmCompletion.Handle(appId, orderId,
                result.Report, actor, avmStore, apps, audit, locks, ct);
    }
}
