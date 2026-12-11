using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Documenta.Domain.Documents;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Documenta.Web.Auth;

public sealed class UserDirectory
{
    private readonly IReadOnlyList<LocalUserAccount> _accounts;

    public bool DemoSignInEnabled { get; }

    public UserDirectory(AuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        DemoSignInEnabled = options.EnableDemoSignIn;
        _accounts = options.Users.Count > 0 ? options.Users : AuthOptions.DefaultDemoUsers;
    }

    public IReadOnlyList<LocalUserAccount> GetDemoAccounts() =>
        DemoSignInEnabled ? _accounts : [];

    public ActorContext? Authenticate(string? username, string? password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            return null;
        }

        var match = _accounts.FirstOrDefault(u =>
            string.Equals(u.Username, username.Trim(), StringComparison.OrdinalIgnoreCase));

        if (match is null || !ConstantTimeEquals(match.Password, password))
        {
            return null;
        }

        return ToActor(match);
    }

    public ActorContext? FindDemoActor(string? username)
    {
        if (!DemoSignInEnabled || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var match = _accounts.FirstOrDefault(u =>
            string.Equals(u.Username, username.Trim(), StringComparison.OrdinalIgnoreCase));

        return match is null ? null : ToActor(match);
    }

    public static ClaimsPrincipal CreatePrincipal(ActorContext actor)
    {
        Claim[] claims =
        [
            new(ClaimTypes.NameIdentifier, actor.ActorId),
            new(ClaimTypes.Name, actor.DisplayName),
            new(ClaimTypes.Role, actor.Role.ToString())
        ];

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    private static ActorContext ToActor(LocalUserAccount account) =>
        new(account.Username.ToLowerInvariant(), account.DisplayName, account.Role);

    private static bool ConstantTimeEquals(string expected, string actual)
    {
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(actual));
        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }
}
