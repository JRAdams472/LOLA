using Lola.Application.Admin;
using Lola.Application.Applications;
using Lola.Application.Errors;
using Lola.Application.Security;

namespace Lola.Application.Credit;

/// GET …/applications/{id}/avm (M26 P2) — AVM posture read: latest
/// valuation + append-only lineage. Staff-facing at both layers.
public sealed record GetApplicationAvmQuery(
    string TenantId, string AppId, string ActorId, ActorScope Scope);

public static class GetApplicationAvmHandler
{
    public static async Task<AvmReportDto> Handle(
        GetApplicationAvmQuery q, IApplicationRepository apps,
        IAvmResultsStore store, CancellationToken ct)
    {
        AdminGuards.RequireTenant(q.TenantId);
        if (q.Scope != ActorScope.Staff)
            throw DomainException.Forbidden("avm posture is staff-facing");
        await UpdateDraftHandler.RequireAppAsync(
            apps, q.AppId, q.ActorId, ActorScope.Staff, ct);

        var rows = await store.ListResultsAsync(q.AppId, ct);
        var latest = rows.Count > 0 ? rows[0] : null;
        return new AvmReportDto(
            latest is null ? null : new AvmSummary(latest.ResultId,
                latest.Value, latest.Confidence, latest.ValuationDate,
                latest.Model, latest.CreatedUtc),
            rows.Select(r => new AvmLineageEntry(r.ResultId, r.Value,
                r.Confidence, r.ValuationDate, r.CreatedUtc)).ToList());
    }
}

public sealed record AvmReportDto(
    AvmSummary? Latest, IReadOnlyList<AvmLineageEntry> Lineage);

public sealed record AvmSummary(
    string ResultId, decimal? Value, decimal? Confidence,
    string? ValuationDate, string? Model, string CreatedUtc);

public sealed record AvmLineageEntry(
    string ResultId, decimal? Value, decimal? Confidence,
    string? ValuationDate, string CreatedUtc);
