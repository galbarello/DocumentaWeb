using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Normalization;
using Microsoft.Extensions.Caching.Memory;

namespace Documenta.Web;

/// <summary>
/// Phase 2 in-process <see cref="IMemoryCache"/> decorator for <see cref="IGatePassReadStore"/>
/// keyed by <c>(tenantId, ProjectionEpoch)</c> (<c>ADR-0033</c>). Eliminates redundant MongoDB roundtrips
/// for Blazor <c>InteractiveServer</c> pages, <c>WhatsAppConversationEngine</c>, and REST reads while
/// guaranteeing immediate read-after-write freshness when <see cref="GatePassReadModelProjector"/> bumps the epoch.
/// </summary>
public sealed class CachedGatePassReadStore(
    IGatePassReadStore inner,
    IProjectionEpochStore epochStore,
    IMemoryCache cache) : IGatePassReadStore
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    public event Action? Changed
    {
        add => inner.Changed += value;
        remove => inner.Changed -= value;
    }

    public Task ApplyEventAsync(GatePassEvent @event, CancellationToken cancellationToken = default) =>
        inner.ApplyEventAsync(@event, cancellationToken);

    public Task ResetAsync(CancellationToken cancellationToken = default) =>
        inner.ResetAsync(cancellationToken);

    public Task<IReadOnlyList<ComplianceProfileView>> GetProfilesAsync(
        string tenantId,
        CancellationToken cancellationToken = default) =>
        GetOrLoadAsync(tenantId, "profiles", () => inner.GetProfilesAsync(tenantId, cancellationToken), cancellationToken);

    public Task<ComplianceProfileView?> GetProfileByIdAsync(
        string tenantId,
        Guid profileId,
        CancellationToken cancellationToken = default) =>
        inner.GetProfileByIdAsync(tenantId, profileId, cancellationToken);

    public Task<IReadOnlyList<ContractorOrgView>> GetContractorOrgsAsync(
        string tenantId,
        CancellationToken cancellationToken = default) =>
        GetOrLoadAsync(tenantId, "orgs", () => inner.GetContractorOrgsAsync(tenantId, cancellationToken), cancellationToken);

    public Task<ContractorOrgView?> GetContractorOrgAsync(
        string tenantId,
        string contractorOrgId,
        CancellationToken cancellationToken = default) =>
        inner.GetContractorOrgAsync(tenantId, contractorOrgId, cancellationToken);

    public Task<IReadOnlyList<WorkerView>> GetWorkersAsync(
        string tenantId,
        string? contractorOrgId = null,
        CancellationToken cancellationToken = default)
    {
        var scope = string.IsNullOrWhiteSpace(contractorOrgId) ? "*" : SlugNormalizer.Normalize(contractorOrgId);
        return GetOrLoadAsync(tenantId, $"workers:{scope}", () => inner.GetWorkersAsync(tenantId, contractorOrgId, cancellationToken), cancellationToken);
    }

    public Task<WorkerView?> GetWorkerByIdAsync(
        string tenantId,
        Guid workerId,
        CancellationToken cancellationToken = default) =>
        inner.GetWorkerByIdAsync(tenantId, workerId, cancellationToken);

    public Task<IReadOnlyList<EquipmentView>> GetEquipmentAsync(
        string tenantId,
        string? contractorOrgId = null,
        CancellationToken cancellationToken = default)
    {
        var scope = string.IsNullOrWhiteSpace(contractorOrgId) ? "*" : SlugNormalizer.Normalize(contractorOrgId);
        return GetOrLoadAsync(tenantId, $"equip:{scope}", () => inner.GetEquipmentAsync(tenantId, contractorOrgId, cancellationToken), cancellationToken);
    }

    public Task<EquipmentView?> GetEquipmentByIdAsync(
        string tenantId,
        Guid equipmentId,
        CancellationToken cancellationToken = default) =>
        inner.GetEquipmentByIdAsync(tenantId, equipmentId, cancellationToken);

    public Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsAsync(
        string tenantId,
        string? contractorOrgId = null,
        CredentialStatus? status = null,
        CancellationToken cancellationToken = default) =>
        inner.GetCredentialsAsync(tenantId, contractorOrgId, status, cancellationToken);

    public Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsForSubjectAsync(
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope subjectScope,
        string subjectId,
        CancellationToken cancellationToken = default) =>
        inner.GetCredentialsForSubjectAsync(tenantId, contractorOrgId, subjectScope, subjectId, cancellationToken);

    public Task<ComplianceCredentialView?> GetCredentialByIdAsync(
        string tenantId,
        Guid credentialId,
        CancellationToken cancellationToken = default) =>
        inner.GetCredentialByIdAsync(tenantId, credentialId, cancellationToken);

    public Task<GatePassTenantSummary> GetSummaryAsync(
        string tenantId,
        CancellationToken cancellationToken = default) =>
        GetOrLoadAsync(tenantId, "summary", () => inner.GetSummaryAsync(tenantId, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<GateLogEntryView>> GetGateLogsAsync(
        string tenantId,
        string? siteId = null,
        GateDirection? direction = null,
        RuleSubjectScope? subjectScope = null,
        string? subjectId = null,
        int limit = 200,
        CancellationToken cancellationToken = default) =>
        inner.GetGateLogsAsync(tenantId, siteId, direction, subjectScope, subjectId, limit, cancellationToken);

    public Task<GateLogEntryView?> GetGateLogByScanIdAsync(
        string tenantId,
        Guid scanId,
        CancellationToken cancellationToken = default) =>
        inner.GetGateLogByScanIdAsync(tenantId, scanId, cancellationToken);

    public Task<IReadOnlyList<MusterEntryView>> GetMusterEntriesAsync(
        string tenantId,
        string? siteId = null,
        RuleSubjectScope? subjectScope = null,
        CancellationToken cancellationToken = default) =>
        inner.GetMusterEntriesAsync(tenantId, siteId, subjectScope, cancellationToken);

    public Task<IReadOnlyList<EquipmentPreUseCheckView>> GetEquipmentPreUseChecksAsync(
        string tenantId,
        Guid equipmentId,
        int limit = 50,
        CancellationToken cancellationToken = default) =>
        inner.GetEquipmentPreUseChecksAsync(tenantId, equipmentId, limit, cancellationToken);

    private async Task<T> GetOrLoadAsync<T>(
        string tenantId,
        string suffix,
        Func<Task<T>> loader,
        CancellationToken ct)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var epoch = await epochStore.GetEpochAsync(normTenant, ct).ConfigureAwait(false);
        var key = $"gp:read:{normTenant}:{epoch}:{suffix}";

        if (cache.TryGetValue<T>(key, out var hit) && hit is not null)
        {
            return hit;
        }

        var loaded = await loader().ConfigureAwait(false);
        cache.Set(key, loaded, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheTtl });
        return loaded;
    }
}
