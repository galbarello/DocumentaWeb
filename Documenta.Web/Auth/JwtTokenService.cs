using System.Security.Claims;
using Documenta.Domain.Documents;
using Documenta.Domain.Tenancy;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Documenta.Web.Auth;

public sealed record TokenPairResponse(
    string AccessToken,
    string RefreshToken,
    string TokenType,
    int ExpiresInSeconds,
    DateTimeOffset ExpiresAtUtc,
    string ActorId,
    string DisplayName,
    string? TenantId,
    IReadOnlyList<string> Roles);

public sealed class JwtTokenService(
    JwtOptions options,
    byte[] signingKeyBytes,
    IRefreshTokenStore refreshTokenStore,
    UserDirectory userDirectory)
{
    private static readonly JsonWebTokenHandler TokenHandler = new();
    private readonly JwtOptions _options = options;
    private readonly SymmetricSecurityKey _signingKey = new(signingKeyBytes);
    private readonly SigningCredentials _signingCredentials = new(new SymmetricSecurityKey(signingKeyBytes), SecurityAlgorithms.HmacSha256);
    private readonly IRefreshTokenStore _refreshTokenStore = refreshTokenStore;
    private readonly UserDirectory _userDirectory = userDirectory;

    public TokenValidationParameters CreateValidationParameters() => new()
    {
        ValidateIssuer = true,
        ValidIssuer = _options.Issuer,
        ValidateAudience = true,
        ValidAudience = _options.Audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = _signingKey,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30)
    };

    public async Task<TokenPairResponse> IssueTokenPairAsync(
        AuthenticatedUser user,
        string? familyId = null,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var accessExpires = now.AddMinutes(_options.AccessTokenMinutes);
        var claims = UserDirectory.BuildClaims(user);
        claims.Add(new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")));

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = now.UtcDateTime,
            Expires = accessExpires.UtcDateTime,
            SigningCredentials = _signingCredentials
        };

        var accessToken = TokenHandler.CreateToken(descriptor);

        var (rawRefresh, refreshHash) = RefreshTokenCrypto.GenerateToken();
        var record = new RefreshTokenRecord
        {
            TokenHash = refreshHash,
            FamilyId = familyId ?? Guid.NewGuid().ToString("N"),
            ActorId = user.Actor.ActorId,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddDays(_options.RefreshTokenDays)
        };

        await _refreshTokenStore.SaveAsync(record, cancellationToken).ConfigureAwait(false);

        var allRoles = user.TenantActor.Roles.Select(r => r.ToString()).ToList();
        return new TokenPairResponse(
            accessToken,
            rawRefresh,
            "Bearer",
            (int)TimeSpan.FromMinutes(_options.AccessTokenMinutes).TotalSeconds,
            accessExpires,
            user.Actor.ActorId,
            user.Actor.DisplayName,
            user.TenantActor.TenantId,
            allRoles);
    }

    public async Task<TokenPairResponse?> RefreshAsync(string rawRefreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        var hash = RefreshTokenCrypto.HashToken(rawRefreshToken);
        var existing = await _refreshTokenStore.FindByHashAsync(hash, cancellationToken).ConfigureAwait(false);

        if (existing is null)
        {
            return null;
        }

        if (existing.IsRevoked)
        {
            // Replay of a rotated/revoked token detected -> revoke entire token family!
            await _refreshTokenStore.RevokeFamilyAsync(existing.FamilyId, now, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (existing.IsExpired(now))
        {
            await _refreshTokenStore.RevokeFamilyAsync(existing.FamilyId, now, cancellationToken).ConfigureAwait(false);
            return null;
        }

        var user = await _userDirectory.FindByActorIdAsync(existing.ActorId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            await _refreshTokenStore.RevokeFamilyAsync(existing.FamilyId, now, cancellationToken).ConfigureAwait(false);
            return null;
        }

        var nextPair = await IssueTokenPairAsync(user, existing.FamilyId, cancellationToken).ConfigureAwait(false);
        var nextHash = RefreshTokenCrypto.HashToken(nextPair.RefreshToken);
        await _refreshTokenStore.MarkRotatedAsync(existing.TokenHash, nextHash, now, cancellationToken).ConfigureAwait(false);

        return nextPair;
    }

    public async Task RevokeAsync(string rawRefreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken))
        {
            return;
        }

        var hash = RefreshTokenCrypto.HashToken(rawRefreshToken);
        var existing = await _refreshTokenStore.FindByHashAsync(hash, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await _refreshTokenStore.RevokeFamilyAsync(existing.FamilyId, DateTimeOffset.UtcNow, cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
