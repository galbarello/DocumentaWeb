using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.Tenancy;

public enum GatePassRole
{
    PlatformAdmin = 0,
    HostAdmin = 1,
    HostComplianceReviewer = 2,
    GateController = 3,
    ContractorAdmin = 4,
    ContractorWorker = 5,
    Auditor = 6
}

public sealed record SiteDefinition(
    string SiteId,
    string Name,
    IReadOnlyList<string> Gates);

public sealed record HostTenant(
    string TenantId,
    string Name,
    IReadOnlyList<SiteDefinition> Sites,
    bool IsActive = true);

public sealed record ContractorOrganization(
    string ContractorOrgId,
    string Name,
    string TaxId,
    IReadOnlyList<string> AuthorizedTenantIds,
    bool IsActive = true);

public sealed record TenantActorContext(
    string ActorId,
    string DisplayName,
    string? TenantId,
    string? ContractorOrgId,
    string? AssignedSiteId,
    IReadOnlyList<string> AuthorizedTenantIds,
    IReadOnlySet<GatePassRole> Roles)
{
    public bool IsPlatformAdmin => Roles.Contains(GatePassRole.PlatformAdmin);

    public bool HasRole(GatePassRole role) => Roles.Contains(role);

    public bool CanAccessTenant(string tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return false;
        }

        if (IsPlatformAdmin)
        {
            return true;
        }

        if (string.Equals(TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return AuthorizedTenantIds.Contains(tenantId, StringComparer.OrdinalIgnoreCase);
    }

    public bool CanManageHostTenant(string tenantId) =>
        IsPlatformAdmin || (HasRole(GatePassRole.HostAdmin) && string.Equals(TenantId, tenantId, StringComparison.OrdinalIgnoreCase));

    public bool CanReviewCompliance(string tenantId) =>
        IsPlatformAdmin
        || ((HasRole(GatePassRole.HostComplianceReviewer) || HasRole(GatePassRole.HostAdmin))
            && string.Equals(TenantId, tenantId, StringComparison.OrdinalIgnoreCase));

    public bool CanScanAtGate(string tenantId, string? siteId = null)
    {
        if (IsPlatformAdmin)
        {
            return true;
        }

        if (!HasRole(GatePassRole.GateController) || !string.Equals(TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(AssignedSiteId)
            || string.IsNullOrWhiteSpace(siteId)
            || string.Equals(AssignedSiteId, siteId, StringComparison.OrdinalIgnoreCase);
    }

    public bool CanManageContractorOrg(string tenantId, string contractorOrgId) =>
        IsPlatformAdmin
        || (HasRole(GatePassRole.ContractorAdmin)
            && string.Equals(ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase)
            && CanAccessTenant(tenantId));

    public bool CanAccessWorkerSelf(string tenantId, string workerActorId) =>
        IsPlatformAdmin
        || (HasRole(GatePassRole.ContractorWorker)
            && string.Equals(ActorId, workerActorId, StringComparison.OrdinalIgnoreCase)
            && CanAccessTenant(tenantId));

    public bool CanAuditTenant(string tenantId) =>
        IsPlatformAdmin
        || ((HasRole(GatePassRole.Auditor) || HasRole(GatePassRole.HostAdmin) || HasRole(GatePassRole.HostComplianceReviewer))
            && string.Equals(TenantId, tenantId, StringComparison.OrdinalIgnoreCase));
}

public static class TenantAuthorizationGuard
{
    public static void EnsureTenantAccess(TenantActorContext actor, string tenantId)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.CanAccessTenant(tenantId))
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Actor '{0}' is not authorized to access tenant '{1}'.",
                actor.ActorId,
                tenantId);
        }
    }

    public static void EnsureHostAdmin(TenantActorContext actor, string tenantId)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.CanManageHostTenant(tenantId))
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Actor '{0}' requires HostAdmin access for tenant '{1}'.",
                actor.ActorId,
                tenantId);
        }
    }

    public static void EnsureComplianceReviewer(TenantActorContext actor, string tenantId)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.CanReviewCompliance(tenantId))
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Actor '{0}' requires HostComplianceReviewer access for tenant '{1}'.",
                actor.ActorId,
                tenantId);
        }
    }

    public static void EnsureGateController(TenantActorContext actor, string tenantId, string? siteId = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.CanScanAtGate(tenantId, siteId))
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Actor '{0}' is not authorized to scan gates for tenant '{1}' (site '{2}').",
                actor.ActorId,
                tenantId,
                siteId ?? "*");
        }
    }

    public static void EnsureContractorAdmin(TenantActorContext actor, string tenantId, string contractorOrgId)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.CanManageContractorOrg(tenantId, contractorOrgId))
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Actor '{0}' is not authorized to manage contractor org '{1}' in tenant '{2}'.",
                actor.ActorId,
                contractorOrgId,
                tenantId);
        }
    }

    public static void EnsureTenantAuditor(TenantActorContext actor, string tenantId)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.CanAuditTenant(tenantId))
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Actor '{0}' requires Auditor access for tenant '{1}'.",
                actor.ActorId,
                tenantId);
        }
    }
}
