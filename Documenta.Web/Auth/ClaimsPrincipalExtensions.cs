using System.Security.Claims;
using Documenta.Domain.Tenancy;

namespace Documenta.Web.Auth;

public static class DocumentaClaimTypes
{
    public const string TenantId = "tenant_id";
    public const string ContractorOrgId = "contractor_org_id";
    public const string AssignedSiteId = "site_id";
    public const string AuthorizedTenant = "authorized_tenant";
    public const string GatePassRole = "gatepass_role";
}

public static class ClaimsPrincipalExtensions
{
    public static TenantActorContext ToTenantActorContext(this ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return new TenantActorContext(
                "anonymous",
                "Guest Viewer",
                null,
                null,
                null,
                [],
                new HashSet<GatePassRole>());
        }

        var actorId = principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? principal.FindFirstValue("sub")
            ?? principal.Identity.Name
            ?? "user";
        var displayName = principal.FindFirstValue(ClaimTypes.Name) ?? actorId;
        var tenantId = principal.FindFirstValue(DocumentaClaimTypes.TenantId);
        var contractorOrgId = principal.FindFirstValue(DocumentaClaimTypes.ContractorOrgId);
        var siteId = principal.FindFirstValue(DocumentaClaimTypes.AssignedSiteId);
        var authorizedTenants = principal.FindAll(DocumentaClaimTypes.AuthorizedTenant)
            .Select(c => c.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var roles = new HashSet<GatePassRole>();
        foreach (var claim in principal.FindAll(DocumentaClaimTypes.GatePassRole))
        {
            if (Enum.TryParse<GatePassRole>(claim.Value, ignoreCase: true, out var parsed))
            {
                roles.Add(parsed);
            }
        }

        return new TenantActorContext(
            actorId,
            displayName,
            tenantId,
            contractorOrgId,
            siteId,
            authorizedTenants,
            roles);
    }
}
