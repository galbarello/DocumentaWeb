using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using MongoDB.Driver;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class GatePassSignedQrAndMusterDomainTests
{
    private const string TenantA = "acme-plant";
    private const string TenantB = "beta-refinery";

    private static readonly TenantActorContext HostAdminA = new(
        "alice", "Alice Chen", TenantA, null, null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext ReviewerA = new(
        "bob", "Bob Martinez", TenantA, null, null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext ContractorAdminApex = new(
        "contractor1", "Apex Safety Lead", null, "apex-contractors", null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    private static readonly TenantActorContext GateNorthA = new(
        "guard-north", "North Gate Guard", TenantA, null, "plant-north", [TenantA],
        new HashSet<GatePassRole> { GatePassRole.GateController });

    private static readonly TenantActorContext GateAllSitesA = new(
        "guard-all", "Sitewide Gate Guard", TenantA, null, null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.GateController });

    private static readonly TenantActorContext GateB = new(
        "guard-beta", "Beta Guard", TenantB, null, null, [TenantB],
        new HashSet<GatePassRole> { GatePassRole.GateController });

    private sealed record TestHarness(
        InMemoryBus Bus,
        InMemoryEventStore EventStore,
        InMemoryGatePassReadStore ReadStore,
        GatePassReadModelProjector Projector,
        ClearanceEvaluator Evaluator,
        InMemoryTenantSigningKeyStore KeyStore,
        GateQrTokenService TokenService,
        GateCheckService GateCheckService);

    private static TestHarness CreateHarness()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        var projector = new GatePassReadModelProjector(readStore);
        projector.RegisterOn(bus);

        var gpHandlers = new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore));
        gpHandlers.RegisterOn(bus);

        var gateHandlers = new GateCheckCommandHandlers(
            new Repository<GateCheckAggregate>(eventStore));
        gateHandlers.RegisterOn(bus);

        var evaluator = new ClearanceEvaluator(readStore);
        var keyStore = new InMemoryTenantSigningKeyStore();
        var tokenService = new GateQrTokenService(keyStore, readStore, evaluator);
        var gateCheckService = new GateCheckService(bus, readStore, evaluator, tokenService, eventStore);

        return new TestHarness(bus, eventStore, readStore, projector, evaluator, keyStore, tokenService, gateCheckService);
    }

    private static async Task<(Guid WorkerId, Guid EquipmentId, Guid WorkerCredId, Guid EquipmentCredId)> SeedClearedTenantAAsync(
        TestHarness h,
        DateTimeOffset now,
        int workerCredDays = 90,
        int equipCredDays = 120,
        string workerName = "Juan Perez",
        string equipmentLabel = "Ladder #42")
    {
        var profileId = Guid.NewGuid();
        await h.Bus.SendAsync(new CreateComplianceProfileCommand(
            profileId, TenantA, "base-entry", "Base Entry", "Base entry rules", HostAdminA));
        await h.Bus.SendAsync(new AddComplianceRuleCommand(
            profileId, TenantA, 0, "WORK-INS", "Worker Insurance",
            RuleSubjectScope.Worker, true, 15, true, HostAdminA));
        await h.Bus.SendAsync(new AddComplianceRuleCommand(
            profileId, TenantA, 1, "EQUIP-CERT", "Equipment Certification",
            RuleSubjectScope.Equipment, true, 15, true, HostAdminA));

        var orgAggId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterContractorOrgCommand(
            orgAggId, TenantA, "apex-contractors", "Apex LLC", "TAX-1", false,
            ["plant-north", "plant-south"], now.AddDays(-10), now.AddDays(365), HostAdminA));

        var workerId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterWorkerCommand(
            workerId, TenantA, "apex-contractors", workerName, "DOC-100",
            ["base-entry"], "tenants/acme-plant/photos/juan.jpg", ContractorAdminApex));

        var equipId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterEquipmentCommand(
            equipId, TenantA, "apex-contractors", "Automated Ladder", "SN-42", equipmentLabel,
            ["base-entry"], ContractorAdminApex));

        var workerCredId = Guid.NewGuid();
        await h.Bus.SendAsync(new SubmitCredentialCommand(
            workerCredId, TenantA, "apex-contractors", RuleSubjectScope.Worker, workerId.ToString(),
            "WORK-INS", "tenants/acme-plant/work.pdf", "aaa", "work.pdf", "application/pdf", "W-1",
            now.AddDays(-1), now.AddDays(workerCredDays), ContractorAdminApex));
        await h.Bus.SendAsync(new ApproveCredentialCommand(
            workerCredId, TenantA, 0, now.AddDays(workerCredDays), "Approved", ReviewerA));

        var equipCredId = Guid.NewGuid();
        await h.Bus.SendAsync(new SubmitCredentialCommand(
            equipCredId, TenantA, "apex-contractors", RuleSubjectScope.Equipment, equipId.ToString(),
            "EQUIP-CERT", "tenants/acme-plant/eq.pdf", "bbb", "eq.pdf", "application/pdf", "E-1",
            now.AddDays(-1), now.AddDays(equipCredDays), ContractorAdminApex));
        await h.Bus.SendAsync(new ApproveCredentialCommand(
            equipCredId, TenantA, 0, now.AddDays(equipCredDays), "Approved", ReviewerA));

        return (workerId, equipId, workerCredId, equipCredId);
    }

    [Test]
    public async Task SigningKeys_IsolateTenants_RotateSafely_AndExportPublicJwksOnly()
    {
        var h = CreateHarness();
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        var keyA1 = await h.KeyStore.GetOrCreateActiveKeyAsync(TenantA);
        var keyA1Again = await h.KeyStore.GetOrCreateActiveKeyAsync(TenantA);
        var keyB1 = await h.KeyStore.GetOrCreateActiveKeyAsync(TenantB);

        Assert.That(keyA1Again.KeyId, Is.EqualTo(keyA1.KeyId));
        Assert.That(keyB1.KeyId, Is.Not.EqualTo(keyA1.KeyId));
        Assert.That(keyA1.Algorithm, Is.EqualTo("ES256"));
        Assert.That(keyA1.Curve, Is.EqualTo("P-256"));
        Assert.That(keyA1.KeyId.Length, Is.EqualTo(8));
        Assert.That(Base64Url.DecodeFromChars(keyA1.X).Length, Is.EqualTo(32));
        Assert.That(Base64Url.DecodeFromChars(keyA1.Y).Length, Is.EqualTo(32));

        // Unknown tenant with createIfMissing=false returns empty JWKS without minting a key
        var unknownJwks = await h.TokenService.GetJwksAsync("unknown-tenant", createIfMissing: false);
        Assert.That(unknownJwks.Keys, Is.Empty);
        Assert.That(await h.KeyStore.GetKeysAsync("unknown-tenant"), Is.Empty);

        // Invalid tenant slug is rejected
        var slugEx = Assert.ThrowsAsync<DomainError>(() => h.KeyStore.GetOrCreateActiveKeyAsync("bad slug!"));
        Assert.That(slugEx!.Name, Is.EqualTo("invalid-tenant-id"));

        // Seed worker and issue token with keyA1
        var (workerId, _, _, _) = await SeedClearedTenantAAsync(h, now);
        var issuedBeforeRotation = await h.TokenService.IssueWorkerQrTokenAsync(TenantA, workerId, "plant-north", now);
        Assert.That(issuedBeforeRotation.KeyId, Is.EqualTo(keyA1.KeyId));

        // Rotate key -> new active key, old key retired but still retained for verification
        var keyA2 = await h.KeyStore.RotateKeyAsync(TenantA);
        Assert.That(keyA2.KeyId, Is.Not.EqualTo(keyA1.KeyId));
        Assert.That(keyA2.IsActive, Is.True);

        var allKeysA = await h.KeyStore.GetKeysAsync(TenantA);
        Assert.That(allKeysA, Has.Count.EqualTo(2));
        Assert.That(allKeysA.Count(k => k.IsActive), Is.EqualTo(1));

        var jwks = await h.TokenService.GetJwksAsync(TenantA, createIfMissing: false);
        Assert.That(jwks.Keys, Has.Count.EqualTo(2));
        Assert.That(jwks.Keys.All(k => k.Kty == "EC" && k.Crv == "P-256" && k.Use == "sig" && k.Alg == "ES256"), Is.True);

        var jwksJson = JsonSerializer.Serialize(jwks, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.That(jwksJson, Does.Not.Contain("Pkcs8"));
        Assert.That(jwksJson, Does.Not.Contain("\"d\""));

        // Badge signed before rotation still verifies cleanly
        var verifyOld = await h.TokenService.VerifyTokenAsync(TenantA, issuedBeforeRotation.Token, now.AddHours(1));
        Assert.That(verifyOld.IsValid, Is.True);
        Assert.That(verifyOld.KeyId, Is.EqualTo(keyA1.KeyId));

        // Newly issued badge uses new active key
        var issuedAfterRotation = await h.TokenService.IssueWorkerQrTokenAsync(TenantA, workerId, "plant-north", now);
        Assert.That(issuedAfterRotation.KeyId, Is.EqualTo(keyA2.KeyId));
    }

    [Test]
    public async Task QrToken_EnforcesCompactClaims_ExpCapping_ClearanceAndTamperChecks()
    {
        var h = CreateHarness();
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        // Long name > 24 chars should truncate in compact lbl claim; 90-day cred should cap exp to now + 7 days
        var (workerId, equipId, _, _) = await SeedClearedTenantAAsync(
            h, now, workerCredDays: 90, equipCredDays: 3,
            workerName: "Juan Carlos Perez-Gomez-Rodriguez",
            equipmentLabel: "High-Reach Automated Ladder #42");

        // Unknown ID -> AggregateNotFoundException
        Assert.ThrowsAsync<AggregateNotFoundException>(() =>
            h.TokenService.IssueWorkerQrTokenAsync(TenantA, Guid.NewGuid(), "plant-north", now));
        Assert.ThrowsAsync<AggregateNotFoundException>(() =>
            h.TokenService.IssueEquipmentQrTokenAsync(TenantA, Guid.NewGuid(), "plant-north", now));

        // Worker token: 90d clearance capped at +7d
        var workerQr = await h.TokenService.IssueWorkerQrTokenAsync(TenantA, workerId, "plant-north", now);
        Assert.That(workerQr.ByteLength, Is.LessThan(400));
        Assert.That(workerQr.Label.Length, Is.EqualTo(24));
        Assert.That(workerQr.ExpiresAtUtc, Is.EqualTo(now.AddDays(7)));

        var workerVerify = await h.TokenService.VerifyTokenAsync(TenantA, workerQr.Token, now.AddHours(2));
        Assert.That(workerVerify.IsValid, Is.True);
        Assert.That(workerVerify.SubjectScope, Is.EqualTo(RuleSubjectScope.Worker));
        Assert.That(workerVerify.SubjectGuid, Is.EqualTo(workerId));
        Assert.That(workerVerify.Claims!.Sub.Length, Is.EqualTo(22));
        Assert.That(workerVerify.Claims.Typ, Is.EqualTo("worker"));
        Assert.That(workerVerify.Claims.Tid, Is.EqualTo(TenantA));
        Assert.That(workerVerify.Claims.Org, Is.EqualTo("apex-contractors"));
        Assert.That(workerVerify.Claims.Ver, Is.EqualTo(1));
        Assert.That(workerVerify.Claims.Lbl.Length, Is.EqualTo(24));
        Assert.That(workerVerify.Claims.Prf, Is.EquivalentTo(new[] { "base-entry" }));
        Assert.That(workerVerify.Claims.Iat, Is.EqualTo(now.ToUnixTimeSeconds()));
        Assert.That(workerVerify.Claims.Exp, Is.EqualTo(now.AddDays(7).ToUnixTimeSeconds()));

        // Equipment token: 3d credential (< 7d) caps exp at +3d
        var equipQr = await h.TokenService.IssueEquipmentQrTokenAsync(TenantA, equipId, "plant-north", now);
        Assert.That(equipQr.ExpiresAtUtc, Is.EqualTo(now.AddDays(3)));

        // Null ValidUntilUtc (no expiry-dated rules / no contract end) caps exp at +7d
        var noExpiryProfileId = Guid.NewGuid();
        await h.Bus.SendAsync(new CreateComplianceProfileCommand(
            noExpiryProfileId, TenantA, "open-site", "Open Site", "No expiry", HostAdminA));
        var openOrgAggId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterContractorOrgCommand(
            openOrgAggId, TenantA, "open-org", "Open Org", "TAX-2", false,
            ["plant-north"], null, null, HostAdminA));
        var openWorkerId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterWorkerCommand(
            openWorkerId, TenantA, "open-org", "Ana Lopez", "DOC-200",
            ["open-site"], null, HostAdminA));
        var openQr = await h.TokenService.IssueWorkerQrTokenAsync(TenantA, openWorkerId, "plant-north", now);
        Assert.That(openQr.ExpiresAtUtc, Is.EqualTo(now.AddDays(7)));

        // Denied subject -> clearance-denied
        var deniedEx = Assert.ThrowsAsync<DomainError>(() =>
            h.TokenService.IssueWorkerQrTokenAsync(TenantA, workerId, "unauthorized-site", now));
        Assert.That(deniedEx!.Name, Is.EqualTo("clearance-denied"));

        // Tampered payload fails verification
        var parts = workerQr.Token.Split('.');
        var tamperedPayload = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[1])).Replace("\"ver\":1", "\"ver\":99", StringComparison.Ordinal)));
        var tamperedVerify = await h.TokenService.VerifyTokenAsync(TenantA, $"{parts[0]}.{tamperedPayload}.{parts[2]}", now);
        Assert.That(tamperedVerify.IsValid, Is.False);
        Assert.That(tamperedVerify.ErrorCode, Is.EqualTo("INVALID-SIGNATURE"));
        Assert.That(tamperedVerify.Claims, Is.Null);

        // alg=none rejected
        var algNoneHeader = Base64Url.EncodeToString(Encoding.UTF8.GetBytes("{\"alg\":\"none\",\"kid\":\"deadbeef\"}"));
        var algNoneVerify = await h.TokenService.VerifyTokenAsync(TenantA, $"{algNoneHeader}.{parts[1]}.{parts[2]}", now);
        Assert.That(algNoneVerify.IsValid, Is.False);
        Assert.That(algNoneVerify.ErrorCode, Is.EqualTo("INVALID-ALG"));

        // Wrong tenant rejected (kid belongs to TenantA, not TenantB)
        var wrongTenantVerify = await h.TokenService.VerifyTokenAsync(TenantB, workerQr.Token, now);
        Assert.That(wrongTenantVerify.IsValid, Is.False);
        Assert.That(wrongTenantVerify.ErrorCode, Is.EqualTo("UNKNOWN-KEY"));

        // Expired token fails when validateExpiry=true, retains verified Claims for Exit/diagnostics
        var expiredVerify = await h.TokenService.VerifyTokenAsync(TenantA, workerQr.Token, now.AddDays(8), validateExpiry: true);
        Assert.That(expiredVerify.IsValid, Is.False);
        Assert.That(expiredVerify.ErrorCode, Is.EqualTo("TOKEN-EXPIRED"));
        Assert.That(expiredVerify.Claims, Is.Not.Null);
        Assert.That(expiredVerify.SubjectGuid, Is.EqualTo(workerId));
    }

    [Test]
    public async Task OnlineGateScan_EnforcesBadgeVersion_Idempotency_Authorization_AndSha256Chain()
    {
        var h = CreateHarness();
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var (workerId, _, _, _) = await SeedClearedTenantAAsync(h, now, workerCredDays: 10);

        var qr = await h.TokenService.IssueWorkerQrTokenAsync(TenantA, workerId, "plant-north", now);

        // Wrong-site GateController and cross-tenant GateController are forbidden
        var wrongSiteEx = Assert.ThrowsAsync<DomainError>(() =>
            h.GateCheckService.ScanAsync(TenantA, new GateScanRequest(qr.Token, "plant-south", "gate-1"), GateNorthA, now));
        Assert.That(wrongSiteEx!.Name, Is.EqualTo("tenant-forbidden"));

        var crossTenantEx = Assert.ThrowsAsync<DomainError>(() =>
            h.GateCheckService.ScanAsync(TenantA, new GateScanRequest(qr.Token, "plant-north", "gate-1"), GateB, now));
        Assert.That(crossTenantEx!.Name, Is.EqualTo("tenant-forbidden"));

        // Valid online scan -> GRANTED with photo, label, and ExpiringSoon warning (10d <= 15d)
        var scanId = Guid.NewGuid();
        var granted = await h.GateCheckService.ScanAsync(
            TenantA,
            new GateScanRequest(qr.Token, "plant-north", "gate-1", GateDirection.Entry, scanId),
            GateNorthA,
            now);

        Assert.That(granted.IsGranted, Is.True);
        Assert.That(granted.Outcome, Is.EqualTo("GRANTED"));
        Assert.That(granted.WasDuplicate, Is.False);
        Assert.That(granted.PhotoStorageKey, Is.EqualTo("tenants/acme-plant/photos/juan.jpg"));
        Assert.That(granted.SubjectLabel, Is.EqualTo("Juan Perez"));
        Assert.That(granted.Warnings, Has.Count.EqualTo(1));
        Assert.That(granted.Deficiencies, Is.Empty);

        // Duplicate ScanId returns existing result idempotently without appending another event
        var duplicate = await h.GateCheckService.ScanAsync(
            TenantA,
            new GateScanRequest(qr.Token, "plant-north", "gate-1", GateDirection.Entry, scanId),
            GateNorthA,
            now.AddMinutes(1));
        Assert.That(duplicate.WasDuplicate, Is.True);
        Assert.That(duplicate.ScanId, Is.EqualTo(scanId));

        var logsBeforeRevoke = await h.GateCheckService.GetGateLogsAsync(TenantA, "plant-north");
        Assert.That(logsBeforeRevoke.TotalLogsReturned, Is.EqualTo(1));
        Assert.That(logsBeforeRevoke.ChainIntegrityValid, Is.True);

        // Suspend then reactivate worker -> BadgeVersion bumps from 1 to 2 -> old v1 QR is DENIED with BADGE-REVOKED!
        await h.Bus.SendAsync(new ChangeWorkerStatusCommand(
            workerId, TenantA, 0, SubjectStatus.Suspended, "Lost badge", ReviewerA));
        await h.Bus.SendAsync(new ChangeWorkerStatusCommand(
            workerId, TenantA, 1, SubjectStatus.Active, "Reissued", ReviewerA));

        var revokedScan = await h.GateCheckService.ScanAsync(
            TenantA,
            new GateScanRequest(qr.Token, "plant-north", "gate-1", GateDirection.Entry),
            GateNorthA,
            now.AddMinutes(5));

        Assert.That(revokedScan.IsGranted, Is.False);
        Assert.That(revokedScan.Outcome, Is.EqualTo("DENIED"));
        Assert.That(revokedScan.Deficiencies.Any(d => d.RuleCode == "BADGE-REVOKED"), Is.True);

        // SHA-256 chain integrity across all streams is valid
        var logsAfter = await h.GateCheckService.GetGateLogsAsync(TenantA, "plant-north");
        Assert.That(logsAfter.TotalLogsReturned, Is.EqualTo(2));
        Assert.That(logsAfter.ChainIntegrityValid, Is.True);
        Assert.That(logsAfter.CompromisedGateEvents, Is.Empty);

        var fullIntegrity = await h.EventStore.VerifyIntegrityAsync();
        Assert.That(fullIntegrity.IsValid, Is.True);
    }

    [Test]
    public async Task OfflineSync_ReconcilesDuplicatesIdempotently_AndFlagsOnlyTrueDiscrepancies()
    {
        var h = CreateHarness();
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var (workerId, equipId, workerCredId, _) = await SeedClearedTenantAAsync(
            h, now, workerCredDays: 90, equipCredDays: 90);

        var workerQr = await h.TokenService.IssueWorkerQrTokenAsync(TenantA, workerId, "plant-north", now);
        var equipQr = await h.TokenService.IssueEquipmentQrTokenAsync(TenantA, equipId, "plant-north", now);

        // Scenario 1: Valid offline worker GRANTED synced 10 days later (after 7-day token exp) while clearance is still valid -> NO false discrepancy!
        var validLaterScanId = Guid.NewGuid();
        var syncValidLater = await h.GateCheckService.SyncOfflineScansAsync(
            TenantA,
            new OfflineScanSyncRequest([
                new OfflineScanItem(validLaterScanId, workerQr.Token, "plant-north", "gate-1", GateDirection.Entry, now.AddHours(2), "GRANTED")
            ]),
            GateNorthA,
            now.AddDays(10));

        Assert.That(syncValidLater.SyncedCount, Is.EqualTo(1));
        Assert.That(syncValidLater.DiscrepancyCount, Is.EqualTo(0));
        Assert.That(syncValidLater.Results[0].HasDiscrepancy, Is.False);
        Assert.That(syncValidLater.Results[0].LiveOutcome, Is.EqualTo("GRANTED"));

        // Now revoke worker's credential and bump equipment badge version -> post-hoc discrepancies
        await h.Bus.SendAsync(new RevokeCredentialCommand(workerCredId, TenantA, 1, "Falsified certificate", ReviewerA));
        await h.Bus.SendAsync(new ChangeEquipmentStatusCommand(equipId, TenantA, 0, EquipmentStatus.MaintenanceHold, "Brake fault", ReviewerA));

        var postHocWorkerScanId = Guid.NewGuid();
        var postHocEquipScanId = Guid.NewGuid();
        var offlineDeniedMatchScanId = Guid.NewGuid();
        var expiredAtScanId = Guid.NewGuid();
        var forgedTokenScanId = Guid.NewGuid();

        var batchSync = await h.GateCheckService.SyncOfflineScansAsync(
            TenantA,
            new OfflineScanSyncRequest([
                // Duplicate of already-synced scan
                new OfflineScanItem(validLaterScanId, workerQr.Token, "plant-north", "gate-1", GateDirection.Entry, now.AddHours(2), "GRANTED"),
                // Post-hoc credential revocation discrepancy
                new OfflineScanItem(postHocWorkerScanId, workerQr.Token, "plant-north", "gate-1", GateDirection.Entry, now.AddHours(3), "GRANTED"),
                // Post-hoc BadgeVersion bump + inactive equipment discrepancy
                new OfflineScanItem(postHocEquipScanId, equipQr.Token, "plant-north", "gate-1", GateDirection.Entry, now.AddHours(3), "GRANTED"),
                // Duplicate within the same batch
                new OfflineScanItem(postHocEquipScanId, equipQr.Token, "plant-north", "gate-1", GateDirection.Entry, now.AddHours(3), "GRANTED"),
                // Offline DENIED matching Live DENIED -> NO discrepancy!
                new OfflineScanItem(offlineDeniedMatchScanId, workerQr.Token, "plant-north", "gate-1", GateDirection.Entry, now.AddHours(4), "DENIED"),
                // Expired at ScannedAtUtc even though offline granted
                new OfflineScanItem(expiredAtScanId, workerQr.Token, "plant-north", "gate-1", GateDirection.Entry, now.AddDays(8), "GRANTED"),
                // Tampered signature offline GRANTED
                new OfflineScanItem(forgedTokenScanId, "bad.token.sig", "plant-north", "gate-1", GateDirection.Entry, now.AddHours(5), "GRANTED")
            ]),
            GateNorthA,
            now.AddHours(6));

        Assert.That(batchSync.TotalSubmitted, Is.EqualTo(7));
        Assert.That(batchSync.DuplicateCount, Is.EqualTo(2));
        Assert.That(batchSync.SyncedCount, Is.EqualTo(5));
        Assert.That(batchSync.DiscrepancyCount, Is.EqualTo(4));

        var postHocWorkerRes = batchSync.Results.Single(r => r.ScanId == postHocWorkerScanId && r.SyncStatus == "Synced");
        Assert.That(postHocWorkerRes.HasDiscrepancy, Is.True);
        Assert.That(postHocWorkerRes.DiscrepancyReasons.Any(r => r.StartsWith("POST-HOC-DEFICIENCY:", StringComparison.Ordinal)), Is.True);

        var postHocEquipRes = batchSync.Results.Single(r => r.ScanId == postHocEquipScanId && r.SyncStatus == "Synced");
        Assert.That(postHocEquipRes.HasDiscrepancy, Is.True);
        Assert.That(postHocEquipRes.DiscrepancyReasons.Any(r => r.StartsWith("BADGE-VERSION-SUPERSEDED:", StringComparison.Ordinal)), Is.True);

        var offlineDeniedRes = batchSync.Results.Single(r => r.ScanId == offlineDeniedMatchScanId);
        Assert.That(offlineDeniedRes.HasDiscrepancy, Is.False);
        Assert.That(offlineDeniedRes.LiveOutcome, Is.EqualTo("DENIED"));

        var expiredAtScanRes = batchSync.Results.Single(r => r.ScanId == expiredAtScanId);
        Assert.That(expiredAtScanRes.HasDiscrepancy, Is.True);
        Assert.That(expiredAtScanRes.DiscrepancyReasons.Any(r => r.StartsWith("TOKEN-EXPIRED-AT-SCAN:", StringComparison.Ordinal)), Is.True);

        var forgedRes = batchSync.Results.Single(r => r.ScanId == forgedTokenScanId);
        Assert.That(forgedRes.HasDiscrepancy, Is.True);
        Assert.That(forgedRes.DiscrepancyReasons.Any(r => r.StartsWith("INVALID-SIGNATURE:", StringComparison.Ordinal)), Is.True);
    }

    [Test]
    public async Task MusterProjection_TracksEntryExit_ExpiredExit_MultiSite_OutOfOrderOffline_AndRebuilds()
    {
        var h = CreateHarness();
        var now = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);
        var (workerId, equipId, workerCredId, _) = await SeedClearedTenantAAsync(
            h, now, workerCredDays: 90, equipCredDays: 90);

        var workerQr = await h.TokenService.IssueWorkerQrTokenAsync(TenantA, workerId, "plant-north", now);
        var equipQr = await h.TokenService.IssueEquipmentQrTokenAsync(TenantA, equipId, "plant-south", now);

        // 1. Worker enters plant-north, Equipment enters plant-south
        await h.GateCheckService.ScanAsync(
            TenantA,
            new GateScanRequest(workerQr.Token, "plant-north", "gate-n1", GateDirection.Entry),
            GateAllSitesA,
            now);
        await h.GateCheckService.ScanAsync(
            TenantA,
            new GateScanRequest(equipQr.Token, "plant-south", "gate-s1", GateDirection.Entry),
            GateAllSitesA,
            now.AddMinutes(5));

        var allMuster = await h.GateCheckService.GetMusterAsync(TenantA);
        Assert.That(allMuster.TotalOnSite, Is.EqualTo(2));
        Assert.That(allMuster.WorkersOnSite, Is.EqualTo(1));
        Assert.That(allMuster.EquipmentOnSite, Is.EqualTo(1));

        var northMuster = await h.GateCheckService.GetMusterAsync(TenantA, "plant-north");
        Assert.That(northMuster.TotalOnSite, Is.EqualTo(1));
        Assert.That(northMuster.Entries[0].SubjectId, Is.EqualTo(workerId.ToString()));

        var southMuster = await h.GateCheckService.GetMusterAsync(TenantA, "plant-south");
        Assert.That(southMuster.TotalOnSite, Is.EqualTo(1));
        Assert.That(southMuster.Entries[0].SubjectId, Is.EqualTo(equipId.ToString()));

        // 2. Forged exit scan MUST NOT remove worker from muster
        await h.GateCheckService.ScanAsync(
            TenantA,
            new GateScanRequest("forged.qr.token", "plant-north", "gate-n1", GateDirection.Exit),
            GateAllSitesA,
            now.AddMinutes(10));
        Assert.That((await h.GateCheckService.GetMusterAsync(TenantA, "plant-north")).TotalOnSite, Is.EqualTo(1));

        // 3. Revoke worker credential while on-site; online Exit scan with valid signature checks worker OUT of muster
        //    even though gate log records Outcome == "DENIED"!
        await h.Bus.SendAsync(new RevokeCredentialCommand(workerCredId, TenantA, 1, "Expired mid-shift", ReviewerA));
        var exitWhileDenied = await h.GateCheckService.ScanAsync(
            TenantA,
            new GateScanRequest(workerQr.Token, "plant-north", "gate-n1", GateDirection.Exit),
            GateAllSitesA,
            now.AddMinutes(20));
        Assert.That(exitWhileDenied.Outcome, Is.EqualTo("DENIED"));
        Assert.That((await h.GateCheckService.GetMusterAsync(TenantA, "plant-north")).TotalOnSite, Is.EqualTo(0));

        // 4. Out-of-order offline Entry at T1 < T2 (now + 10m < now + 20m) MUST NOT put worker back on-site
        await h.GateCheckService.SyncOfflineScansAsync(
            TenantA,
            new OfflineScanSyncRequest([
                new OfflineScanItem(Guid.NewGuid(), workerQr.Token, "plant-north", "gate-n1", GateDirection.Entry, now.AddMinutes(10), "GRANTED")
            ]),
            GateAllSitesA,
            now.AddMinutes(25));
        Assert.That((await h.GateCheckService.GetMusterAsync(TenantA, "plant-north")).TotalOnSite, Is.EqualTo(0));

        // 5. Same-timestamp offline Entry + Exit on plant-south for equipment (already on-site): Entry sorts before Exit -> final state checked out
        var sameTs = now.AddMinutes(30);
        await h.GateCheckService.SyncOfflineScansAsync(
            TenantA,
            new OfflineScanSyncRequest([
                new OfflineScanItem(Guid.NewGuid(), equipQr.Token, "plant-south", "gate-s1", GateDirection.Exit, sameTs, "GRANTED"),
                new OfflineScanItem(Guid.NewGuid(), equipQr.Token, "plant-south", "gate-s1", GateDirection.Entry, sameTs, "GRANTED")
            ]),
            GateAllSitesA,
            now.AddMinutes(35));
        Assert.That((await h.GateCheckService.GetMusterAsync(TenantA, "plant-south")).TotalOnSite, Is.EqualTo(0));

        // 6. Re-entry: re-submit & approve worker credential and scan Entry again -> back on-site!
        var newCredId = Guid.NewGuid();
        await h.Bus.SendAsync(new SubmitCredentialCommand(
            newCredId, TenantA, "apex-contractors", RuleSubjectScope.Worker, workerId.ToString(),
            "WORK-INS", "tenants/acme-plant/work2.pdf", "ccc", "work2.pdf", "application/pdf", "W-2",
            now, now.AddDays(90), ContractorAdminApex));
        await h.Bus.SendAsync(new ApproveCredentialCommand(
            newCredId, TenantA, 0, now.AddDays(90), "Renewed", ReviewerA));
        await h.GateCheckService.ScanAsync(
            TenantA,
            new GateScanRequest(workerQr.Token, "plant-north", "gate-n1", GateDirection.Entry),
            GateAllSitesA,
            now.AddMinutes(40));

        var musterBeforeRebuild = await h.GateCheckService.GetMusterAsync(TenantA);
        var logsBeforeRebuild = await h.GateCheckService.GetGateLogsAsync(TenantA);
        Assert.That(musterBeforeRebuild.TotalOnSite, Is.EqualTo(1));
        Assert.That(musterBeforeRebuild.Entries[0].SubjectId, Is.EqualTo(workerId.ToString()));

        // 7. Rebuild read store from canonical event store -> identical logs and muster state!
        await h.Projector.RebuildFromStoreAsync(h.EventStore);

        var musterAfterRebuild = await h.GateCheckService.GetMusterAsync(TenantA);
        var logsAfterRebuild = await h.GateCheckService.GetGateLogsAsync(TenantA);
        Assert.That(musterAfterRebuild.TotalOnSite, Is.EqualTo(musterBeforeRebuild.TotalOnSite));
        Assert.That(musterAfterRebuild.Entries[0].EntryScanId, Is.EqualTo(musterBeforeRebuild.Entries[0].EntryScanId));
        Assert.That(logsAfterRebuild.TotalLogsReturned, Is.EqualTo(logsBeforeRebuild.TotalLogsReturned));
        Assert.That(logsAfterRebuild.ChainIntegrityValid, Is.True);

        // 8. Revocations feed reflects active/suspended subjects and badge versions
        await h.Bus.SendAsync(new ChangeEquipmentStatusCommand(equipId, TenantA, 0, EquipmentStatus.Revoked, "Decommissioned", ReviewerA));
        var revocations = await h.GateCheckService.GetRevocationsAsync(TenantA);
        Assert.That(revocations.AllSubjects, Has.Count.EqualTo(2));
        Assert.That(revocations.RevokedOrInactive.Single().SubjectId, Is.EqualTo(equipId.ToString()));
        Assert.That(revocations.RevokedOrInactive.Single().BadgeVersion, Is.EqualTo(2));
    }

    [Test]
    [Explicit("Requires a running MongoDB instance at mongodb://localhost:27017")]
    [Category("Integration")]
    public async Task MongoStores_PersistSigningKeys_GateLogs_AndMusterAcrossRebuild()
    {
        var connectionString = Environment.GetEnvironmentVariable("DOCUMENTA_MONGODB_URI") ?? "mongodb://localhost:27017";
        var dbName = $"documenta_gp_p3_it_{Guid.NewGuid():N}";
        var client = new MongoClient(connectionString);
        var db = client.GetDatabase(dbName);

        try
        {
            var bus = new InMemoryBus();
            var eventStore = new MongoStore(db, bus);
            await eventStore.EnsureIndexesAsync();

            var mongoReadStore = new MongoGatePassReadStore(db);
            await mongoReadStore.EnsureIndexesAsync();

            var mongoKeyStore = new MongoTenantSigningKeyStore(db);
            await mongoKeyStore.EnsureIndexesAsync();

            var projector = new GatePassReadModelProjector(mongoReadStore);
            projector.RegisterOn(bus);

            var gpHandlers = new GatePassCommandHandlers(
                new Repository<ComplianceProfileAggregate>(eventStore),
                new Repository<ContractorOrgAggregate>(eventStore),
                new Repository<ContractorWorkerAggregate>(eventStore),
                new Repository<EquipmentAssetAggregate>(eventStore),
                new Repository<ComplianceCredentialAggregate>(eventStore));
            gpHandlers.RegisterOn(bus);

            var gateHandlers = new GateCheckCommandHandlers(new Repository<GateCheckAggregate>(eventStore));
            gateHandlers.RegisterOn(bus);

            var evaluator = new ClearanceEvaluator(mongoReadStore);
            var tokenService = new GateQrTokenService(mongoKeyStore, mongoReadStore, evaluator);
            var gateService = new GateCheckService(bus, mongoReadStore, evaluator, tokenService, eventStore);

            var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
            var profileId = Guid.NewGuid();
            await bus.SendAsync(new CreateComplianceProfileCommand(profileId, TenantA, "base", "Base", "Base", HostAdminA));
            var orgAggId = Guid.NewGuid();
            await bus.SendAsync(new RegisterContractorOrgCommand(
                orgAggId, TenantA, "apex-contractors", "Apex", "T1", false, ["plant-north"], null, null, HostAdminA));
            var workerId = Guid.NewGuid();
            await bus.SendAsync(new RegisterWorkerCommand(
                workerId, TenantA, "apex-contractors", "Mongo Worker", "M-1", ["base"], null, HostAdminA));

            var qr = await tokenService.IssueWorkerQrTokenAsync(TenantA, workerId, "plant-north", now);
            await gateService.ScanAsync(TenantA, new GateScanRequest(qr.Token, "plant-north", "gate-1", GateDirection.Entry), GateNorthA, now);

            var muster = await gateService.GetMusterAsync(TenantA, "plant-north");
            Assert.That(muster.TotalOnSite, Is.EqualTo(1));

            await projector.RebuildFromStoreAsync(eventStore);
            var rebuiltMuster = await gateService.GetMusterAsync(TenantA, "plant-north");
            var rebuiltLogs = await gateService.GetGateLogsAsync(TenantA, "plant-north");
            Assert.That(rebuiltMuster.TotalOnSite, Is.EqualTo(1));
            Assert.That(rebuiltLogs.TotalLogsReturned, Is.EqualTo(1));
            Assert.That(rebuiltLogs.ChainIntegrityValid, Is.True);
        }
        finally
        {
            await client.DropDatabaseAsync(dbName);
        }
    }
}
