using Lola.Application.Applications;
using Lola.Application.Audit;
using Lola.Application.Errors;
using Lola.Application.Pricing;
using Lola.Domain.Applications;

namespace Lola.Application.Vendors;

/// Vendor-completion doc write-path (M26 P2) — the ONLY way vendor
/// results enter the application document. One call = ONE new
/// append-only version (invariant 6) carrying every write the
/// completion produced, attributed to the vendor-completion system
/// actor. Discipline mirrors operator corrections: catalog-validate
/// every path, patch, field-validate the whole doc, append, audit —
/// plus rate-freeze enforcement, which rejects the write with a
/// typed conflict when a lock covers the paths.
///
/// Actor string is fixed — events and audit rows attribute vendor
/// writes to the system, never to the officer who ordered.
public static class VendorDocWriter
{
    public const string SystemActor = "system:vendor-completion";

    private static readonly FieldCatalog Catalog = FieldCatalog.Current;

    /// Apply `writes` (path → value) to the application's current doc
    /// as one new version. Returns the new version number, or null
    /// when there is nothing to write. Throws Conflict on rate-frozen
    /// paths (the ticket's negative case — enforcement, never a
    /// silent skip).
    public static async Task<int?> ApplyAsync(
        string appId, IReadOnlyList<(string Path, string Value)> writes,
        IApplicationRepository apps, ITenantAuditLog audit,
        IRateLockRepository locks, CancellationToken ct)
    {
        if (writes.Count == 0) return null;
        var app = await apps.GetAsync(appId, ct)
            ?? throw DomainException.NotFound($"application '{appId}'");
        await RateFreeze.EnforceAsync(locks, appId,
            writes.Select(w => w.Path), ct);

        // Validation scope is the WRITES, not the whole doc: vendor
        // completions land on in-progress files by design (tri-merge
        // reconciliation exists precisely to fill an incomplete 1003),
        // so requiring every unrelated required field would defeat the
        // feature. Each written path must be catalog-known AND the
        // value must satisfy its spec — enum membership, decimal/int
        // parseability. Operator corrections keep whole-doc validation
        // because they only apply to already-valid submitted files.
        var doc = app.Doc;
        foreach (var (path, value) in writes)
        {
            var spec = Catalog.SpecFor(path)
                ?? throw DomainException.BadRequest(
                    $"unknown field path '{path}'");
            if (spec.Enum is { Count: > 0 } allowed
                && !allowed.Contains(value))
                throw DomainException.BadRequest(
                    $"value for '{path}' is not one of: "
                    + string.Join(", ", allowed));
            if (spec.Type is "decimal" or "int"
                && !decimal.TryParse(value, out _))
                throw DomainException.BadRequest(
                    $"value for '{path}' is not numeric");
            doc.Set(path, value);
        }

        var version = await apps.WriteVersionAsync(
            appId, doc, app.Status, SystemActor, submitted: true, ct);
        await audit.WriteAsync(SystemActor, "write", "application",
            appId, AuditFields.ForPaths(writes.Select(w => w.Path)),
            "vendor completion doc write", ct);
        return version;
    }
}
