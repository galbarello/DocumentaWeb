using Documenta.Infrastructure.Normalization;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.GatePass;

public sealed record GateQrClaims(
    [property: JsonPropertyName("tid")] string Tid,
    [property: JsonPropertyName("sub")] string Sub, // 22-char Base64Url of 16-byte Guid
    [property: JsonPropertyName("typ")] string Typ, // "worker" | "equipment"
    [property: JsonPropertyName("org")] string Org,
    [property: JsonPropertyName("ver")] int Ver,    // BadgeVersion
    [property: JsonPropertyName("lbl")] string Lbl, // Compact display label (<= 24 chars)
    [property: JsonPropertyName("prf")] IReadOnlyList<string> Prf,
    [property: JsonPropertyName("iat")] long Iat,   // Unix epoch seconds
    [property: JsonPropertyName("exp")] long Exp);  // Unix epoch seconds

public sealed record GateQrTokenResult(
    string Token,
    string KeyId,
    string TenantId,
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string ContractorOrgId,
    string Label,
    int BadgeVersion,
    IReadOnlyList<string> ProfileCodes,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    int ByteLength);

public sealed record GateQrVerificationResult(
    bool IsValid,
    string? ErrorCode,
    string? ErrorMessage,
    string? KeyId,
    GateQrClaims? Claims,
    RuleSubjectScope? SubjectScope,
    Guid? SubjectGuid,
    DateTimeOffset? IssuedAtUtc,
    DateTimeOffset? ExpiresAtUtc);

