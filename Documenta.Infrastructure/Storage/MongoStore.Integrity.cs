using Documenta.Infrastructure.Observability;
using MongoDB.Driver;

namespace Documenta.Infrastructure.Storage;

public partial class MongoStore
{
    public Task<IntegrityVerificationResult> VerifyIntegrityAsync(
        CancellationToken cancellationToken = default) =>
        VerifyIntegrityAsync(allowLegacyUnhashed: false, cancellationToken);

    public async Task<IntegrityVerificationResult> VerifyIntegrityAsync(
        bool allowLegacyUnhashed,
        CancellationToken cancellationToken = default)
    {
        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("eventstore.verify_chain");
        activity?.SetTag("storage.mode", "mongodb");

        var streamVerifier = new EventChainStreamVerifier(allowLegacyUnhashed);
        var options = new FindOptions<StoredEventDocument>
        {
            BatchSize = VerifyCursorBatchSize,
            Sort = Builders<StoredEventDocument>.Sort.Ascending(d => d.AggregateId).Ascending(d => d.Version)
        };

        using var cursor = await _collection
            .FindAsync(FilterDefinition<StoredEventDocument>.Empty, options, cancellationToken)
            .ConfigureAwait(false);

        while (await cursor.MoveNextAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var doc in cursor.Current)
            {
                streamVerifier.ProcessOrdered(doc);
            }
        }

