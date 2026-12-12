using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using MongoDB.Driver;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class GatePassDomainAndClearanceTests
{
    private const string TenantA = "acme-plant";
    private const string TenantB = "beta-refinery";

    private static readonly TenantActorContext HostAdminA = new(
        "alice", "Alice Chen", TenantA, null, null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext ReviewerA = new(
        "bob", "Bob Martinez", TenantA, null, null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext HostAdminAndReviewerA = new(
        "dual", "Dual Admin", TenantA, null, null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin, GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext ContractorAdminApex = new(
        "contractor1", "Apex Safety Lead", null, "apex-contractors", null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    private static readonly TenantActorContext HostAdminB = new(
        "beta-admin", "Beta Admin", TenantB, null, null, [TenantB],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private sealed record TestHarness(
        InMemoryBus Bus,
        InMemoryEventStore EventStore,
        InMemoryGatePassReadStore ReadStore,
        ClearanceEvaluator Evaluator);

    private static TestHarness CreateHarness()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        var projector = new GatePassReadModelProjector(readStore);
        projector.RegisterOn(bus);

        var handlers = new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore));
        handlers.RegisterOn(bus);

        return new TestHarness(bus, eventStore, readStore, new ClearanceEvaluator(readStore));
    }

    [Test]
    public async Task ComplianceProfile_AddsRemovesAndRejectsDuplicateRules()
    {
        var h = CreateHarness();
        var profileId = Guid.NewGuid();

        await h.Bus.SendAsync(new CreateComplianceProfileCommand(
            profileId, TenantA, "work-at-height", "Work at Height", "Height rules", HostAdminA));

        await h.Bus.SendAsync(new AddComplianceRuleCommand(
            profileId, TenantA, 0, "WORK-AT-HEIGHT-INS", "Height Insurance",
            RuleSubjectScope.Worker, true, 30, true, HostAdminA));

        var ex = Assert.ThrowsAsync<DomainError>(() => h.Bus.SendAsync(new AddComplianceRuleCommand(
            profileId, TenantA, 1, "work-at-height-ins", "Duplicate Rule",
            RuleSubjectScope.Worker, true, 30, true, HostAdminA)));
        Assert.That(ex!.Name, Is.EqualTo("duplicate-rule"));

        await h.Bus.SendAsync(new RemoveComplianceRuleCommand(profileId, TenantA, 1, "WORK-AT-HEIGHT-INS", HostAdminA));

        var view = await h.ReadStore.GetProfileByIdAsync(TenantA, profileId);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Rules, Is.Empty);
        Assert.That(view.Version, Is.EqualTo(2));
    }

    [Test]
    public async Task WorkAtHeight_And_AutomatedLadder_EnforceCompanyInheritanceAndExpiryWindow()
    {
        var h = CreateHarness();
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        // Profiles
        var heightProfileId = Guid.NewGuid();
        await h.Bus.SendAsync(new CreateComplianceProfileCommand(
            heightProfileId, TenantA, "work-at-height", "Work at Height", "Height work", HostAdminA));
        await h.Bus.SendAsync(new AddComplianceRuleCommand(
            heightProfileId, TenantA, 0, "GEN-LIABILITY-INS", "General Liability Insurance",
            RuleSubjectScope.ContractorOrg, true, 30, true, HostAdminA));
        await h.Bus.SendAsync(new AddComplianceRuleCommand(
            heightProfileId, TenantA, 1, "WORK-AT-HEIGHT-INS", "Work-at-Height Insurance",
            RuleSubjectScope.Worker, true, 30, true, HostAdminA));

        var ladderProfileId = Guid.NewGuid();
        await h.Bus.SendAsync(new CreateComplianceProfileCommand(
            ladderProfileId, TenantA, "automated-ladder", "Automated Ladder", "Ladder ops", HostAdminA));
        await h.Bus.SendAsync(new AddComplianceRuleCommand(
            ladderProfileId, TenantA, 0, "LADDER-OPS-CERT", "Operational Certification",
            RuleSubjectScope.Equipment, true, 30, true, HostAdminA));

        // Org + Worker + Equipment
        var orgAggId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterContractorOrgCommand(
            orgAggId, TenantA, "apex-contractors", "Apex LLC", "TAX-1", false,
            ["plant-north"], now.AddDays(-10), now.AddDays(300), HostAdminA));

        var workerId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterWorkerCommand(
            workerId, TenantA, "apex-contractors", "Juan Perez", "ID-100",
            ["work-at-height"], null, ContractorAdminApex));

        var ladderId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterEquipmentCommand(
            ladderId, TenantA, "apex-contractors", "Automated Ladder", "SN-42", "Ladder #42",
            ["automated-ladder"], ContractorAdminApex));

        // 1. Before any documents -> DENIED with 2 deficiencies for worker and 1 for ladder
        var workerDenied = await h.Evaluator.EvaluateWorkerAsync(TenantA, workerId, "plant-north", now);
        Assert.That(workerDenied.IsGranted, Is.False);
        Assert.That(workerDenied.Status, Is.EqualTo(ClearanceStatus.Denied));
        Assert.That(workerDenied.Deficiencies.Select(d => d.RuleCode),
            Is.EquivalentTo(new[] { "GEN-LIABILITY-INS", "WORK-AT-HEIGHT-INS" }));

        var ladderDenied = await h.Evaluator.EvaluateEquipmentAsync(TenantA, ladderId, "plant-north", now);
        Assert.That(ladderDenied.IsGranted, Is.False);
        Assert.That(ladderDenied.Deficiencies.Single().RuleCode, Is.EqualTo("LADDER-OPS-CERT"));

        // 2. Wrong site -> SITE-NOT-AUTHORIZED
        var wrongSite = await h.Evaluator.EvaluateWorkerAsync(TenantA, workerId, "plant-south", now);
        Assert.That(wrongSite.Deficiencies.Any(d => d.RuleCode == "SITE-NOT-AUTHORIZED"), Is.True);

        // 3. Submit company GL insurance + worker height insurance (not yet approved -> still DENIED)
        var glCredId = Guid.NewGuid();
        await h.Bus.SendAsync(new SubmitCredentialCommand(
            glCredId, TenantA, "apex-contractors", RuleSubjectScope.ContractorOrg, "apex-contractors",
            "GEN-LIABILITY-INS", "tenants/acme-plant/gl.pdf", "abc", "gl.pdf", "application/pdf", "GL-1",
            now.AddDays(-5), now.AddDays(180), ContractorAdminApex));

        var whCredId = Guid.NewGuid();
        await h.Bus.SendAsync(new SubmitCredentialCommand(
            whCredId, TenantA, "apex-contractors", RuleSubjectScope.Worker, workerId.ToString(),
            "WORK-AT-HEIGHT-INS", "tenants/acme-plant/wh.pdf", "def", "wh.pdf", "application/pdf", "WH-1",
            now.AddDays(-5), now.AddDays(90), ContractorAdminApex));

        var pendingDecision = await h.Evaluator.EvaluateWorkerAsync(TenantA, workerId, "plant-north", now);
        Assert.That(pendingDecision.IsGranted, Is.False);
        Assert.That(pendingDecision.Deficiencies.All(d => d.Reason.Contains("pending compliance review")), Is.True);

        // 4. Approve both credentials -> CLEARED with ValidUntilUtc == min(90d, 180d, 300d) = now + 90d
        await h.Bus.SendAsync(new ApproveCredentialCommand(glCredId, TenantA, 0, now.AddDays(180), "OK", ReviewerA));
        await h.Bus.SendAsync(new ApproveCredentialCommand(whCredId, TenantA, 0, now.AddDays(90), "OK", ReviewerA));

        var cleared = await h.Evaluator.EvaluateWorkerAsync(TenantA, workerId, "plant-north", now);
        Assert.That(cleared.IsGranted, Is.True);
        Assert.That(cleared.Status, Is.EqualTo(ClearanceStatus.Cleared));
        Assert.That(cleared.ValidUntilUtc, Is.EqualTo(now.AddDays(90)));
        Assert.That(cleared.Warnings, Is.Empty);

        // 5. Evaluate 70 days later (20 days before height insurance expires -> ExpiringSoon warning)
        var expiringSoon = await h.Evaluator.EvaluateWorkerAsync(TenantA, workerId, "plant-north", now.AddDays(70));
        Assert.That(expiringSoon.IsGranted, Is.True);
        Assert.That(expiringSoon.Status, Is.EqualTo(ClearanceStatus.ExpiringSoon));
        Assert.That(expiringSoon.Warnings.Single().RuleCode, Is.EqualTo("WORK-AT-HEIGHT-INS"));

        // 6. Evaluate 95 days later (expired -> DENIED)
        var expired = await h.Evaluator.EvaluateWorkerAsync(TenantA, workerId, "plant-north", now.AddDays(95));
        Assert.That(expired.IsGranted, Is.False);
        Assert.That(expired.Deficiencies.Single().Reason, Does.Contain("expired on"));

        // 7. Approve Ladder cert -> CLEARED; then Quarantine ladder -> DENIED & BadgeVersion bumped to 2
        var ladderCredId = Guid.NewGuid();
        await h.Bus.SendAsync(new SubmitCredentialCommand(
            ladderCredId, TenantA, "apex-contractors", RuleSubjectScope.Equipment, ladderId.ToString(),
            "LADDER-OPS-CERT", "tenants/acme-plant/lad.pdf", "ghi", "lad.pdf", "application/pdf", "LAD-42",
            now.AddDays(-1), now.AddDays(200), ContractorAdminApex));
        await h.Bus.SendAsync(new ApproveCredentialCommand(ladderCredId, TenantA, 0, now.AddDays(200), "Verified", ReviewerA));

        var ladderCleared = await h.Evaluator.EvaluateEquipmentAsync(TenantA, ladderId, "plant-north", now);
        Assert.That(ladderCleared.IsGranted, Is.True);
        Assert.That(ladderCleared.BadgeVersion, Is.EqualTo(1));

        await h.Bus.SendAsync(new ChangeEquipmentStatusCommand(
            ladderId, TenantA, 0, EquipmentStatus.MaintenanceHold, "Hydraulic leak reported", ReviewerA));

        var ladderQuarantined = await h.Evaluator.EvaluateEquipmentAsync(TenantA, ladderId, "plant-north", now);
        Assert.That(ladderQuarantined.IsGranted, Is.False);
        Assert.That(ladderQuarantined.BadgeVersion, Is.EqualTo(2));
        Assert.That(ladderQuarantined.Deficiencies.Single().RuleCode, Is.EqualTo("SUBJECT-INACTIVE"));

        // 8. Verify SHA-256 chain integrity across all GatePass streams
        var integrity = await h.EventStore.VerifyIntegrityAsync();
        Assert.That(integrity.IsValid, Is.True);
        Assert.That(integrity.VerifiedEvents, Is.GreaterThan(10));
    }

    [Test]
    public async Task SoloContractor_And_EmergencyWaiver_EnforceLimitsAndAuditing()
    {
        var h = CreateHarness();
        var now = DateTimeOffset.UtcNow;

        var profileId = Guid.NewGuid();
        await h.Bus.SendAsync(new CreateComplianceProfileCommand(
            profileId, TenantA, "base-entry", "Base Entry", "Base", HostAdminA));
        await h.Bus.SendAsync(new AddComplianceRuleCommand(
            profileId, TenantA, 0, "WORK-AT-HEIGHT-INS", "Height Insurance",
            RuleSubjectScope.Worker, true, 15, true, HostAdminA));

        var orgAggId = Guid.NewGuid();
        var workerId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterSoloContractorCommand(
            orgAggId, workerId, TenantA, "solo-mendez", "Carlos Mendez", "TAX-20", "ID-20",
            ["plant-north"], ["base-entry"], now.AddDays(-1), now.AddDays(60), null, HostAdminA));

        var summary = await h.ReadStore.GetSummaryAsync(TenantA);
        Assert.That(summary.ContractorOrgsCount, Is.EqualTo(1));
        Assert.That(summary.SoloContractorsCount, Is.EqualTo(1));
        Assert.That(summary.WorkersCount, Is.EqualTo(1));

        // Non-HostAdmin cannot grant a waiver
        var forbiddenEx = Assert.ThrowsAsync<DomainError>(() => h.Bus.SendAsync(new GrantWorkerWaiverCommand(
            workerId, TenantA, 0, "WORK-AT-HEIGHT-INS", now.AddHours(24), "Urgent repair", ReviewerA)));
        Assert.That(forbiddenEx!.Name, Is.EqualTo("tenant-forbidden"));

        // Waiver exceeding 72h cap is rejected
        var durationEx = Assert.ThrowsAsync<DomainError>(() => h.Bus.SendAsync(new GrantWorkerWaiverCommand(
            workerId, TenantA, 0, "WORK-AT-HEIGHT-INS", now.AddHours(96), "Too long", HostAdminA)));
        Assert.That(durationEx!.Name, Is.EqualTo("invalid-waiver-duration"));

        // Valid 24h emergency waiver grants temporary clearance
        var waiverExpiry = now.AddHours(24);
        await h.Bus.SendAsync(new GrantWorkerWaiverCommand(
            workerId, TenantA, 0, "WORK-AT-HEIGHT-INS", waiverExpiry, "Emergency transformer repair", HostAdminA));

        var waivedDecision = await h.Evaluator.EvaluateWorkerAsync(TenantA, workerId, "plant-north", now);
        Assert.That(waivedDecision.IsGranted, Is.True);
        Assert.That(waivedDecision.UsedTemporaryWaiver, Is.True);
        Assert.That(waivedDecision.Status, Is.EqualTo(ClearanceStatus.ExpiringSoon));
        Assert.That(waivedDecision.ValidUntilUtc, Is.EqualTo(waiverExpiry));

        // After waiver expires -> DENIED again
        var afterWaiver = await h.Evaluator.EvaluateWorkerAsync(TenantA, workerId, "plant-north", waiverExpiry.AddMinutes(1));
        Assert.That(afterWaiver.IsGranted, Is.False);
    }

    [Test]
    public async Task FourEyesApproval_And_CrossTenantIsolation_AreEnforced()
    {
        var h = CreateHarness();
        var now = DateTimeOffset.UtcNow;

        // Dual-role actor submits a credential, then tries to self-approve -> blocked!
        var credId = Guid.NewGuid();
        await h.Bus.SendAsync(new SubmitCredentialCommand(
            credId, TenantA, "apex-contractors", RuleSubjectScope.ContractorOrg, "apex-contractors",
            "GEN-LIABILITY-INS", "tenants/acme-plant/gl.pdf", "abc", "gl.pdf", "application/pdf", null,
            now, now.AddDays(90), HostAdminAndReviewerA));

        var selfApproveEx = Assert.ThrowsAsync<DomainError>(() => h.Bus.SendAsync(
            new ApproveCredentialCommand(credId, TenantA, 0, now.AddDays(90), "Self approve", HostAdminAndReviewerA)));
        Assert.That(selfApproveEx!.Name, Is.EqualTo("four-eyes-violation"));

        // Independent reviewer in Tenant A succeeds
        await h.Bus.SendAsync(new ApproveCredentialCommand(credId, TenantA, 0, now.AddDays(90), "Verified", ReviewerA));

        // Cross-tenant admin (Tenant B) cannot touch Tenant A's credential or create Tenant A profiles
        var crossTenantProfileEx = Assert.ThrowsAsync<DomainError>(() => h.Bus.SendAsync(
            new CreateComplianceProfileCommand(Guid.NewGuid(), TenantA, "hack", "Hack", "Hack", HostAdminB)));
        Assert.That(crossTenantProfileEx!.Name, Is.EqualTo("tenant-forbidden"));

        var crossTenantRevokeEx = Assert.ThrowsAsync<DomainError>(() => h.Bus.SendAsync(
            new RevokeCredentialCommand(credId, TenantB, 1, "Cross-tenant attack", HostAdminB)));
        Assert.That(crossTenantRevokeEx!.Name, Is.EqualTo("tenant-forbidden"));
    }

    [Test]
    [Explicit("Requires a running MongoDB instance at mongodb://localhost:27017")]
    [Category("Integration")]
    public async Task MongoGatePassReadStore_PersistsProjectsAndEnforcesTenantIsolation()
    {
        var connectionString = Environment.GetEnvironmentVariable("DOCUMENTA_MONGODB_URI") ?? "mongodb://localhost:27017";
        var dbName = $"documenta_gp_it_{Guid.NewGuid():N}";
        var client = new MongoClient(connectionString);
        var db = client.GetDatabase(dbName);

        try
        {
            var bus = new InMemoryBus();
            var eventStore = new MongoStore(db, bus);
            await eventStore.EnsureIndexesAsync();

            var mongoReadStore = new MongoGatePassReadStore(db);
            await mongoReadStore.EnsureIndexesAsync();

            var projector = new GatePassReadModelProjector(mongoReadStore);
            projector.RegisterOn(bus);

            var handlers = new GatePassCommandHandlers(
                new Repository<ComplianceProfileAggregate>(eventStore),
                new Repository<ContractorOrgAggregate>(eventStore),
                new Repository<ContractorWorkerAggregate>(eventStore),
                new Repository<EquipmentAssetAggregate>(eventStore),
                new Repository<ComplianceCredentialAggregate>(eventStore));
            handlers.RegisterOn(bus);

            var profileId = Guid.NewGuid();
            await bus.SendAsync(new CreateComplianceProfileCommand(
                profileId, TenantA, "work-at-height", "Work at Height", "Mongo test", HostAdminA));
            await bus.SendAsync(new AddComplianceRuleCommand(
                profileId, TenantA, 0, "WORK-AT-HEIGHT-INS", "Height Ins",
                RuleSubjectScope.Worker, true, 30, true, HostAdminA));

            var loadedTenantA = await mongoReadStore.GetProfilesAsync(TenantA);
            var loadedTenantB = await mongoReadStore.GetProfilesAsync(TenantB);

            Assert.That(loadedTenantA, Has.Count.EqualTo(1));
            Assert.That(loadedTenantA[0].Rules, Has.Count.EqualTo(1));
            Assert.That(loadedTenantB, Is.Empty);

            // Rebuild from canonical Mongo event store preserves exact state
            await projector.RebuildFromStoreAsync(eventStore);
            var rebuilt = await mongoReadStore.GetProfileByIdAsync(TenantA, profileId);
            Assert.That(rebuilt, Is.Not.Null);
            Assert.That(rebuilt!.Rules.Single().RuleCode, Is.EqualTo("WORK-AT-HEIGHT-INS"));

            var integrity = await eventStore.VerifyIntegrityAsync();
            Assert.That(integrity.IsValid, Is.True);
        }
        finally
        {
            await client.DropDatabaseAsync(dbName);
        }
    }
}
