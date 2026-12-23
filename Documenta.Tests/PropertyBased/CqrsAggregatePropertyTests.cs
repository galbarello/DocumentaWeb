using CsCheck;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Microsoft.Extensions.Caching.Memory;
using NUnit.Framework;

namespace Documenta.Tests.PropertyBased;

[TestFixture]
public class CqrsAggregatePropertyTests
{
    private static readonly Gen<string> NonBlankTextGen =
        Gen.String[Gen.Char.AlphaNumeric, 3, 24].Select(s => $"Doc-{s}");

    [Test]
    public void DocumentAggregate_ReplayEquivalence_And_VersionMonotonicity()
    {
        Gen.Select(
                NonBlankTextGen,
                NonBlankTextGen,
                Gen.Int[1, 5],
                Gen.Bool)
            .Sample(t =>
            {
                var (title, body, updates, submitAndApprove) = t;
                var id = Guid.NewGuid();
                var author = new ActorContext("author-1", "Author One", DocumentRole.Editor);
                var reviewer = new ActorContext("reviewer-2", "Reviewer Two", DocumentRole.Admin);

                var agg = DocumentAggregate.Create(id, title, body, DateTimeOffset.UtcNow, author, "init");
                for (var i = 0; i < updates; i++)
                {
                    agg.UpdateContent($"{body}-{i}", DateTimeOffset.UtcNow, author, $"edit-{i}");
                }

                if (submitAndApprove)
                {
                    agg.SubmitForReview(30, DateTimeOffset.UtcNow, author, "submit");
                    agg.ApproveAndPublish(30, DateTimeOffset.UtcNow, reviewer, "approve");
                }

                var history = agg.GetUncommittedChanges().ToList();
                var replayed = new DocumentAggregate();
                replayed.LoadsFromHistory(history);

                Assert.That(replayed.Version, Is.EqualTo(history.Count - 1));
                Assert.That(replayed.Title, Is.EqualTo(agg.Title));
                Assert.That(replayed.Content, Is.EqualTo(agg.Content));
                Assert.That(replayed.Status, Is.EqualTo(agg.Status));
            }, iter: 100);
    }