        var result = streamVerifier.Complete();
        activity?.SetTag("integrity.valid", result.IsValid);
        activity?.SetTag("integrity.verified_events", result.VerifiedEvents);
        return result;
    }

    public async Task<IntegrityVerificationResult> VerifyAggregatesIntegrityAsync(
        IReadOnlyCollection<Guid> aggregateIds,
        bool allowLegacyUnhashed = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(aggregateIds);
        if (aggregateIds.Count == 0)
        {
            return new IntegrityVerificationResult(true, 0, 0, 0, 0, [], DateTimeOffset.UtcNow);
        }

        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("eventstore.verify_aggregates");
        activity?.SetTag("storage.mode", "mongodb");
        activity?.SetTag("aggregate.count", aggregateIds.Count);

        var distinctIds = aggregateIds.Distinct().ToList();
        var now = DateTimeOffset.UtcNow;
        var cachedPairs = new List<(Guid Id, VerifiedStreamWatermark Watermark)>(distinctIds.Count);
        var needFullIds = new List<Guid>();

        foreach (var id in distinctIds)
        {
            if (_verifiedWatermarks.TryGetValue(id, out var wm) && (now - wm.FullVerifiedAtUtc) < IntegrityWatermarkTtl)
            {
                cachedPairs.Add((id, wm));
            }
            else
            {
                needFullIds.Add(id);
            }
        }

        var totalChecked = 0;
        var verifiedCount = 0;
        var unhashedCount = 0;
        var compromised = new List<CompromisedEventRecord>();

        if (cachedPairs.Count > 0)
        {
            var (tailChecked, failedIds) = await VerifyCachedTailsBatchAsync(cachedPairs, cancellationToken)
                .ConfigureAwait(false);
            totalChecked += tailChecked;
            verifiedCount += tailChecked;
            if (failedIds.Count > 0)
            {
                needFullIds.AddRange(failedIds);
            }
        }

        foreach (var id in needFullIds)
        {
            var aggResult = await VerifySingleAggregateCachedAsync(id, allowLegacyUnhashed, cancellationToken)
                .ConfigureAwait(false);
            totalChecked += aggResult.TotalEventsChecked;
            verifiedCount += aggResult.VerifiedEvents;
            unhashedCount += aggResult.UnhashedEvents;
            if (aggResult.CompromisedEvents.Count > 0)
            {
                compromised.AddRange(aggResult.CompromisedEvents);
            }
        }

        var isValid = compromised.Count == 0;
        activity?.SetTag("integrity.valid", isValid);
        return new IntegrityVerificationResult(
            isValid,
            totalChecked,
            verifiedCount,
            unhashedCount,
            distinctIds.Count,
            compromised,
            DateTimeOffset.UtcNow);
    }

    private async Task<(int CheckedCount, List<Guid> FailedIds)> VerifyCachedTailsBatchAsync(
        List<(Guid Id, VerifiedStreamWatermark Watermark)> cachedPairs,
        CancellationToken ct)
    {
        var fb = Builders<StoredEventDocument>.Filter;
        var orFilters = new FilterDefinition<StoredEventDocument>[cachedPairs.Count];
        var wmById = new Dictionary<Guid, VerifiedStreamWatermark>(cachedPairs.Count);

        for (var i = 0; i < cachedPairs.Count; i++)
        {
            var (id, wm) = cachedPairs[i];
            wmById[id] = wm;
            orFilters[i] = fb.Eq(d => d.AggregateId, id) & fb.Gt(d => d.Version, wm.Version);
        }

        var options = new FindOptions<StoredEventDocument>
        {
            BatchSize = VerifyCursorBatchSize,
            Sort = Builders<StoredEventDocument>.Sort.Ascending(d => d.AggregateId).Ascending(d => d.Version)
        };

        using var cursor = await _collection.FindAsync(fb.Or(orFilters), options, ct).ConfigureAwait(false);
        var tailsByAgg = new Dictionary<Guid, List<StoredEventDocument>>();

        while (await cursor.MoveNextAsync(ct).ConfigureAwait(false))
        {
            foreach (var doc in cursor.Current)
            {
                if (!tailsByAgg.TryGetValue(doc.AggregateId, out var list))
                {
                    list = [];
                    tailsByAgg[doc.AggregateId] = list;
                }

                list.Add(doc);
            }
        }

        if (tailsByAgg.Count == 0)
        {
            return (0, []);
        }

        var checkedCount = 0;
        var failedIds = new List<Guid>();
        foreach (var (aggId, docs) in tailsByAgg)
        {
            var wm = wmById[aggId];
            if (TryValidateTailDocs(docs, wm, out var nextVersion, out var nextHash))
            {
                checkedCount += docs.Count;
                _verifiedWatermarks[aggId] = wm with { Version = nextVersion, EventHash = nextHash };
            }
            else
            {
                _verifiedWatermarks.TryRemove(aggId, out _);
                failedIds.Add(aggId);
            }
        }

        return (checkedCount, failedIds);
    }

    private static bool TryValidateTailDocs(
        List<StoredEventDocument> docs,
        VerifiedStreamWatermark watermark,
        out int finalVersion,
        out string finalHash)
    {
        var expectedVersion = watermark.Version + 1;
        var prevHash = watermark.EventHash;

        foreach (var doc in docs)
        {
            if (doc.Version != expectedVersion
                || string.IsNullOrEmpty(doc.EventHash)
                || !string.Equals(doc.PreviousHash, prevHash, StringComparison.OrdinalIgnoreCase))
            {
                finalVersion = watermark.Version;
                finalHash = watermark.EventHash;
                return false;
            }

            var expectedHash = EventHashCalculator.ComputeHash(
                prevHash, doc.AggregateId, doc.Version, doc.EventType, doc.Payload, doc.TimestampUtc);
            if (!string.Equals(doc.EventHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                finalVersion = watermark.Version;
                finalHash = watermark.EventHash;
                return false;
            }

            prevHash = doc.EventHash;
            expectedVersion++;
        }

        finalVersion = expectedVersion - 1;
        finalHash = prevHash;
        return true;
    }

    private async Task<IntegrityVerificationResult> VerifySingleAggregateCachedAsync(
        Guid aggregateId,
        bool allowLegacyUnhashed,
        CancellationToken ct)
    {
        var verifyLock = _verifyLocks.GetOrAdd(aggregateId, static _ => new SemaphoreSlim(1, 1));
        await verifyLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (_verifiedWatermarks.TryGetValue(aggregateId, out var lockedWm)
                && (now - lockedWm.FullVerifiedAtUtc) < IntegrityWatermarkTtl)
            {
                var (tailChecked, failed) = await VerifyCachedTailsBatchAsync([(aggregateId, lockedWm)], ct)
                    .ConfigureAwait(false);
                if (failed.Count == 0)
                {
                    return new IntegrityVerificationResult(true, tailChecked, tailChecked, 0, 1, [], now);
                }
            }

            var streamVerifier = new EventChainStreamVerifier(allowLegacyUnhashed);
            var options = new FindOptions<StoredEventDocument>
            {
                BatchSize = VerifyCursorBatchSize,
                Sort = Builders<StoredEventDocument>.Sort.Ascending(d => d.Version)
            };

            using var cursor = await _collection
                .FindAsync(d => d.AggregateId == aggregateId, options, ct)
                .ConfigureAwait(false);

            while (await cursor.MoveNextAsync(ct).ConfigureAwait(false))
            {
                foreach (var doc in cursor.Current)
                {
                    streamVerifier.ProcessOrdered(doc);
                }
            }

            var result = streamVerifier.Complete();
            if (result.IsValid && streamVerifier.ValidStreamHeads.TryGetValue(aggregateId, out var head))
            {
                _verifiedWatermarks[aggregateId] = new VerifiedStreamWatermark(head.Version, head.EventHash, now);
            }
            else
            {
                _verifiedWatermarks.TryRemove(aggregateId, out _);
            }

            return result;
        }
        finally
        {
            verifyLock.Release();
        }
    }
}
