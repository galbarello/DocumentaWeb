namespace Documenta.Domain.GatePass;

public enum ExpiryAlertBucket
{
    Expired = 0,
    Days1 = 1,
    Days7 = 7,
    Days14 = 14,
    Days30 = 30
}

public sealed record ExpiryAlertRecord(
    Guid Id,
    string AlertKey,
    string TenantId,
    string ContractorOrgId,
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string SubjectLabel,
    string RuleCode,
    DateTimeOffset ExpiresAtUtc,
    int DaysRemaining,
    ExpiryAlertBucket Bucket,
    DateTimeOffset FirstDetectedAtUtc,
    DateTimeOffset LastEvaluatedAtUtc,
    DateTimeOffset? AcknowledgedAtUtc = null,
    string? AcknowledgedByActorId = null)
{
    public bool IsAcknowledged => AcknowledgedAtUtc is not null;
}

public sealed record ExpiryAlertSweepResult(
    string TenantId,
    DateTimeOffset EvaluatedAtUtc,
    int ActiveAlertsCount,
    int NewAlertsCount,
    int ResolvedAlertsCount);

public interface IExpiryAlertStore
{
    event Action? Changed;

    Task<bool> UpsertActiveAsync(ExpiryAlertRecord candidate, CancellationToken ct = default);
    Task<int> RemoveInactiveForTenantAsync(string tenantId, IReadOnlySet<string> activeKeys, CancellationToken ct = default);
    Task<IReadOnlyList<ExpiryAlertRecord>> GetAlertsAsync(
        string tenantId,
        string? contractorOrgId = null,
        ExpiryAlertBucket? bucket = null,
        bool includeAcknowledged = false,
        CancellationToken ct = default);
    Task<ExpiryAlertRecord?> GetAlertByIdAsync(string tenantId, Guid alertId, CancellationToken ct = default);
    Task<ExpiryAlertRecord?> AcknowledgeAsync(string tenantId, Guid alertId, string actorId, DateTimeOffset acknowledgedAtUtc, CancellationToken ct = default);
}

