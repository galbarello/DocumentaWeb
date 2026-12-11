namespace Documenta.Infrastructure.Storage;

public static class EventChainVerifier
{
    public static IntegrityVerificationResult Verify(
        IEnumerable<StoredEventDocument> documents,
        bool allowLegacyUnhashed = false)
    {
        ArgumentNullException.ThrowIfNull(documents);

        var compromised = new List<CompromisedEventRecord>();
        var totalEventsChecked = 0;
        var verifiedEvents = 0;
        var unhashedEvents = 0;
        var aggregatesChecked = 0;

        foreach (var group in documents.GroupBy(d => d.AggregateId).OrderBy(g => g.Key))
        {
            aggregatesChecked++;
            var expectedVersion = 0;
            var expectedPreviousHash = EventHashCalculator.GenesisHash;
            var seenHashedEvent = false;

            foreach (var doc in group.OrderBy(d => d.Version).ThenBy(d => d.Id))
            {
                totalEventsChecked++;
                var expectedPriorVersion = expectedVersion;
                var versionGap = doc.Version != expectedVersion;
                expectedVersion = doc.Version + 1;

                var eventType = doc.EventType ?? string.Empty;
                var hasPreviousHash = !string.IsNullOrEmpty(doc.PreviousHash);
                var hasEventHash = !string.IsNullOrEmpty(doc.EventHash);

                if (!hasPreviousHash && !hasEventHash)
                {
                    unhashedEvents++;

                    if (seenHashedEvent)
                    {
                        compromised.Add(new CompromisedEventRecord(
                            doc.AggregateId,
                            doc.Version,
                            eventType,
                            "Unexpected unhashed event after a hashed event in the aggregate chain.",
                            null,
                            null));
                    }
                    else if (!allowLegacyUnhashed)
                    {
                        compromised.Add(new CompromisedEventRecord(
                            doc.AggregateId,
                            doc.Version,
                            eventType,
                            "Missing cryptographic hash (unhashed or stripped event).",
                            null,
                            null));
                    }
                    else if (versionGap)
                    {
                        compromised.Add(new CompromisedEventRecord(
                            doc.AggregateId,
                            doc.Version,
                            eventType,
                            $"Unexpected version {doc.Version} (expected {expectedPriorVersion}).",
                            null,
                            null));
                    }

                    continue;
                }

                if (!hasPreviousHash || !hasEventHash)
                {
                    seenHashedEvent = true;
                    compromised.Add(new CompromisedEventRecord(
                        doc.AggregateId,
                        doc.Version,
                        eventType,
                        "Incomplete cryptographic hash fields (PreviousHash or EventHash is missing).",
                        null,
                        null));

                    if (hasEventHash)
                    {
                        expectedPreviousHash = doc.EventHash;
                    }

                    continue;
                }

                seenHashedEvent = true;

                if (doc.EventType is null || doc.Payload is null)
                {
                    compromised.Add(new CompromisedEventRecord(
                        doc.AggregateId,
                        doc.Version,
                        eventType,
                        "Missing required event metadata or payload (EventType or Payload is null).",
                        ExpectedHash: null,
                        ActualHash: doc.EventHash));
                    expectedPreviousHash = doc.EventHash;
                    continue;
                }

                var computedHash = EventHashCalculator.ComputeHash(doc);
                var hashMatches = string.Equals(doc.EventHash, computedHash, StringComparison.Ordinal);
                var linkMatches = string.Equals(doc.PreviousHash, expectedPreviousHash, StringComparison.Ordinal);

                if (!hashMatches || !linkMatches || versionGap)
                {
                    string reason;
                    string? expectedHash;
                    string? actualHash;

                    if (!hashMatches && !linkMatches)
                    {
                        reason = "EventHash mismatch and PreviousHash chain linkage broken.";
                        expectedHash = computedHash;
                        actualHash = doc.EventHash;
                    }
                    else if (!hashMatches)
                    {
                        reason = "EventHash mismatch (event payload or metadata modified).";
                        expectedHash = computedHash;
                        actualHash = doc.EventHash;
                    }
                    else if (!linkMatches)
                    {
                        reason = "PreviousHash does not match preceding event hash in aggregate chain.";
                        expectedHash = expectedPreviousHash;
                        actualHash = doc.PreviousHash;
                    }
                    else
                    {
                        reason = $"Version sequence gap detected (expected v{expectedPriorVersion}, found v{doc.Version}).";
                        expectedHash = null;
                        actualHash = null;
                    }

                    compromised.Add(new CompromisedEventRecord(
                        doc.AggregateId,
                        doc.Version,
                        eventType,
                        reason,
                        expectedHash,
                        actualHash));
                }
                else
                {
                    verifiedEvents++;
                }

                expectedPreviousHash = doc.EventHash;
            }
        }

        return new IntegrityVerificationResult(
            IsValid: compromised.Count == 0,
            TotalEventsChecked: totalEventsChecked,
            VerifiedEvents: verifiedEvents,
            UnhashedEvents: unhashedEvents,
            AggregatesChecked: aggregatesChecked,
            CompromisedEvents: compromised,
            VerifiedAtUtc: DateTimeOffset.UtcNow);
    }
}
