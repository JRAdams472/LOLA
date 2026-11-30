using Lola.Application.Admin;
using Lola.Application.Applications;

namespace Lola.Application.Documents;

/// GET …/applications/{id}/documents (MPE-190) — the package
/// registry for one application, newest-first by insertion. Staff
/// see all docs on the app; borrowers reach only their own
/// application's docs (RequireAppAsync enforces own-draft scoping —
/// the registry itself holds no PII, only references).
public sealed record GetApplicationDocumentsQuery(
    string TenantId, string AppId, string ActorId,
    ActorScope Scope);

public static class GetApplicationDocumentsHandler
{
    public static async Task<IReadOnlyList<DocDto>> Handle(
        GetApplicationDocumentsQuery q, IApplicationRepository apps,
        IDocumentRepository docs, CancellationToken ct)
    {
        AdminGuards.RequireTenant(q.TenantId);
        ApplicationOperations.Require(q.Scope, AppOperation.PackageAccess);
        _ = await UpdateDraftHandler.RequireAppAsync(
            apps, q.AppId, q.ActorId, q.Scope, ct);
        var rows = await docs.ListDocsAsync(q.AppId, ct);
        if (q.Scope == ActorScope.Partner)
            rows = rows.Where(r =>
                r.Kind == DisclosurePayloadBuilder.PreapprovalLetter)
                .ToList();
        return rows.Select(DocWire.ToDto).ToList();
    }
}
