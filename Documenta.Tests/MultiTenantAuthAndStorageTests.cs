using System.IdentityModel.Tokens.Jwt;
using System.Text;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web.Auth;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class MultiTenantAuthAndStorageTests
{
    [Test]
    public void TenantAuthorizationGuard_EnforcesTenantSiteAndOrgIsolation()
    {
        var hostAdmin = new TenantActorContext(
            "alice", "Alice Chen", "acme-plant", null, null, [],
            new HashSet<GatePassRole> { GatePassRole.HostAdmin });

        Assert.DoesNotThrow(() => TenantAuthorizationGuard.EnsureHostAdmin(hostAdmin, "acme-plant"));
        var crossTenant = Assert.Throws<DomainError>(() => TenantAuthorizationGuard.EnsureHostAdmin(hostAdmin, "other-plant"));
        Assert.That(crossTenant!.Name, Is.EqualTo("tenant-forbidden"));

        var gateController = new TenantActorContext(
            "gate1", "Diego Morales", "acme-plant", null, "site-north", [],
            new HashSet<GatePassRole> { GatePassRole.GateController });

        Assert.DoesNotThrow(() => TenantAuthorizationGuard.EnsureGateController(gateController, "acme-plant", "site-north"));
        var wrongSite = Assert.Throws<DomainError>(() => TenantAuthorizationGuard.EnsureGateController(gateController, "acme-plant", "site-south"));
        Assert.That(wrongSite!.Name, Is.EqualTo("tenant-forbidden"));

        var contractorAdmin = new TenantActorContext(
            "contractor1", "Elena Rojas", null, "apex-contractors", null, ["acme-plant"],
            new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

        Assert.DoesNotThrow(() => TenantAuthorizationGuard.EnsureContractorAdmin(contractorAdmin, "acme-plant", "apex-contractors"));
        var wrongHost = Assert.Throws<DomainError>(() => TenantAuthorizationGuard.EnsureContractorAdmin(contractorAdmin, "uninvited-host", "apex-contractors"));
        Assert.That(wrongHost!.Name, Is.EqualTo("tenant-forbidden"));
        var wrongOrg = Assert.Throws<DomainError>(() => TenantAuthorizationGuard.EnsureContractorAdmin(contractorAdmin, "acme-plant", "rival-contractors"));
        Assert.That(wrongOrg!.Name, Is.EqualTo("tenant-forbidden"));

        var platformAdmin = new TenantActorContext(
            "admin", "Platform Admin", null, null, null, [],
            new HashSet<GatePassRole> { GatePassRole.PlatformAdmin });
        Assert.DoesNotThrow(() => TenantAuthorizationGuard.EnsureHostAdmin(platformAdmin, "any-tenant"));
    }

    [Test]
    public void Pbkdf2PasswordHasher_HashesWithUniqueSaltAndVerifiesCorrectly()
    {
        var hash1 = Pbkdf2PasswordHasher.HashPassword("S3cur3-P@ss!", iterations: 20_000);
        var hash2 = Pbkdf2PasswordHasher.HashPassword("S3cur3-P@ss!", iterations: 20_000);

        Assert.That(Pbkdf2PasswordHasher.IsHashed(hash1), Is.True);
        Assert.That(hash1, Is.Not.EqualTo(hash2));
        Assert.That(Pbkdf2PasswordHasher.VerifyPassword(hash1, "S3cur3-P@ss!"), Is.True);
        Assert.That(Pbkdf2PasswordHasher.VerifyPassword(hash1, "wrong-password"), Is.False);
        Assert.That(Pbkdf2PasswordHasher.VerifyPassword("not-a-valid-hash", "S3cur3-P@ss!"), Is.False);
    }

    [Test]
    public async Task JwtTokenService_IssuesValidJwtRotatesRefreshTokenAndDetectsReplay()
    {
        var jwtOptions = new JwtOptions
        {
            Issuer = "documenta-test",
            Audience = "documenta-mobile",
            SigningKey = "super-secret-signing-key-with-at-least-32-bytes",
            AccessTokenMinutes = 15,
            RefreshTokenDays = 7
        };
        var directory = new UserDirectory(new AuthOptions { Jwt = jwtOptions });
        var refreshStore = new InMemoryRefreshTokenStore();
        var service = new JwtTokenService(
            jwtOptions,
            jwtOptions.ResolveSigningKeyBytes(allowEphemeralFallback: false),
            refreshStore,
            directory);

        var contractor = directory.AuthenticateFull("contractor1", "documenta");
        Assert.That(contractor, Is.Not.Null);

        var initialPair = await service.IssueTokenPairAsync(contractor!);

        // Validate JWT signature and extract TenantActorContext claims
        var handler = new JwtSecurityTokenHandler();
        var principal = handler.ValidateToken(initialPair.AccessToken, service.CreateValidationParameters(), out _);
        var extracted = principal.ToTenantActorContext();

        Assert.That(extracted.ActorId, Is.EqualTo("contractor1"));
        Assert.That(extracted.ContractorOrgId, Is.EqualTo("apex-contractors"));
        Assert.That(extracted.AuthorizedTenantIds, Does.Contain("acme-plant"));
        Assert.That(extracted.HasRole(GatePassRole.ContractorAdmin), Is.True);

        // Rotate refresh token
        var rotatedPair = await service.RefreshAsync(initialPair.RefreshToken);
        Assert.That(rotatedPair, Is.Not.Null);
        Assert.That(rotatedPair!.RefreshToken, Is.Not.EqualTo(initialPair.RefreshToken));

        // Replaying the old rotated refresh token must fail AND revoke the entire family
        var replayAttempt = await service.RefreshAsync(initialPair.RefreshToken);
        Assert.That(replayAttempt, Is.Null);

        // Even the newer rotated token in the compromised family is now revoked
        var afterCompromise = await service.RefreshAsync(rotatedPair.RefreshToken);
        Assert.That(afterCompromise, Is.Null);
    }

    [Test]
    public void JwtOptions_RejectsMissingOrShortSigningKeyInProduction()
    {
        var emptyOptions = new JwtOptions { SigningKey = "" };
        Assert.Throws<InvalidOperationException>(() => emptyOptions.ResolveSigningKeyBytes(allowEphemeralFallback: false));

        var shortOptions = new JwtOptions { SigningKey = "too-short" };
        Assert.Throws<InvalidOperationException>(() => shortOptions.ResolveSigningKeyBytes(allowEphemeralFallback: true));
    }

    [Test]
    public async Task BlobStorage_StoresContentAddressedEvidenceAndBlocksCrossTenantAccess()
    {
        var options = new BlobStorageOptions { MaxFileSizeBytes = 1024 };
        IBlobStorage storage = new InMemoryBlobStorage(options);

        var pdfBytes = Encoding.UTF8.GetBytes("%PDF-1.7 Work at height insurance policy");
        using var upload = new MemoryStream(pdfBytes);

        var stored = await storage.PutEvidenceAsync("acme-plant", upload, "insurance.pdf", "application/pdf");

        Assert.That(stored.StorageKey, Does.StartWith("tenants/acme-plant/evidence/"));
        Assert.That(stored.StorageKey, Does.EndWith(".pdf"));
        Assert.That(stored.Sha256Hex, Has.Length.EqualTo(64));
        Assert.That(stored.SizeBytes, Is.EqualTo(pdfBytes.LongLength));

        // Same tenant can retrieve
        await using var retrieved = await storage.GetAsync("acme-plant", stored.StorageKey);
        Assert.That(retrieved, Is.Not.Null);
        Assert.That(retrieved!.ContentType, Is.EqualTo("application/pdf"));
        Assert.That(retrieved.Sha256Hex, Is.EqualTo(stored.Sha256Hex));

        // Different tenant MUST be blocked with tenant-forbidden
        var idorEx = Assert.ThrowsAsync<DomainError>(
            async () => await storage.GetAsync("rival-plant", stored.StorageKey));
        Assert.That(idorEx!.Name, Is.EqualTo("tenant-forbidden"));

        // Unsupported MIME type rejected
        using var exeStream = new MemoryStream([0x4D, 0x5A]);
        var mimeEx = Assert.ThrowsAsync<DomainError>(
            async () => await storage.PutEvidenceAsync("acme-plant", exeStream, "malware.exe", "application/x-msdownload"));
        Assert.That(mimeEx!.Name, Is.EqualTo("unsupported-media-type"));

        // Oversized file rejected
        using var hugeStream = new MemoryStream(new byte[2048]);
        var sizeEx = Assert.ThrowsAsync<DomainError>(
            async () => await storage.PutEvidenceAsync("acme-plant", hugeStream, "huge.pdf", "application/pdf"));
        Assert.That(sizeEx!.Name, Is.EqualTo("file-too-large"));
    }
}
