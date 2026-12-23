using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Storage;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class TenantGovernanceAuditTests
{
    private const string TenantId = "gov-audit-plant";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    [Test]
    public async Task GovernanceAuditRecorder_AppendsHashChainedEventsForWaiverRequestsDenialsAndPrivacyPolicies()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        var recorder = new TenantGovernanceAuditRecorder(eventStore);
        var waiverStore = new InMemoryEmergencyWaiverRequestStore();
        var escalation = new EmergencyWaiverEscalationService(
            waiverStore, readStore, bus, NullNotificationDispatcher.Instance, recorder);

        var req = await escalation.RequestAsync(
            TenantId, "org-1", Guid.NewGuid(), RuleSubjectScope.Worker, Guid.NewGuid().ToString(),
            "Juan Perez", "AR-ART-NOREP", "ART No Repetición", ["blurry-scan"],
            "06:00 AM gate", HostAdmin, 72, "5491112345678", "es");

        await escalation.DenyAsync(TenantId, req.Id, "Expired policy", HostAdmin);

        await recorder.RecordAsync(TenantId, new TenantPrivacyPolicyUpdatedEvent
        {
            TenantId = TenantId,
            OccurredAtUtc = DateTimeOffset.UtcNow,
            ActorId = HostAdmin.ActorId,
            ActorDisplayName = HostAdmin.DisplayName,
            WhatsAppLinkOnlyForSensitivePii = true,
            BlockAllWhatsAppMedia = false,
            SensitiveRulePatterns = ["EMO", "F931"]
        });

        var aggId = TenantGovernanceAuditRecorder.GetAggregateId(TenantId);
        var events = await eventStore.GetEventsForAggregateAsync(aggId);
        Assert.That(events, Has.Count.EqualTo(3));
        Assert.That(events[0], Is.TypeOf<EmergencyWaiverRequestedEvent>());
        Assert.That(events[1], Is.TypeOf<EmergencyWaiverDeniedEvent>());
        Assert.That(events[2], Is.TypeOf<TenantPrivacyPolicyUpdatedEvent>());

        var integrity = await eventStore.VerifyIntegrityAsync();
        Assert.That(integrity.IsValid, Is.True);
        Assert.That(integrity.TotalEventsChecked, Is.EqualTo(3));
    }
}
