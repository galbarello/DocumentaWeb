using System.Text;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web.Ai;
using MongoDB.Driver;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class Phase7AiAndFieldExecutionTests
{
    private const string TenantId = "acme-plant";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext ContractorWorkerActor = new(
        "worker1", "Juan Perez", null, "apex-contractors", null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.ContractorWorker });

    private static readonly ActorContext DocEditor = new("alice", "Alice Chen", DocumentRole.Editor);
    private static readonly ActorContext DocApprover = new("bob", "Bob Martinez", DocumentRole.Approver);

    private sealed class CapturingNotificationDispatcher : INotificationDispatcher
    {
        public List<NotificationPayload> Sent { get; } = [];

        public Task DispatchAsync(NotificationPayload payload, CancellationToken ct = default)
        {
            Sent.Add(payload);
            return Task.CompletedTask;
        }
    }

    [Test]
    public async Task LocalHeuristicPreVerifier_ExtractsPolicyTaxIdExpiryAndFlagsMismatches()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var gpStore = new InMemoryGatePassReadStore();
        new GatePassReadModelProjector(gpStore).RegisterOn(bus);

        var handlers = new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore));
        handlers.RegisterOn(bus);

        var blobs = new InMemoryBlobStorage(new BlobStorageOptions());
        var pdfBytes = Encoding.UTF8.GetBytes(
            "%PDF-1.4\nCERTIFICATE OF WORK AT HEIGHT INSURANCE\nPolicy No: POL-ACTUAL-9988\nCUIT: 30-71234567-9\nValid Until: 2028-06-30\nCoverage: Work at Height & ART");
        await using var ms = new MemoryStream(pdfBytes);
        var stored = await blobs.PutEvidenceAsync(TenantId, ms, "art-cert.pdf", "application/pdf");

        var credId = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            credId, TenantId, "apex-contractors", RuleSubjectScope.Worker, Guid.NewGuid().ToString(),
            "WORK-AT-HEIGHT-INS", stored.StorageKey, stored.Sha256Hex, stored.FileName, stored.ContentType,
            policyNumber: "POL-DECLARED-0001",
            issuedAtUtc: DateTimeOffset.UtcNow.AddDays(-5),
            expiresAtUtc: new DateTimeOffset(2029, 12, 31, 0, 0, 0, TimeSpan.Zero),
            actor: HostAdmin));

        var preVerifyStore = new InMemoryDocumentPreVerificationStore();
        var coordinator = new CredentialPreVerificationCoordinator(
            gpStore, blobs, new LocalHeuristicPreVerifier(), preVerifyStore);

        var result = await coordinator.PreVerifyCredentialAsync(TenantId, credId);

        Assert.That(result.Provider, Is.EqualTo("heuristic-local"));
        Assert.That(result.ExtractedPolicyNumber, Is.EqualTo("POL-ACTUAL-9988"));
        Assert.That(result.ExtractedTaxId, Is.EqualTo("30-71234567-9"));
        Assert.That(result.ExtractedExpiresAtUtc, Is.Not.Null);
        Assert.That(result.ExtractedExpiresAtUtc!.Value.Date, Is.EqualTo(new DateTime(2028, 6, 30)));
        Assert.That(result.ConfidenceScore, Is.GreaterThanOrEqualTo(0.75));
        Assert.That(result.Mismatches, Has.Count.EqualTo(2));
        Assert.That(result.Mismatches.Any(m => m.Contains("Policy number mismatch", StringComparison.OrdinalIgnoreCase)), Is.True);
        Assert.That(result.Mismatches.Any(m => m.Contains("Expiry date mismatch", StringComparison.OrdinalIgnoreCase)), Is.True);

        var persisted = await preVerifyStore.GetAsync(TenantId, credId);
        Assert.That(persisted, Is.Not.Null);
        Assert.That(persisted!.ExtractedPolicyNumber, Is.EqualTo("POL-ACTUAL-9988"));
    }

    [Test]
    public async Task PolicyAcknowledgementGating_DeniesUntilAcknowledgedAndInvalidatesOnNewPublishedPolicyVersion()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);

        var docReadStore = new InMemoryDocumentReadStore();
        new DocumentReadModelProjector(docReadStore).RegisterOn(bus);
        var timeTravel = new DocumentTimeTravelService(eventStore);
        new DocumentCommandHandlers(new Repository<DocumentAggregate>(eventStore), timeTravel).RegisterOn(bus);

        var gpStore = new InMemoryGatePassReadStore();
        new GatePassReadModelProjector(gpStore).RegisterOn(bus);
        new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore)).RegisterOn(bus);

        var evaluator = new ClearanceEvaluator(gpStore, docReadStore);

        // 1. Create and publish Host Safety Policy (v1) via four-eyes workflow
        var policyId = Guid.NewGuid();
        await bus.SendAsync(new CreateDocumentCommand(policyId, "Site LOTO Safety Policy", "Lock out, tag out.", DocEditor, "Initial safety SOP"));
        var draft = docReadStore.GetDocument(policyId)!;
        await bus.SendAsync(new SubmitForReviewCommand(policyId, draft.Version, 180, DocEditor, "Ready for review"));
        var inReview = docReadStore.GetDocument(policyId)!;
        await bus.SendAsync(new ApproveAndPublishCommand(policyId, inReview.Version, 180, DocApprover, "Approved v1"));
        var publishedV1 = docReadStore.GetDocument(policyId)!;
        Assert.That(publishedV1.Status, Is.EqualTo(DocumentStatus.Published));

        // 2. Create compliance profile requiring POLICY-ACK:{policyId}
        var profileId = Guid.NewGuid();
        var ruleCode = $"{ClearanceEvaluator.PolicyAcknowledgementRulePrefix}{policyId}";
        await bus.SendAsync(new CreateComplianceProfileCommand(profileId, TenantId, "loto-site", "LOTO Site Entry", "Requires LOTO policy ack", HostAdmin));
        var profile = await gpStore.GetProfileByIdAsync(TenantId, profileId);
        await bus.SendAsync(new AddComplianceRuleCommand(profileId, TenantId, profile!.Version, ruleCode, "Acknowledge Site LOTO Safety Policy", RuleSubjectScope.Worker, false, 0, true, HostAdmin));

        // 3. Register Contractor Org & Worker assigned to loto-site
        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantId, "apex-contractors", "Apex Services", "30-11111111-1", false, ["plant-north"], null, null, HostAdmin));
        var workerId = Guid.NewGuid();
        await bus.SendAsync(new RegisterWorkerCommand(
            workerId, TenantId, "apex-contractors", "Juan Perez", "DNI-1001", ["loto-site"], null, HostAdmin));

        // 4. Before acknowledgement => DENIED
        var beforeDecision = await evaluator.EvaluateWorkerAsync(TenantId, workerId, "plant-north");
        Assert.That(beforeDecision.IsGranted, Is.False);
        Assert.That(beforeDecision.Deficiencies.Any(d => d.RuleCode.Equals(ruleCode, StringComparison.OrdinalIgnoreCase)), Is.True);

        // 5. Worker acknowledges published v1 => CLEARED
        var worker = (await gpStore.GetWorkerByIdAsync(TenantId, workerId))!;
        await bus.SendAsync(new AcknowledgeWorkerPolicyCommand(
            workerId, TenantId, worker.Version, policyId, publishedV1.Version, publishedV1.Title, ContractorWorkerActor));

        var afterAckV1 = await evaluator.EvaluateWorkerAsync(TenantId, workerId, "plant-north");
        Assert.That(afterAckV1.IsGranted, Is.True);

        // 6. Host updates the published policy => version increments while Published, AUTOMATICALLY REVOKING worker clearance until re-acknowledged!
        await bus.SendAsync(new UpdateDocumentContentCommand(policyId, "Updated LOTO rules with arc-flash clause.", publishedV1.Version, DocEditor, "Annual update"));
        var publishedV2 = docReadStore.GetDocument(policyId)!;
        Assert.That(publishedV2.Status, Is.EqualTo(DocumentStatus.Published));
        Assert.That(publishedV2.Version, Is.GreaterThan(publishedV1.Version));

        var afterPolicyUpdate = await evaluator.EvaluateWorkerAsync(TenantId, workerId, "plant-north");
        Assert.That(afterPolicyUpdate.IsGranted, Is.False);
        Assert.That(afterPolicyUpdate.Deficiencies[0].Reason, Does.Contain("re-acknowledge"));

        // 7. Worker re-acknowledges v2 => CLEARED again
        worker = (await gpStore.GetWorkerByIdAsync(TenantId, workerId))!;
        await bus.SendAsync(new AcknowledgeWorkerPolicyCommand(
            workerId, TenantId, worker.Version, policyId, publishedV2.Version, publishedV2.Title, ContractorWorkerActor));

        var afterAckV2 = await evaluator.EvaluateWorkerAsync(TenantId, workerId, "plant-north");
        Assert.That(afterAckV2.IsGranted, Is.True);
    }

    [Test]
    public async Task EquipmentPreUseChecklist_PassKeepsOperational_CriticalFailureTriggersMaintenanceHoldAndBumpsBadgeVersion()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var gpStore = new InMemoryGatePassReadStore();
        new GatePassReadModelProjector(gpStore).RegisterOn(bus);

        var notifications = new CapturingNotificationDispatcher();
        new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore),
            notifications).RegisterOn(bus);

        var evaluator = new ClearanceEvaluator(gpStore);

        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantId, "apex-contractors", "Apex Services", "30-11111111-1", false, ["plant-north"], null, null, HostAdmin));

        var equipmentId = Guid.NewGuid();
        await bus.SendAsync(new RegisterEquipmentCommand(
            equipmentId, TenantId, "apex-contractors", "Scissor Lift", "SL-900", "Genie GS-2632", [], HostAdmin));

        // 1. Record a PASSING daily pre-use checklist => stays Operational, BadgeVersion stays 1
        var eq = (await gpStore.GetEquipmentByIdAsync(TenantId, equipmentId))!;
        await bus.SendAsync(new RecordEquipmentPreUseCheckCommand(
            Guid.NewGuid(),
            equipmentId,
            TenantId,
            eq.Version,
            [
                new ChecklistItemAnswer("HYDRAULICS", "Hydraulics & Structure", Passed: true, IsCritical: true),
                new ChecklistItemAnswer("BRAKES", "Brakes & Stabilizers", Passed: true, IsCritical: true)
            ],
            ContractorWorkerActor));

        eq = (await gpStore.GetEquipmentByIdAsync(TenantId, equipmentId))!;
        Assert.That(eq.Status, Is.EqualTo(EquipmentStatus.Operational));
        Assert.That(eq.BadgeVersion, Is.EqualTo(1));
        Assert.That(eq.LastPreUseCheckPassed, Is.True);
        Assert.That((await evaluator.EvaluateEquipmentAsync(TenantId, equipmentId)).IsGranted, Is.True);
        Assert.That(notifications.Sent, Is.Empty);

        // 2. Record a CRITICAL FAILURE => auto-transitions to MaintenanceHold, bumps BadgeVersion to 2, fires notification, DENIES gate clearance!
        await bus.SendAsync(new RecordEquipmentPreUseCheckCommand(
            Guid.NewGuid(),
            equipmentId,
            TenantId,
            eq.Version,
            [
                new ChecklistItemAnswer("HYDRAULICS", "Hydraulics & Structure", Passed: false, IsCritical: true, Notes: "Hydraulic hose leak"),
                new ChecklistItemAnswer("BRAKES", "Brakes & Stabilizers", Passed: true, IsCritical: true)
            ],
            ContractorWorkerActor));

        eq = (await gpStore.GetEquipmentByIdAsync(TenantId, equipmentId))!;
        Assert.That(eq.Status, Is.EqualTo(EquipmentStatus.MaintenanceHold));
        Assert.That(eq.BadgeVersion, Is.EqualTo(2));
        Assert.That(eq.LastPreUseCheckPassed, Is.False);

        var decisionAfterFail = await evaluator.EvaluateEquipmentAsync(TenantId, equipmentId);
        Assert.That(decisionAfterFail.IsGranted, Is.False);
        Assert.That(decisionAfterFail.Deficiencies.Any(d => d.Reason.Contains("MaintenanceHold", StringComparison.OrdinalIgnoreCase)), Is.True);

        Assert.That(notifications.Sent, Has.Count.EqualTo(1));
        Assert.That(notifications.Sent[0].Title, Does.Contain("MaintenanceHold"));

        var history = await gpStore.GetEquipmentPreUseChecksAsync(TenantId, equipmentId);
        Assert.That(history, Has.Count.EqualTo(2));
        Assert.That(history[0].CriticalFailureDetected, Is.True);
    }

    [Test]
    [Explicit("Requires a running MongoDB instance at mongodb://localhost:27017")]
    [Category("Integration")]
    public async Task MongoPhase7_PersistsPreVerificationsPolicyAcksAndEquipmentChecks()
    {
        var connectionString = Environment.GetEnvironmentVariable("DOCUMENTA_MONGODB_URI") ?? "mongodb://localhost:27017";
        var dbName = $"documenta_p7_it_{Guid.NewGuid():N}";
        var client = new MongoClient(connectionString);
        var db = client.GetDatabase(dbName);

        try
        {
            var bus = new InMemoryBus();
            var mongoStore = new MongoStore(db, bus);
            await mongoStore.EnsureIndexesAsync();

            var readStore = new MongoGatePassReadStore(db);
            await readStore.EnsureIndexesAsync();
            new GatePassReadModelProjector(readStore).RegisterOn(bus);

            var preVerifyStore = new MongoDocumentPreVerificationStore(db);
            await preVerifyStore.EnsureIndexesAsync();

            new GatePassCommandHandlers(
                new Repository<ComplianceProfileAggregate>(mongoStore),
                new Repository<ContractorOrgAggregate>(mongoStore),
                new Repository<ContractorWorkerAggregate>(mongoStore),
                new Repository<EquipmentAssetAggregate>(mongoStore),
                new Repository<ComplianceCredentialAggregate>(mongoStore)).RegisterOn(bus);

            await bus.SendAsync(new RegisterContractorOrgCommand(
                Guid.NewGuid(), TenantId, "apex-contractors", "Apex Services", "30-11111111-1", false, ["plant-north"], null, null, HostAdmin));

            var workerId = Guid.NewGuid();
            await bus.SendAsync(new RegisterWorkerCommand(
                workerId, TenantId, "apex-contractors", "Juan Perez", "DNI-777", [], null, HostAdmin));
            var worker = (await readStore.GetWorkerByIdAsync(TenantId, workerId))!;
            var policyId = Guid.NewGuid();
            await bus.SendAsync(new AcknowledgeWorkerPolicyCommand(
                workerId, TenantId, worker.Version, policyId, 2, "Hot Work Safety", ContractorWorkerActor));

            var persistedWorker = (await readStore.GetWorkerByIdAsync(TenantId, workerId))!;
            Assert.That(persistedWorker.PolicyAcknowledgements, Is.Not.Null);
            Assert.That(persistedWorker.PolicyAcknowledgements!, Has.Count.EqualTo(1));
            Assert.That(persistedWorker.PolicyAcknowledgements![0].PolicyVersion, Is.EqualTo(2));

            var eqId = Guid.NewGuid();
            await bus.SendAsync(new RegisterEquipmentCommand(
                eqId, TenantId, "apex-contractors", "Boom Lift", "BL-55", "JLG 450AJ", [], HostAdmin));
            var eq = (await readStore.GetEquipmentByIdAsync(TenantId, eqId))!;
            await bus.SendAsync(new RecordEquipmentPreUseCheckCommand(
                Guid.NewGuid(), eqId, TenantId, eq.Version,
                [new ChecklistItemAnswer("ESTOP", "Emergency Stop", Passed: false, IsCritical: true, Notes: "Stuck button")],
                ContractorWorkerActor));

            var persistedEq = (await readStore.GetEquipmentByIdAsync(TenantId, eqId))!;
            Assert.That(persistedEq.Status, Is.EqualTo(EquipmentStatus.MaintenanceHold));
            Assert.That(persistedEq.BadgeVersion, Is.EqualTo(2));
            Assert.That(persistedEq.LastPreUseCheckPassed, Is.False);

            var checks = await readStore.GetEquipmentPreUseChecksAsync(TenantId, eqId);
            Assert.That(checks, Has.Count.EqualTo(1));
            Assert.That(checks[0].CriticalFailureDetected, Is.True);

            var credId = Guid.NewGuid();
            await preVerifyStore.SaveAsync(new DocumentPreVerificationResult(
                credId, TenantId, "local-heuristic", "POL-55", "30-11111111-1",
                DateTimeOffset.UtcNow.AddDays(90), ["insurance"], 0.85, [], "Verified metadata", DateTimeOffset.UtcNow));

            var persistedAi = await preVerifyStore.GetAsync(TenantId, credId);
            Assert.That(persistedAi, Is.Not.Null);
            Assert.That(persistedAi!.ExtractedPolicyNumber, Is.EqualTo("POL-55"));
        }
        finally
        {
            await client.DropDatabaseAsync(dbName);
        }
    }
}