    [Test]
    public void FourEyes_Separation_AlwaysRejectsSelfApproval()
    {
        Gen.Select(Gen.String[Gen.Char.AlphaNumeric, 3, 16], Gen.Bool)
            .Sample(t =>
            {
                var (actorRaw, upperCaseReviewer) = t;
                var actorId = $"user-{actorRaw}";
                var reviewerId = upperCaseReviewer ? actorId.ToUpperInvariant() : actorId;

                var docActor = new ActorContext(actorId, actorId, DocumentRole.Admin);
                var docReviewer = new ActorContext(reviewerId, reviewerId, DocumentRole.Admin);
                var doc = DocumentAggregate.Create(Guid.NewGuid(), "SOP", "Body", DateTimeOffset.UtcNow, docActor);
                doc.SubmitForReview(30, DateTimeOffset.UtcNow, docActor);
                doc.MarkChangesAsCommitted();

                var docEx = Assert.Throws<DomainError>(() =>
                    doc.ApproveAndPublish(30, DateTimeOffset.UtcNow, docReviewer));
                Assert.That(docEx!.Name, Is.EqualTo("four-eyes-violation"));
                Assert.That(doc.GetUncommittedChanges(), Is.Empty);

                var roles = new HashSet<GatePassRole> { GatePassRole.ContractorAdmin, GatePassRole.HostAdmin };
                var gpSubmitter = new TenantActorContext(actorId, actorId, "acme", "org-1", null, ["acme"], roles);
                var gpReviewer = new TenantActorContext(reviewerId, reviewerId, "acme", "org-1", null, ["acme"], roles);
                var cred = ComplianceCredentialAggregate.Submit(
                    Guid.NewGuid(), "acme", "org-1", RuleSubjectScope.Worker, "w-1", "AR-ART",
                    "k", new string('a', 64), "art.pdf", "application/pdf", "POL-1",
                    DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), gpSubmitter);
                cred.MarkChangesAsCommitted();

                var credEx = Assert.Throws<DomainError>(() =>
                    cred.Approve(DateTimeOffset.UtcNow.AddDays(30), "ok", gpReviewer));
                Assert.That(credEx!.Name, Is.EqualTo("four-eyes-violation"));
                Assert.That(cred.GetUncommittedChanges(), Is.Empty);
            }, iter: 100);
    }

    [Test]
    public void EventChainVerifier_ValidatesArbitraryChainAndDetectsAnyTampering()
    {
        Gen.Int[2, 20].Sample(count =>
        {
            var aggId = Guid.NewGuid();
            var docs = new List<StoredEventDocument>(count);
            var baseTime = EventHashCalculator.NormalizeTimestampUtc(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
            var prev = EventHashCalculator.GenesisHash;

            for (var v = 0; v < count; v++)
            {
                var ts = baseTime.AddSeconds(v);
                var payload = $"{{\"step\":{v}}}";
                var hash = EventHashCalculator.ComputeHash(prev, aggId, v, "TestEvent", payload, ts);
                docs.Add(new StoredEventDocument
                {
                    AggregateId = aggId,
                    Version = v,
                    EventType = "TestEvent",
                    Payload = payload,
                    TimestampUtc = ts,
                    PreviousHash = prev,
                    EventHash = hash
                });
                prev = hash;
            }

            var ok = EventChainVerifier.Verify(docs);
            Assert.That(ok.IsValid, Is.True);
            Assert.That(ok.TotalEventsChecked, Is.EqualTo(count));

            var tamperIdx = count / 2;
            docs[tamperIdx].EventHash = new string('0', 64);
            var broken = EventChainVerifier.Verify(docs);
            Assert.That(broken.IsValid, Is.False);
        }, iter: 50);
    }

    [Test]
    public void ProjectionEpoch_MonotonicPerTenant_And_FreshThroughCache()
    {
        Gen.Bool.Array[10, 30].Sample(ops =>
        {
            var bus = new Documenta.Infrastructure.Bus.InMemoryBus();
            var inner = new InMemoryGatePassReadStore();
            var epochs = new InMemoryProjectionEpochStore();
            var projector = new GatePassReadModelProjector(inner, epochs);
            projector.RegisterOn(bus);
            using var mem = new MemoryCache(new MemoryCacheOptions());
            var cached = new CachedGatePassReadStore(inner, epochs, mem);

            long expectedA = 0;
            long expectedB = 0;
            int workersA = 0;
            int workersB = 0;

            foreach (var isTenantA in ops)
            {
                var tid = isTenantA ? "tenant-a" : "tenant-b";
                var wid = Guid.NewGuid();
                bus.PublishAsync(new WorkerRegisteredEvent
                {
                    TenantId = tid,
                    WorkerId = wid,
                    ContractorOrgId = "org-1",
                    FullName = $"Worker {wid:N}",
                    DocumentNumber = "30123456",
                    OccurredAtUtc = DateTimeOffset.UtcNow,
                    ActorId = "admin"
                }).GetAwaiter().GetResult();

                if (isTenantA)
                {
                    expectedA++;
                    workersA++;
                }
                else
                {
                    expectedB++;
                    workersB++;
                }

                Assert.That(epochs.GetEpochAsync("tenant-a").GetAwaiter().GetResult(), Is.EqualTo(expectedA));
                Assert.That(epochs.GetEpochAsync("tenant-b").GetAwaiter().GetResult(), Is.EqualTo(expectedB));
                Assert.That(cached.GetSummaryAsync("tenant-a").GetAwaiter().GetResult().WorkersCount, Is.EqualTo(workersA));
                Assert.That(cached.GetSummaryAsync("tenant-b").GetAwaiter().GetResult().WorkersCount, Is.EqualTo(workersB));
            }
        }, iter: 40);
    }
}
