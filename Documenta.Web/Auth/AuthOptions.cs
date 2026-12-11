using Documenta.Domain.Documents;

namespace Documenta.Web.Auth;

public sealed class LocalUserAccount
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public DocumentRole Role { get; set; } = DocumentRole.Viewer;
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

    public static IReadOnlyList<LocalUserAccount> DefaultDemoUsers { get; } =
    [
        new LocalUserAccount { Username = "alice", Password = "documenta", DisplayName = "Alice Chen", Role = DocumentRole.Editor },
        new LocalUserAccount { Username = "bob", Password = "documenta", DisplayName = "Bob Martinez", Role = DocumentRole.Approver },
        new LocalUserAccount { Username = "carol", Password = "documenta", DisplayName = "Carol Okafor", Role = DocumentRole.Auditor },
        new LocalUserAccount { Username = "dan", Password = "documenta", DisplayName = "Dan Patel", Role = DocumentRole.Viewer },
        new LocalUserAccount { Username = "admin", Password = "documenta", DisplayName = "Workspace Admin", Role = DocumentRole.Admin }
    ];
}
