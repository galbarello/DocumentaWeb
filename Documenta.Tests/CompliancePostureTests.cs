using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Storage;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class CompliancePostureTests
{
    [Test]
    public async Task Consent_Retention_And_CryptoShredding_PersistAndAuditCorrectly()
    {
        var eventStore = new InMemoryEventStore();
        var audit = new TenantGovernanceAuditRecorder(eventStore);
        var consentStore = new InMemoryConsentRecordStore();
        var retentionStore = new InMemoryTenantRetentionPolicyStore();
        var keyStore = new InMemorySubjectPiiKeyStore();

        var consent = new ConsentRecordView("acme", RuleSubjectScope.Worker, "w-99", "2026-12", "whatsapp", "w-99", DateTimeOffset.UtcNow);
        await consentStore.RecordAsync(consent);
        await audit.RecordAsync("acme", new PrivacyConsentRecordedEvent
        {
            TenantId = "acme",
            SubjectScope = RuleSubjectScope.Worker,
            SubjectId = "w-99",
            NoticeVersion = "2026-12",
            Channel = "whatsapp",
            ActorId = "w-99",
            OccurredAtUtc = consent.ConsentedAtUtc
        });

        var list = await consentStore.ListByTenantAsync("acme");
        Assert.That(list, Has.Count.EqualTo(1));

        await retentionStore.UpsertAsync(new TenantRetentionPolicy("acme", 730, 1095, DateTimeOffset.UtcNow, "admin-1"));
        var policy = await retentionStore.GetAsync("acme");
        Assert.That(policy.DefaultEvidenceRetentionDays, Is.EqualTo(730));
        Assert.That(policy.InactiveWorkerAutoShredDays, Is.EqualTo(1095));

        var dek = await keyStore.GetOrCreateKeyAsync("acme", "w-99");
        var sealedDni = SubjectPiiCrypto.Seal(dek, "34812904");
        Assert.That(await keyStore.DeleteKeyAsync("acme", "w-99"), Is.True);
        Assert.That(SubjectPiiCrypto.TryUnseal(await keyStore.GetKeyAsync("acme", "w-99"), sealedDni), Is.EqualTo(SubjectPiiCrypto.RedactedMarker));

        var integrity = await eventStore.VerifyIntegrityAsync();
        Assert.That(integrity.IsValid, Is.True);
    }
}