public sealed class GateQrTokenService(
    ITenantSigningKeyStore keyStore,
    IGatePassReadStore readStore,
    ClearanceEvaluator clearanceEvaluator)
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, ECParameters> _verifyKeyParamsCache = new(StringComparer.Ordinal);

    private sealed record JwsHeader(
        [property: JsonPropertyName("alg")] string Alg,
        [property: JsonPropertyName("kid")] string Kid);

    public async Task<GateQrTokenResult> IssueWorkerQrTokenAsync(
        string tenantId,
        Guid workerId,
        string? siteId = null,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        var normalizedTenant = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var worker = await readStore.GetWorkerByIdAsync(normalizedTenant, workerId, ct).ConfigureAwait(false)
            ?? throw new AggregateNotFoundException(workerId);

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var decision = await clearanceEvaluator
            .EvaluateWorkerAsync(worker, siteId, now, ct)
            .ConfigureAwait(false);

        return await IssueTokenCoreAsync(
            normalizedTenant,
            workerId,
            RuleSubjectScope.Worker,
            "worker",
            worker.ContractorOrgId,
            worker.FullName,
            worker.BadgeVersion,
            worker.AssignedProfileCodes,
            decision,
            now,
            ct).ConfigureAwait(false);
    }

    public async Task<GateQrTokenResult> IssueEquipmentQrTokenAsync(
        string tenantId,
        Guid equipmentId,
        string? siteId = null,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        var normalizedTenant = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var equipment = await readStore.GetEquipmentByIdAsync(normalizedTenant, equipmentId, ct).ConfigureAwait(false)
            ?? throw new AggregateNotFoundException(equipmentId);

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var decision = await clearanceEvaluator
            .EvaluateEquipmentAsync(equipment, siteId, now, ct)
            .ConfigureAwait(false);

        return await IssueTokenCoreAsync(
            normalizedTenant,
            equipmentId,
            RuleSubjectScope.Equipment,
            "equipment",
            equipment.ContractorOrgId,
            equipment.Label,
            equipment.BadgeVersion,
            equipment.AssignedProfileCodes,
            decision,
            now,
            ct).ConfigureAwait(false);
    }

    public async Task<GateQrVerificationResult> VerifyTokenAsync(
        string tenantId,
        string token,
        DateTimeOffset? asOfUtc = null,
        bool validateExpiry = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return Failed("INVALID-TENANT", "Tenant ID is required.");
        }

        var normalizedTenant = SlugNormalizer.Normalize(tenantId);
        var (parts, header, headerError) = ParseAndValidateHeader(token);
        if (headerError is not null)
        {
            return headerError;
        }

        var (key, keyError) = await ResolveSigningKeyAsync(normalizedTenant, header!.Kid!, ct).ConfigureAwait(false);
        if (keyError is not null)
        {
            return keyError;
        }

        var sigError = ValidateSignature(parts!, key!, header.Kid!);
        if (sigError is not null)
        {
            return sigError;
        }

        return ParseAndValidateClaims(parts![1], normalizedTenant, header.Kid!, asOfUtc ?? DateTimeOffset.UtcNow, validateExpiry);
    }

    private static (string[]? Parts, JwsHeader? Header, GateQrVerificationResult? Error) ParseAndValidateHeader(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return (null, null, Failed("INVALID-QR", "QR token is empty."));
        }

        var parts = token.Trim().Split('.');
        if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace))
        {
            return (null, null, Failed("INVALID-QR", "QR token must be a compact 3-part JWS."));
        }

        JwsHeader? header;
        try
        {
            header = JsonSerializer.Deserialize<JwsHeader>(Base64Url.DecodeFromChars(parts[0]), WebJson);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return (null, null, Failed("INVALID-QR", "QR token header is malformed."));
        }

        if (header is null || !string.Equals(header.Alg, "ES256", StringComparison.Ordinal))
        {
            return (null, null, Failed("INVALID-ALG", "QR token algorithm must be ES256."));
        }

        if (string.IsNullOrWhiteSpace(header.Kid))
        {
            return (null, null, Failed("UNKNOWN-KEY", "QR token header is missing key ID (kid)."));
        }

        return (parts, header, null);
    }

    private async Task<(TenantSigningKeyRecord? Key, GateQrVerificationResult? Error)> ResolveSigningKeyAsync(
        string normalizedTenant,
        string keyId,
        CancellationToken ct)
    {
        try
        {
            var key = await keyStore.GetKeyByIdAsync(normalizedTenant, keyId, ct).ConfigureAwait(false);
            return key is not null
                ? (key, null)
                : (null, Failed("UNKNOWN-KEY", $"Signing key '{keyId}' was not found for tenant '{normalizedTenant}'.", keyId));
        }
        catch (DomainError ex)
        {
            return (null, Failed("INVALID-TENANT", ex.Message));
        }
    }

    private GateQrVerificationResult? ValidateSignature(string[] parts, TenantSigningKeyRecord key, string keyId)
    {
        byte[] signatureBytes;
        try
        {
            signatureBytes = Base64Url.DecodeFromChars(parts[2]);
        }
        catch (FormatException)
        {
            return Failed("INVALID-SIGNATURE", "QR token signature is not valid Base64Url.", keyId);
        }

        if (signatureBytes.Length != 64)
        {
            return Failed("INVALID-SIGNATURE", "QR token ES256 signature must be 64 bytes.", keyId);
        }

        var signingInputBytes = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
        return VerifyEs256Signature(key, signingInputBytes, signatureBytes)
            ? null
            : Failed("INVALID-SIGNATURE", "QR token ES256 signature verification failed.", keyId);
    }

    private static GateQrVerificationResult ParseAndValidateClaims(
        string payloadPart,
        string normalizedTenant,
        string keyId,
        DateTimeOffset now,
        bool validateExpiry)
    {
        GateQrClaims? claims;
        try
        {
            claims = JsonSerializer.Deserialize<GateQrClaims>(Base64Url.DecodeFromChars(payloadPart), WebJson);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return Failed("INVALID-PAYLOAD", "QR token payload is malformed.", keyId);
        }

        if (claims is null)
        {
            return Failed("INVALID-PAYLOAD", "QR token payload is empty.", keyId);
        }

        if (!string.Equals(claims.Tid, normalizedTenant, StringComparison.OrdinalIgnoreCase))
        {
            return Failed("TENANT-MISMATCH", $"QR token tenant '{claims.Tid}' does not match expected tenant '{normalizedTenant}'.", keyId);
        }

        if (!TryResolveSubjectScope(claims.Typ, out var scope))
        {
            return Failed("INVALID-SUBJECT-TYPE", $"Unsupported QR subject type '{claims.Typ}'.", keyId);
        }

        if (!TryDecodeSubjectGuid(claims.Sub, out var subjectGuid))
        {
            return Failed("INVALID-SUBJECT", "QR token subject identifier is invalid.", keyId);
        }

        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(claims.Iat);
        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(claims.Exp);
        if (validateExpiry && claims.Exp < now.ToUnixTimeSeconds())
        {
            return new GateQrVerificationResult(
                false, "TOKEN-EXPIRED", $"QR token expired at {expiresAt:u}.",
                keyId, claims, scope, subjectGuid, issuedAt, expiresAt);
        }

        return new GateQrVerificationResult(true, null, null, keyId, claims, scope, subjectGuid, issuedAt, expiresAt);
    }

    private static bool TryResolveSubjectScope(string? typ, out RuleSubjectScope scope)
    {
        if (string.Equals(typ, "worker", StringComparison.Ordinal))
        {
            scope = RuleSubjectScope.Worker;
            return true;
        }

        if (string.Equals(typ, "equipment", StringComparison.Ordinal))
        {
            scope = RuleSubjectScope.Equipment;
            return true;
        }

        scope = default;
        return false;
    }

    public async Task<JsonWebKeySetDto> GetJwksAsync(
        string tenantId,
        bool createIfMissing = true,
        CancellationToken ct = default)
    {
        var normalized = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var keys = await keyStore.GetKeysAsync(normalized, ct).ConfigureAwait(false);

        if (keys.Count == 0)
        {
            if (createIfMissing)
            {
                keys = [await keyStore.GetOrCreateActiveKeyAsync(normalized, ct).ConfigureAwait(false)];
            }
            else
            {
                var summary = await readStore.GetSummaryAsync(normalized, ct).ConfigureAwait(false);
                var tenantExists = summary.ProfilesCount > 0
                    || summary.ContractorOrgsCount > 0
                    || summary.WorkersCount > 0
                    || summary.EquipmentCount > 0
                    || summary.PendingReviewsCount > 0
                    || summary.ApprovedCredentialsCount > 0;

                if (!tenantExists)
                {
                    return new JsonWebKeySetDto([]);
                }

                keys = [await keyStore.GetOrCreateActiveKeyAsync(normalized, ct).ConfigureAwait(false)];
            }
        }

        var jwks = keys
            .Select(k => new JsonWebKeyDto(
                Kty: "EC",
                Crv: k.Curve,
                Use: "sig",
                Alg: k.Algorithm,
                Kid: k.KeyId,
                X: k.X,
                Y: k.Y))
            .ToList();

        return new JsonWebKeySetDto(jwks);
    }

    private async Task<GateQrTokenResult> IssueTokenCoreAsync(
        string normalizedTenant,
        Guid subjectGuid,
        RuleSubjectScope scope,
        string typ,
        string contractorOrgId,
        string rawLabel,
        int badgeVersion,
        IReadOnlyList<string> assignedProfileCodes,
        ClearanceDecision decision,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!decision.IsGranted)
        {
            var reason = decision.Deficiencies.Count > 0
                ? string.Join("; ", decision.Deficiencies.Select(d => $"{d.RuleCode}: {d.Reason}"))
                : "Subject clearance is denied.";
            throw DomainError.Named("clearance-denied", reason);
        }

        var maxExp = now.AddDays(7);
        var effectiveValidUntil = decision.ValidUntilUtc is { } v && v < maxExp ? v : maxExp;
        var iat = now.ToUnixTimeSeconds();
        var exp = effectiveValidUntil.ToUnixTimeSeconds();

        var trimmedLabel = rawLabel.Trim();
        var compactLabel = trimmedLabel.Length > 24 ? trimmedLabel[..24] : trimmedLabel;
        var profiles = assignedProfileCodes
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => SlugNormalizer.Normalize(c))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        var claims = new GateQrClaims(
            Tid: normalizedTenant,
            Sub: Base64Url.EncodeToString(subjectGuid.ToByteArray()),
            Typ: typ,
            Org: SlugNormalizer.Normalize(contractorOrgId),
            Ver: badgeVersion,
            Lbl: compactLabel,
            Prf: profiles,
            Iat: iat,
            Exp: exp);

        var key = await keyStore.GetOrCreateActiveKeyAsync(normalizedTenant, ct).ConfigureAwait(false);
        var headerJson = JsonSerializer.SerializeToUtf8Bytes(new JwsHeader(key.Algorithm, key.KeyId), WebJson);
        var payloadJson = JsonSerializer.SerializeToUtf8Bytes(claims, WebJson);

        var encodedHeader = Base64Url.EncodeToString(headerJson);
        var encodedPayload = Base64Url.EncodeToString(payloadJson);
        var signingInput = $"{encodedHeader}.{encodedPayload}";

        byte[] sigBytes;
        using (var ecdsa = ECDsa.Create())
        {
            ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(key.Pkcs8PrivateKeyBase64), out _);
            sigBytes = ecdsa.SignData(
                Encoding.ASCII.GetBytes(signingInput),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        var token = $"{signingInput}.{Base64Url.EncodeToString(sigBytes)}";
        return new GateQrTokenResult(
            Token: token,
            KeyId: key.KeyId,
            TenantId: normalizedTenant,
            SubjectScope: scope,
            SubjectId: subjectGuid.ToString(),
            ContractorOrgId: claims.Org,
            Label: compactLabel,
            BadgeVersion: badgeVersion,
            ProfileCodes: profiles,
            IssuedAtUtc: DateTimeOffset.FromUnixTimeSeconds(iat),
            ExpiresAtUtc: DateTimeOffset.FromUnixTimeSeconds(exp),
            ByteLength: Encoding.UTF8.GetByteCount(token));
    }

    private bool VerifyEs256Signature(TenantSigningKeyRecord key, byte[] signingInput, byte[] signatureBytes)
    {
        var cacheKey = $"{key.TenantId}:{key.KeyId}";
        var parameters = _verifyKeyParamsCache.GetOrAdd(
            cacheKey,
            _ => new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint
                {
                    X = Base64Url.DecodeFromChars(key.X),
                    Y = Base64Url.DecodeFromChars(key.Y)
                }
            });

        using var ecdsa = ECDsa.Create(parameters);
        return ecdsa.VerifyData(
            signingInput,
            signatureBytes,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private static bool TryDecodeSubjectGuid(string? sub, out Guid guid)
    {
        guid = Guid.Empty;
        if (string.IsNullOrWhiteSpace(sub))
        {
            return false;
        }

        var trimmed = sub.Trim();
        Span<byte> buffer = stackalloc byte[16];
        if (trimmed.Length == 22
            && Base64Url.TryDecodeFromChars(trimmed, buffer, out var bytesWritten)
            && bytesWritten == 16)
        {
            guid = new Guid(buffer);
            return guid != Guid.Empty;
        }

        return Guid.TryParse(trimmed, out guid) && guid != Guid.Empty;
    }

    private static GateQrVerificationResult Failed(string errorCode, string errorMessage, string? keyId = null) =>
        new(
            IsValid: false,
            ErrorCode: errorCode,
            ErrorMessage: errorMessage,
            KeyId: keyId,
            Claims: null,
            SubjectScope: null,
            SubjectGuid: null,
            IssuedAtUtc: null,
            ExpiresAtUtc: null);
}
