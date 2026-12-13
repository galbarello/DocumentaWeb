namespace Documenta.Infrastructure.Storage;

/// <summary>
/// Streaming O(1)-memory hash-chain verifier for documents ordered by (AggregateId, Version).
/// Produces identical diagnostics to <see cref="EventChainVerifier.Verify"/> without buffering entire streams in RAM.
/// </summary>
public sealed class EventChainStreamVerifier(bool allowLegacyUnhashed = false)
{
    private readonly List<CompromisedEventRecord> _compromised = [];
    private readonly Dictionary<Guid, (int Version, string EventHash)> _validHeads = [];

    private Guid? _currentAggregateId;
    private int _expectedVersion;
    private string _expectedPreviousHash = EventHashCalculator.GenesisHash;
    private bool _seenHashedEvent;
    private bool _currentAggregateCompromised;
    private int _lastVersion = -1;
    private string? _lastHash;

    private int _totalEventsChecked;
    private int _verifiedEvents;
    private int _unhashedEvents;
    private int _aggregatesChecked;

    public IReadOnlyDictionary<Guid, (int Version, string EventHash)> ValidStreamHeads => _validHeads;

    public void ProcessOrdered(StoredEventDocument doc)
    {
        if (_currentAggregateId != doc.AggregateId)
        {
            FinalizeCurrentAggregate();
            _currentAggregateId = doc.AggregateId;
            _aggregatesChecked++;
            _expectedVersion = 0;
            _expectedPreviousHash = EventHashCalculator.GenesisHash;
            _seenHashedEvent = false;
            _currentAggregateCompromised = false;
            _lastVersion = -1;
            _lastHash = null;
        }

        _totalEventsChecked++;
        var expectedPriorVersion = _expectedVersion;
        var versionGap = doc.Version != _expectedVersion;
        _expectedVersion = doc.Version + 1;

        var eventType = doc.EventType ?? string.Empty;
        var hasPreviousHash = !string.IsNullOrEmpty(doc.PreviousHash);
        var hasEventHash = !string.IsNullOrEmpty(doc.EventHash);

        if (!hasPreviousHash && !hasEventHash)
        {
            HandleUnhashed(doc, eventType, versionGap, expectedPriorVersion);
            return;
        }

        if (!hasPreviousHash || !hasEventHash)
        {
            _seenHashedEvent = true;
            _currentAggregateCompromised = true;
            _compromised.Add(new CompromisedEventRecord(
                doc.AggregateId,
                doc.Version,
                eventType,
                "Incomplete cryptographic hash fields (PreviousHash or EventHash is missing).",
                null,
                null));

            if (hasEventHash)
            {
                _expectedPreviousHash = doc.EventHash;
            }

            return;
        }

        _seenHashedEvent = true;

        if (doc.EventType is null || doc.Payload is null)
        {
            _currentAggregateCompromised = true;
            _compromised.Add(new CompromisedEventRecord(
                doc.AggregateId,
                doc.Version,
                eventType,
                "Missing required event metadata or payload (EventType or Payload is null).",
                ExpectedHash: null,
                ActualHash: doc.EventHash));
            _expectedPreviousHash = doc.EventHash;
            return;
        }

        var computedHash = EventHashCalculator.ComputeHash(doc);
        var hashMatches = string.Equals(doc.EventHash, computedHash, StringComparison.Ordinal);
        var linkMatches = string.Equals(doc.PreviousHash, _expectedPreviousHash, StringComparison.Ordinal);

        if (!hashMatches || !linkMatches || versionGap)
        {
            _currentAggregateCompromised = true;
            RecordTampered(doc, eventType, computedHash, hashMatches, linkMatches, expectedPriorVersion);
        }
        else
        {
            _verifiedEvents++;
            _lastVersion = doc.Version;
            _lastHash = doc.EventHash;
        }

        _expectedPreviousHash = doc.EventHash;
    }

    public IntegrityVerificationResult Complete()
    {
        FinalizeCurrentAggregate();
        return new IntegrityVerificationResult(
            IsValid: _compromised.Count == 0,
            TotalEventsChecked: _totalEventsChecked,
            VerifiedEvents: _verifiedEvents,
            UnhashedEvents: _unhashedEvents,
            AggregatesChecked: _aggregatesChecked,
            CompromisedEvents: _compromised,
            VerifiedAtUtc: DateTimeOffset.UtcNow);
    }

    private void FinalizeCurrentAggregate()
    {
        if (_currentAggregateId is { } id
            && !_currentAggregateCompromised
            && _lastVersion >= 0
            && !string.IsNullOrEmpty(_lastHash))
        {
            _validHeads[id] = (_lastVersion, _lastHash);
        }
    }

    private void HandleUnhashed(StoredEventDocument doc, string eventType, bool versionGap, int expectedPriorVersion)
    {
        _unhashedEvents++;
        if (_seenHashedEvent)
        {
            _currentAggregateCompromised = true;
            _compromised.Add(new CompromisedEventRecord(
                doc.AggregateId, doc.Version, eventType,
                "Unexpected unhashed event after a hashed event in the aggregate chain.", null, null));
        }
        else if (!allowLegacyUnhashed)
        {
            _currentAggregateCompromised = true;
            _compromised.Add(new CompromisedEventRecord(
                doc.AggregateId, doc.Version, eventType,
                "Missing cryptographic hash (unhashed or stripped event).", null, null));
        }
        else if (versionGap)
        {
            _currentAggregateCompromised = true;
            _compromised.Add(new CompromisedEventRecord(
                doc.AggregateId, doc.Version, eventType,
                $"Unexpected version {doc.Version} (expected {expectedPriorVersion}).", null, null));
        }
    }

    private void RecordTampered(
        StoredEventDocument doc,
        string eventType,
        string computedHash,
        bool hashMatches,
        bool linkMatches,
        int expectedPriorVersion)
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
            expectedHash = _expectedPreviousHash;
            actualHash = doc.PreviousHash;
        }
        else
        {
            reason = $"Version sequence gap detected (expected v{expectedPriorVersion}, found v{doc.Version}).";
            expectedHash = null;
            actualHash = null;
        }

        _compromised.Add(new CompromisedEventRecord(
            doc.AggregateId, doc.Version, eventType, reason, expectedHash, actualHash));
    }
}
