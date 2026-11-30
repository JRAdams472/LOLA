using Lola.Application.Admin;
using Lola.Application.Applications;
using Lola.Application.Portal;

namespace Lola.Application.Vault;

/// Partner-scope uploads row — the friendly borrower-vocabulary
/// projection. Raw vault scan states (`quarantined`/`infected`) and the
/// internal error text never cross the partner wire; filenames are the
/// partner's own uploads, which they named themselves.
public sealed record PartnerUploadItem(
    string VaultDocId, string Classification, string StatusLabel,
    string StatusKey, string Filename, long SizeBytes, string? UploadedUtc);

/// GET …/uploads for a linked partner — own uploads only, in SQL, with
/// the same internal-vocabulary stripping the borrower plane applies.
public sealed record GetPartnerUploadsQuery(
    string TenantId, string AppId, string ActorId);

public static class GetPartnerUploadsHandler
{
    public static async Task<IReadOnlyList<PartnerUploadItem>> Handle(
        GetPartnerUploadsQuery q, IApplicationRepository apps,
        IVaultDocRepository vault, CancellationToken ct)
    {
        AdminGuards.RequireTenant(q.TenantId);
        _ = await UpdateDraftHandler.RequireAppAsync(
            apps, q.AppId, q.ActorId, ActorScope.Partner, ct);
        var docs = await vault.ListForUploaderAsync(q.AppId, q.ActorId, ct);
        return docs.Select(d =>
        {
            var (key, label) = BorrowerStatusMap.UploadStatus(d.Status);
            return new PartnerUploadItem(
                d.VaultDocId, d.Classification, label, key,
                d.Filename, d.SizeBytes, d.CreatedUtc);
        }).ToList();
    }
}
