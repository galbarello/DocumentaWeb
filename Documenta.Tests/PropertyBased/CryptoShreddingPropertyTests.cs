using CsCheck;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Storage;
using NUnit.Framework;

namespace Documenta.Tests.PropertyBased;

[TestFixture]
public class CryptoShreddingPropertyTests
{
    [Test]
    public void SubjectPiiCrypto_SealAndUnseal_RoundTripsAndShredsWithoutBreakingEventChain()
    {
        Gen.Select(Gen.String[Gen.Char.AlphaNumeric, 4, 16], Gen.String[Gen.Char.AlphaNumeric, 6, 32])
            .Sample(t =>
            {
                var (subjectId, pii) = t;
                var keyStore = new InMemorySubjectPiiKeyStore();
                var dek = keyStore.GetOrCreateKeyAsync("acme", subjectId).GetAwaiter().GetResult();

                var sealedPii = SubjectPiiCrypto.Seal(dek, pii);
                Assert.That(sealedPii, Does.StartWith("enc:v1:"));
                Assert.That(sealedPii, Does.Not.Contain(pii));
                Assert.That(SubjectPiiCrypto.TryUnseal(dek, sealedPii), Is.EqualTo(pii));

                var store = new InMemoryEventStore();
                var audit = new TenantGovernanceAuditRecorder(store);
                audit.RecordAsync("acme", new PrivacyConsentRecordedEvent
                {
                    TenantId = "acme",
                    SubjectScope = RuleSubjectScope.Worker,
                    SubjectId = subjectId,
                    NoticeVersion = "2026-12",
                    Channel = "web-invite",
                    ActorId = "worker-1",
                    OccurredAtUtc = DateTimeOffset.UtcNow
                }).GetAwaiter().GetResult();

                Assert.That(keyStore.DeleteKeyAsync("acme", subjectId).GetAwaiter().GetResult(), Is.True);
                var missingDek = keyStore.GetKeyAsync("acme", subjectId).GetAwaiter().GetResult();
                Assert.That(SubjectPiiCrypto.TryUnseal(missingDek, sealedPii), Is.EqualTo(SubjectPiiCrypto.RedactedMarker));

                audit.RecordAsync("acme", new SubjectPiiErasedEvent
                {
                    TenantId = "acme",
                    SubjectId = subjectId,
                    Reason = "lgpd-erasure",
                    ActorId = "admin-1",
                    OccurredAtUtc = DateTimeOffset.UtcNow
                }).GetAwaiter().GetResult();

                var integrity = store.VerifyIntegrityAsync().GetAwaiter().GetResult();
                Assert.That(integrity.IsValid, Is.True);
                Assert.That(integrity.TotalEventsChecked, Is.EqualTo(2));
            }, iter: 80);
    }
}
