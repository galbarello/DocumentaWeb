using System.Security.Cryptography;
using System.Text;

namespace Documenta.Web.Auth;

public sealed class JwtOptions
{
    public const string SectionName = "Auth:Jwt";

    public string Issuer { get; set; } = "documenta-web";
    public string Audience { get; set; } = "documenta-mobile-api";
    public string SigningKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 14;

    public byte[] ResolveSigningKeyBytes(bool allowEphemeralFallback)
    {
        if (!string.IsNullOrWhiteSpace(SigningKey))
        {
            var bytes = Encoding.UTF8.GetBytes(SigningKey);
            if (bytes.Length < 32)
            {
                throw new InvalidOperationException("Auth:Jwt:SigningKey must be at least 32 bytes (256 bits).");
            }

            return bytes;
        }

        if (!allowEphemeralFallback)
        {
            throw new InvalidOperationException(
                "Auth:Jwt:SigningKey must be configured in Production (minimum 32 characters).");
        }

        return RandomNumberGenerator.GetBytes(32);
    }
}
