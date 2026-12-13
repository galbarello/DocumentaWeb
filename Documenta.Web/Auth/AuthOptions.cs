using Documenta.Domain.Documents;
using Documenta.Domain.Tenancy;

namespace Documenta.Web.Auth;

public sealed class LocalUserAccount
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? PasswordHash { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public DocumentRole Role { get; set; } = DocumentRole.Viewer;
    public string? TenantId { get; set; }
    public string? ContractorOrgId { get; set; }
    public string? AssignedSiteId { get; set; }
    public List<string> AuthorizedTenantIds { get; set; } = [];
    public List<GatePassRole> GatePassRoles { get; set; } = [];
}

public sealed class OidcAuthOptions
{
    public bool Enabled { get; set; }
    public string Authority { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
}

public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    public bool EnableDemoSignIn { get; set; } = true;
    public List<LocalUserAccount> Users { get; set; } = [];
    public OidcAuthOptions Oidc { get; set; } = new();
    public JwtOptions Jwt { get; set; } = new();

    public static IReadOnlyList<LocalUserAccount> DefaultDemoUsers { get; } =
    [
        new LocalUserAccount
        {
            Username = "alice",
            Password = "documenta",
            DisplayName = "Alice Chen",
            Role = DocumentRole.Editor,
            TenantId = "acme-plant",
            GatePassRoles = [GatePassRole.HostAdmin]
        },
        new LocalUserAccount
        {
            Username = "bob",
            Password = "documenta",
            DisplayName = "Bob Martinez",
            Role = DocumentRole.Approver,
            TenantId = "acme-plant",
            GatePassRoles = [GatePassRole.HostComplianceReviewer]
        },
        new LocalUserAccount
        {
            Username = "carol",
            Password = "documenta",
            DisplayName = "Carol Okafor",
            Role = DocumentRole.Auditor,
            TenantId = "acme-plant",
            GatePassRoles = [GatePassRole.Auditor]
        },
        new LocalUserAccount
        {
            Username = "gate1",
            Password = "documenta",
            DisplayName = "Diego Morales (Gate)",
            Role = DocumentRole.Viewer,
            TenantId = "acme-plant",
            AssignedSiteId = "plant-north",
            GatePassRoles = [GatePassRole.GateController]
        },
        new LocalUserAccount
        {
            Username = "contractor1",
            Password = "documenta",
            DisplayName = "Elena Rojas (Apex)",
            Role = DocumentRole.Viewer,
            ContractorOrgId = "apex-contractors",
            AuthorizedTenantIds = ["acme-plant"],
            GatePassRoles = [GatePassRole.ContractorAdmin]
        },
        new LocalUserAccount
        {
            Username = "solo1",
            Password = "documenta",
            DisplayName = "Carlos Mendez (Solo)",
            Role = DocumentRole.Viewer,
            ContractorOrgId = "solo-mendez",
            AuthorizedTenantIds = ["acme-plant"],
            GatePassRoles = [GatePassRole.ContractorAdmin, GatePassRole.ContractorWorker]
        },
        new LocalUserAccount
        {
            Username = "worker1",
            Password = "documenta",
            DisplayName = "Juan Perez (Contractor)",
            Role = DocumentRole.Viewer,
            ContractorOrgId = "apex-contractors",
            AuthorizedTenantIds = ["acme-plant"],
            GatePassRoles = [GatePassRole.ContractorWorker]
        },
        new LocalUserAccount
        {
            Username = "dan",
            Password = "documenta",
            DisplayName = "Dan Patel",
            Role = DocumentRole.Viewer,
            TenantId = "acme-plant",
            GatePassRoles = []
        },
        new LocalUserAccount
        {
            Username = "admin",
            Password = "documenta",
            DisplayName = "Workspace Admin",
            Role = DocumentRole.Admin,
            TenantId = "acme-plant",
            GatePassRoles = [GatePassRole.PlatformAdmin, GatePassRole.HostAdmin]
        }
    ];
}
