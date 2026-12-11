using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.Documents;

public enum DocumentRole
{
    Viewer = 0,
    Editor = 1,
    Approver = 2,
    Auditor = 3,
    Admin = 4
}

public sealed record ActorContext(
    string ActorId,
    string DisplayName,
    DocumentRole Role)
{
    public static readonly ActorContext System = new("system", "System", DocumentRole.Admin);

    public bool CanEdit => Role is DocumentRole.Editor or DocumentRole.Admin;
    public bool CanApproveOrArchive => Role is DocumentRole.Approver or DocumentRole.Admin;
    public bool CanAudit => Role is DocumentRole.Auditor or DocumentRole.Approver or DocumentRole.Admin;
}

public static class DocumentAuthorization
{
    public static void EnsureCanEdit(ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.CanEdit)
        {
            throw DomainError.Named(
                "forbidden",
                "User '{0}' with role '{1}' is not authorized to create, edit, or submit documents.",
                actor.DisplayName,
                actor.Role);
        }
    }

    public static void EnsureCanApproveOrArchive(ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.CanApproveOrArchive)
        {
            throw DomainError.Named(
                "forbidden",
                "User '{0}' with role '{1}' is not authorized to approve, publish, request changes on, or archive documents.",
                actor.DisplayName,
                actor.Role);
        }
    }
}
