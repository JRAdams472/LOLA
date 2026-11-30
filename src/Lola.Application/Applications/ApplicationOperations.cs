using Lola.Application.Errors;

namespace Lola.Application.Applications;

/// Privileged-output operations gated beyond row scope (MPE-272).
/// Reaching an application row — the RequireAppAsync decision — does
/// not imply permission for every output derived from it.
public enum AppOperation
{
    /// Plaintext interchange output (MISMO). ULDD remains staff-only
    /// and keeps its own stricter check.
    Export,

    /// Generated-package registry reads and presigned downloads.
    PackageAccess,
}

/// The operation→scope matrix, deny-by-default: staff and the owning
/// borrower keep their existing contracts. Partners may reach the
/// generated-package operation only so the read paths can narrow them
/// to preapproval letters on linked applications (MPE-267); plaintext
/// exports remain closed.
internal static class ApplicationOperations
{
    public static void Require(ActorScope scope, AppOperation operation)
    {
        var allowed = operation switch
        {
            AppOperation.Export
                => scope is ActorScope.Staff or ActorScope.Borrower,
            AppOperation.PackageAccess
                => scope is ActorScope.Staff or ActorScope.Borrower
                    or ActorScope.Partner,
            _ => false,
        };
        if (!allowed)
            throw DomainException.Forbidden(
                $"operation '{operation}' is not available to this actor");
    }
}
