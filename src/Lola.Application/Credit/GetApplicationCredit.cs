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
        return new CreditReportDto(
            latest is null ? null : new CreditSummary(
                latest.ReportId, latest.BureausCount,
                latest.RepresentativeScore, latest.RepresentativeModel,
                latest.Lates30, latest.Lates60, latest.Lates90,
                latest.CreatedUtc),
            rows.Select(r => new CreditLineageEntry(r.ReportId,
                r.BureausCount, r.RepresentativeScore,
                r.RepresentativeModel, r.CreatedUtc)).ToList());
    }
}

public sealed record CreditReportDto(
    CreditSummary? Latest, IReadOnlyList<CreditLineageEntry> Lineage);

public sealed record CreditSummary(
    string ReportId, int BureausCount, int? RepresentativeScore,
    string? RepresentativeModel, int Lates30, int Lates60, int Lates90,
    string CreatedUtc);

public sealed record CreditLineageEntry(
    string ReportId, int BureausCount, int? RepresentativeScore,
    string? RepresentativeModel, string CreatedUtc);
