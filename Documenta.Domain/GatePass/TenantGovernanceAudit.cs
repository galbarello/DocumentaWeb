using System.Security.Cryptography;
using System.Text;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using Documenta.Infrastructure.Storage;

namespace Documenta.Domain.GatePass;

public sealed class EmergencyWaiverRequestedEvent : GatePassEvent
{
    public Guid RequestId { get; init; }
    public Guid CredentialId { get; init; }
    public string ContractorOrgId { get; init; } = string.Empty;
    public RuleSubjectScope SubjectScope { get; init; }
    public string SubjectId { get; init; } = string.Empty;
    public string RuleCode { get; init; } = string.Empty;
    public int RequestedHours { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string? RequestedByPhone { get; init; }

    public override string ToString() =>
        $"Requested {RequestedHours}h emergency waiver ({RequestId:N}) for {RuleCode} on {SubjectScope}:{SubjectId}";
}

public sealed class EmergencyWaiverDeniedEvent : GatePassEvent
{
    public Guid RequestId { get; init; }
    public Guid CredentialId { get; init; }
    public string ContractorOrgId { get; init; } = string.Empty;
    public string SubjectId { get; init; } = string.Empty;
    public string RuleCode { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;

    public override string ToString() =>
        $"Denied emergency waiver ({RequestId:N}) for {RuleCode} on {SubjectId}: {Reason}";
}

public sealed class TenantPrivacyPolicyUpdatedEvent : GatePassEvent
{
    public bool WhatsAppLinkOnlyForSensitivePii { get; init; }
    public bool BlockAllWhatsAppMedia { get; init; }
    public IReadOnlyList<string> SensitiveRulePatterns { get; init; } = [];

    public override string ToString() =>
        $"Updated privacy policy for '{TenantId}' (LinkOnly={WhatsAppLinkOnlyForSensitivePii}, BlockAllWhatsApp={BlockAllWhatsAppMedia})";
}

public sealed class PrivacyConsentRecordedEvent : GatePassEvent
{
    public RuleSubjectScope SubjectScope { get; init; }
    public string SubjectId { get; init; } = string.Empty;
    public string NoticeVersion { get; init; } = string.Empty;
    public string Channel { get; init; } = string.Empty;

    public override string ToString() =>
        $"Recorded privacy consent v{NoticeVersion} for {SubjectScope}:{SubjectId} via {Channel}";
}

public sealed class SubjectPiiErasedEvent : GatePassEvent
{
    public string SubjectId { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;

    public override string ToString() =>
        $"Crypto-shredded PII key for subject '{SubjectId}' ({Reason})";
}

public sealed class TenantRetentionPolicyUpdatedEvent : GatePassEvent
{
    public int DefaultEvidenceRetentionDays { get; init; }
    public int InactiveWorkerAutoShredDays { get; init; }

    public override string ToString() =>
        $"Updated retention policy for '{TenantId}' (Evidence={DefaultEvidenceRetentionDays}d, AutoShred={InactiveWorkerAutoShredDays}d)";
}

/// <summary>
/// Per-tenant append-only governance audit stream for legal & CISO decisions
/// (emergency waiver requests/denials and PII privacy policy toggles) that back fast operational stores
/// with an immutable SHA-256 hash-chained <see cref="IEventStore"/> trail (<c>ADR-0032</c>).
/// </summary>
public sealed class TenantGovernanceAggregate : AggregateRoot
{
    private Guid _id;

    public override Guid Id => _id;

    public TenantGovernanceAggregate()
    {
    }

    public TenantGovernanceAggregate(Guid aggregateId)
    {
        _id = aggregateId;
    }

    public void Record(GatePassEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ApplyChange(evt);
    }

    private void Apply(EmergencyWaiverRequestedEvent e) => EnsureId(e.TenantId);
    private void Apply(EmergencyWaiverDeniedEvent e) => EnsureId(e.TenantId);
    private void Apply(TenantPrivacyPolicyUpdatedEvent e) => EnsureId(e.TenantId);
    private void Apply(PrivacyConsentRecordedEvent e) => EnsureId(e.TenantId);
    private void Apply(SubjectPiiErasedEvent e) => EnsureId(e.TenantId);
    private void Apply(TenantRetentionPolicyUpdatedEvent e) => EnsureId(e.TenantId);

    private void EnsureId(string tenantId)
    {
        if (_id == Guid.Empty && !string.IsNullOrWhiteSpace(tenantId))
        {
            _id = TenantGovernanceAuditRecorder.GetAggregateId(tenantId);
        }
    }
}

public sealed class TenantGovernanceAuditRecorder(IEventStore eventStore)
{
    public static Guid GetAggregateId(string tenantId)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"documenta:governance:{norm}"));
        return new Guid(hash[..16]);
    }

    public async Task RecordAsync(string tenantId, GatePassEvent evt, CancellationToken ct = default)
    {
        var aggId = GetAggregateId(tenantId);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var agg = new TenantGovernanceAggregate(aggId);
            try
            {
                var history = await eventStore.GetEventsForAggregateAsync(aggId, ct).ConfigureAwait(false);
                if (history.Count > 0)
                {
                    agg.LoadsFromHistory(history);
                }
            }
            catch (AggregateNotFoundException)
            {
                // Brand-new governance stream starts at Version = -1.
            }

            var expectedVersion = agg.Version;
            agg.Record(evt);
            var uncommitted = agg.GetUncommittedChanges().ToList();
            try
            {
                await eventStore.SaveEventsAsync(aggId, uncommitted, expectedVersion, ct).ConfigureAwait(false);
                agg.MarkChangesAsCommitted();
                return;
            }
            catch (ConcurrencyException) when (attempt < 2)
            {
                // Retry on concurrent governance writes for the same tenant.
            }
        }
    }
}
