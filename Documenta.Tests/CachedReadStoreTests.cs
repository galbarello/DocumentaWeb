using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Microsoft.Extensions.Caching.Memory;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class CachedReadStoreTests
{
    private const string TenantA = "cache-plant-a";
    private const string TenantB = "cache-plant-b";

    private static TenantActorContext AdminFor(string tenantId) => new(
        "alice", "Alice Chen", tenantId, null, null, [tenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    [Test]
    public async Task CachedGatePassReadStore_ServesHitsWithinEpoch_InvalidatesOnEvent_AndIsolatesTenants()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var inner = new InMemoryGatePassReadStore();
        var counting = new CountingReadStore(inner);
        var epochs = new InMemoryProjectionEpochStore();
        new GatePassReadModelProjector(counting, epochs).RegisterOn(bus);
        new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore)).RegisterOn(bus);

        using var memCache = new MemoryCache(new MemoryCacheOptions());
        var cached = new CachedGatePassReadStore(counting, epochs, memCache);

        // 1. Seed Tenant A + Tenant B orgs
        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantA, "org-a", "Andes A SRL", "30-71122334-3", false, ["site-1"], null, null, AdminFor(TenantA)));
        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantB, "org-b", "Boreal B SRL", "30-70987654-2", false, ["site-2"], null, null, AdminFor(TenantB)));

        // 2. Repeated reads on Tenant A hit inner store only once
        var s1 = await cached.GetSummaryAsync(TenantA);
        var s2 = await cached.GetSummaryAsync(TenantA);
        Assert.That(s1.WorkersCount, Is.EqualTo(0));
        Assert.That(s2.WorkersCount, Is.EqualTo(0));
        Assert.That(counting.SummaryCalls, Is.EqualTo(1));

        var p1 = await cached.GetProfilesAsync(TenantA);
        var p2 = await cached.GetProfilesAsync(TenantA);
        Assert.That(counting.ProfileCalls, Is.EqualTo(1));

        // 3. Tenant B read is isolated and cached separately
        var sb1 = await cached.GetSummaryAsync(TenantB);
        var sb2 = await cached.GetSummaryAsync(TenantB);
        Assert.That(counting.SummaryCalls, Is.EqualTo(2));

        // 4. Register a worker on Tenant A -> epoch bumps -> Tenant A cache invalidates immediately, Tenant B stays cached!
        await bus.SendAsync(new RegisterWorkerCommand(
            Guid.NewGuid(), TenantA, "org-a", "Juan Perez", "30111222", [], null, AdminFor(TenantA)));

        var s3 = await cached.GetSummaryAsync(TenantA);
        Assert.That(s3.WorkersCount, Is.EqualTo(1));
        Assert.That(counting.SummaryCalls, Is.EqualTo(3));

        var sb3 = await cached.GetSummaryAsync(TenantB);
        Assert.That(sb3.WorkersCount, Is.EqualTo(0));
        Assert.That(counting.SummaryCalls, Is.EqualTo(3), "Tenant A mutation must not evict Tenant B");
    }

    private sealed class CountingReadStore(IGatePassReadStore inner) : IGatePassReadStore
    {
        public int SummaryCalls { get; private set; }
        public int ProfileCalls { get; private set; }

        public event Action? Changed
        {
            add => inner.Changed += value;
            remove => inner.Changed -= value;
        }

        public Task ApplyEventAsync(GatePassEvent @event, CancellationToken cancellationToken = default) =>
            inner.ApplyEventAsync(@event, cancellationToken);

        public Task ResetAsync(CancellationToken cancellationToken = default) =>
            inner.ResetAsync(cancellationToken);

        public Task<IReadOnlyList<ComplianceProfileView>> GetProfilesAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            ProfileCalls++;
            return inner.GetProfilesAsync(tenantId, cancellationToken);
        }

        public Task<ComplianceProfileView?> GetProfileByIdAsync(string tenantId, Guid profileId, CancellationToken cancellationToken = default) =>
            inner.GetProfileByIdAsync(tenantId, profileId, cancellationToken);

        public Task<IReadOnlyList<ContractorOrgView>> GetContractorOrgsAsync(string tenantId, CancellationToken cancellationToken = default) =>
            inner.GetContractorOrgsAsync(tenantId, cancellationToken);

        public Task<ContractorOrgView?> GetContractorOrgAsync(string tenantId, string contractorOrgId, CancellationToken cancellationToken = default) =>
            inner.GetContractorOrgAsync(tenantId, contractorOrgId, cancellationToken);

        public Task<IReadOnlyList<WorkerView>> GetWorkersAsync(string tenantId, string? contractorOrgId = null, CancellationToken cancellationToken = default) =>
            inner.GetWorkersAsync(tenantId, contractorOrgId, cancellationToken);

        public Task<WorkerView?> GetWorkerByIdAsync(string tenantId, Guid workerId, CancellationToken cancellationToken = default) =>
            inner.GetWorkerByIdAsync(tenantId, workerId, cancellationToken);

        public Task<IReadOnlyList<EquipmentView>> GetEquipmentAsync(string tenantId, string? contractorOrgId = null, CancellationToken cancellationToken = default) =>
            inner.GetEquipmentAsync(tenantId, contractorOrgId, cancellationToken);

        public Task<EquipmentView?> GetEquipmentByIdAsync(string tenantId, Guid equipmentId, CancellationToken cancellationToken = default) =>
            inner.GetEquipmentByIdAsync(tenantId, equipmentId, cancellationToken);

        public Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsAsync(string tenantId, string? contractorOrgId = null, CredentialStatus? status = null, CancellationToken cancellationToken = default) =>
            inner.GetCredentialsAsync(tenantId, contractorOrgId, status, cancellationToken);

        public Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsForSubjectAsync(string tenantId, string contractorOrgId, RuleSubjectScope subjectScope, string subjectId, CancellationToken cancellationToken = default) =>
            inner.GetCredentialsForSubjectAsync(tenantId, contractorOrgId, subjectScope, subjectId, cancellationToken);

        public Task<ComplianceCredentialView?> GetCredentialByIdAsync(string tenantId, Guid credentialId, CancellationToken cancellationToken = default) =>
            inner.GetCredentialByIdAsync(tenantId, credentialId, cancellationToken);

        public Task<GatePassTenantSummary> GetSummaryAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            SummaryCalls++;
            return inner.GetSummaryAsync(tenantId, cancellationToken);
        }

        public Task<IReadOnlyList<GateLogEntryView>> GetGateLogsAsync(string tenantId, string? siteId = null, GateDirection? direction = null, RuleSubjectScope? subjectScope = null, string? subjectId = null, int limit = 200, CancellationToken cancellationToken = default) =>
            inner.GetGateLogsAsync(tenantId, siteId, direction, subjectScope, subjectId, limit, cancellationToken);

        public Task<GateLogEntryView?> GetGateLogByScanIdAsync(string tenantId, Guid scanId, CancellationToken cancellationToken = default) =>
            inner.GetGateLogByScanIdAsync(tenantId, scanId, cancellationToken);

        public Task<IReadOnlyList<MusterEntryView>> GetMusterEntriesAsync(string tenantId, string? siteId = null, RuleSubjectScope? subjectScope = null, CancellationToken cancellationToken = default) =>
            inner.GetMusterEntriesAsync(tenantId, siteId, subjectScope, cancellationToken);

        public Task<IReadOnlyList<EquipmentPreUseCheckView>> GetEquipmentPreUseChecksAsync(string tenantId, Guid equipmentId, int limit = 50, CancellationToken cancellationToken = default) =>
            inner.GetEquipmentPreUseChecksAsync(tenantId, equipmentId, limit, cancellationToken);
    }
}
