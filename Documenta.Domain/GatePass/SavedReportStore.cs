using System.Collections.Concurrent;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public enum SavedReportOwnerScope
{
    Host = 0,
    Contractor = 1
}

public sealed record SavedReportDefinition(
    Guid Id,
    string TenantId,
    SavedReportOwnerScope OwnerScope,
    string? OwnerContractorOrgId,
    string OwnerActorId,
    string Name,
    ReportDatasetKind Dataset,
    IReadOnlyList<string> Rows,
    IReadOnlyList<string> Columns,
    ReportMeasureKind Measure,
    string MeasureField,
    int WindowDays,
    bool IsSharedWithinScope,
    bool IsPreset,
    DateTimeOffset UpdatedAtUtc);

public interface ISavedReportStore
{
    Task<IReadOnlyList<SavedReportDefinition>> ListForScopeAsync(
        string tenantId,
        ReportActorScope scope,
        string actorId,
        CancellationToken ct = default);

    Task<SavedReportDefinition?> GetByIdAsync(string tenantId, Guid reportId, CancellationToken ct = default);
    Task SaveAsync(SavedReportDefinition report, CancellationToken ct = default);
    Task DeleteAsync(string tenantId, Guid reportId, ReportActorScope scope, string actorId, CancellationToken ct = default);
}

public static class DefaultReportPresets
{
    private static readonly DateTimeOffset PresetEpoch = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<SavedReportDefinition> ForScope(string tenantId, ReportActorScope scope)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        return scope.IsHostWide ? BuildHostPresets(normTenant) : BuildContractorPresets(normTenant, scope.ContractorOrgId);
    }

    private static IReadOnlyList<SavedReportDefinition> BuildHostPresets(string tenantId) =>
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111101"), tenantId, SavedReportOwnerScope.Host, null, "system",
            "Contractor Risk & Credential Matrix", ReportDatasetKind.Credentials, ["ContractorOrg"], ["Status"], ReportMeasureKind.Count, "Count", 30, true, true, PresetEpoch),
        new(Guid.Parse("11111111-1111-1111-1111-111111111102"), tenantId, SavedReportOwnerScope.Host, null, "system",
            "Rule Rejection Breakdown", ReportDatasetKind.Credentials, ["RuleCode", "ContractorOrg"], ["Status"], ReportMeasureKind.Count, "Count", 30, true, true, PresetEpoch),
        new(Guid.Parse("11111111-1111-1111-1111-111111111103"), tenantId, SavedReportOwnerScope.Host, null, "system",
            "Gate Denials & Discrepancies by Site", ReportDatasetKind.GateLogs, ["SiteId", "ContractorOrg"], ["Outcome"], ReportMeasureKind.Count, "Count", 30, true, true, PresetEpoch),
        new(Guid.Parse("11111111-1111-1111-1111-111111111104"), tenantId, SavedReportOwnerScope.Host, null, "system",
            "Emergency Waivers by Contractor", ReportDatasetKind.Waivers, ["ContractorOrg", "RuleCode"], ["Status"], ReportMeasureKind.Count, "Count", 30, true, true, PresetEpoch)
    ];

    private static IReadOnlyList<SavedReportDefinition> BuildContractorPresets(string tenantId, string? orgId) =>
    [
        new(Guid.Parse("22222222-2222-2222-2222-222222222201"), tenantId, SavedReportOwnerScope.Contractor, orgId, "system",
            "My Credentials by Rule & Status", ReportDatasetKind.Credentials, ["RuleCode"], ["Status"], ReportMeasureKind.Count, "Count", 30, true, true, PresetEpoch),
        new(Guid.Parse("22222222-2222-2222-2222-222222222202"), tenantId, SavedReportOwnerScope.Contractor, orgId, "system",
            "My Monthly Submissions", ReportDatasetKind.Credentials, ["Month", "RuleCode"], ["Status"], ReportMeasureKind.Count, "Count", 90, true, true, PresetEpoch),
        new(Guid.Parse("22222222-2222-2222-2222-222222222203"), tenantId, SavedReportOwnerScope.Contractor, orgId, "system",
            "My Gate Entries & Denials by Site", ReportDatasetKind.GateLogs, ["SiteId", "GateId"], ["Outcome"], ReportMeasureKind.Count, "Count", 30, true, true, PresetEpoch),
        new(Guid.Parse("22222222-2222-2222-2222-222222222204"), tenantId, SavedReportOwnerScope.Contractor, orgId, "system",
            "My Workers & Equipment Readiness", ReportDatasetKind.WorkersEquipment, ["SubjectType", "ProfileCode"], ["Status"], ReportMeasureKind.Count, "Count", 30, true, true, PresetEpoch)
    ];
}

internal static class SavedReportFilterHelper
{
    public static bool IsVisibleToScope(SavedReportDefinition r, ReportActorScope scope, string actorId)
    {
        if (scope.IsHostWide)
        {
            return r.OwnerScope == SavedReportOwnerScope.Host
                && (r.IsSharedWithinScope || string.Equals(r.OwnerActorId, actorId, StringComparison.OrdinalIgnoreCase));
        }

        return r.OwnerScope == SavedReportOwnerScope.Contractor
            && string.Equals(r.OwnerContractorOrgId, scope.ContractorOrgId, StringComparison.OrdinalIgnoreCase)
            && (r.IsSharedWithinScope || string.Equals(r.OwnerActorId, actorId, StringComparison.OrdinalIgnoreCase));
    }

    public static void EnsureCanDelete(SavedReportDefinition r, ReportActorScope scope, string actorId)
    {
        if (r.IsPreset)
        {
            throw DomainError.Named("forbidden-saved-report", "Built-in preset reports cannot be deleted.");
        }
        if (scope.IsHostWide && r.OwnerScope == SavedReportOwnerScope.Host)
        {
            return;
        }
        if (!scope.IsHostWide
            && r.OwnerScope == SavedReportOwnerScope.Contractor
            && string.Equals(r.OwnerContractorOrgId, scope.ContractorOrgId, StringComparison.OrdinalIgnoreCase)
            && (r.IsSharedWithinScope || string.Equals(r.OwnerActorId, actorId, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }
        throw DomainError.Named("forbidden-saved-report", "You are not authorized to delete this saved report.");
    }
}

public sealed class InMemorySavedReportStore : ISavedReportStore
{
    private readonly ConcurrentDictionary<(string TenantId, Guid ReportId), SavedReportDefinition> _reports = new();

    public Task<IReadOnlyList<SavedReportDefinition>> ListForScopeAsync(
        string tenantId, ReportActorScope scope, string actorId, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var presets = DefaultReportPresets.ForScope(normTenant, scope);
        var custom = _reports.Values
            .Where(r => string.Equals(r.TenantId, normTenant, StringComparison.OrdinalIgnoreCase))
            .Where(r => SavedReportFilterHelper.IsVisibleToScope(r, scope, actorId))
            .OrderByDescending(r => r.UpdatedAtUtc)
            .ToList();

        return Task.FromResult<IReadOnlyList<SavedReportDefinition>>([.. presets, .. custom]);
    }

    public Task<SavedReportDefinition?> GetByIdAsync(string tenantId, Guid reportId, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        _reports.TryGetValue((normTenant, reportId), out var found);
        return Task.FromResult(found);
    }

    public Task SaveAsync(SavedReportDefinition report, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        var norm = report with { TenantId = SlugNormalizer.Normalize(report.TenantId) };
        _reports[(norm.TenantId, norm.Id)] = norm;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string tenantId, Guid reportId, ReportActorScope scope, string actorId, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        if (!_reports.TryGetValue((normTenant, reportId), out var existing))
        {
            throw DomainError.Named("saved-report-not-found", "Saved report not found.");
        }
        SavedReportFilterHelper.EnsureCanDelete(existing, scope, actorId);
        _reports.TryRemove((normTenant, reportId), out _);
        return Task.CompletedTask;
    }
}

public sealed class MongoSavedReportStore : ISavedReportStore
{
    private readonly IMongoCollection<SavedReportDoc> _col;

    public MongoSavedReportStore(IMongoDatabase db)
    {
        _col = db.GetCollection<SavedReportDoc>("gp_saved_reports");
        _col.Indexes.CreateOne(new CreateIndexModel<SavedReportDoc>(
            Builders<SavedReportDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.OwnerScope).Ascending(x => x.OwnerContractorOrgId)));
    }

    public async Task<IReadOnlyList<SavedReportDefinition>> ListForScopeAsync(
        string tenantId, ReportActorScope scope, string actorId, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var presets = DefaultReportPresets.ForScope(normTenant, scope);
        var docs = await _col.Find(x => x.TenantId == normTenant)
            .SortByDescending(x => x.UpdatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var custom = docs.Select(d => d.ToModel())
            .Where(r => SavedReportFilterHelper.IsVisibleToScope(r, scope, actorId))
            .ToList();
        return [.. presets, .. custom];
    }

    public async Task<SavedReportDefinition?> GetByIdAsync(string tenantId, Guid reportId, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var doc = await _col.Find(x => x.TenantId == normTenant && x.ReportId == reportId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToModel();
    }

    public Task SaveAsync(SavedReportDefinition report, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        var doc = SavedReportDoc.FromModel(report with { TenantId = SlugNormalizer.Normalize(report.TenantId) });
        return _col.ReplaceOneAsync(
            x => x.TenantId == doc.TenantId && x.ReportId == doc.ReportId,
            doc,
            new ReplaceOptions { IsUpsert = true },
            ct);
    }

    public async Task DeleteAsync(string tenantId, Guid reportId, ReportActorScope scope, string actorId, CancellationToken ct = default)
    {
        var existing = await GetByIdAsync(tenantId, reportId, ct).ConfigureAwait(false)
            ?? throw DomainError.Named("saved-report-not-found", "Saved report not found.");
        SavedReportFilterHelper.EnsureCanDelete(existing, scope, actorId);
        await _col.DeleteOneAsync(x => x.TenantId == existing.TenantId && x.ReportId == reportId, ct).ConfigureAwait(false);
    }

    [BsonIgnoreExtraElements]
    private sealed class SavedReportDoc
    {
        [BsonId] public string Id { get; set; } = "";
        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid ReportId { get; set; }
        public string TenantId { get; set; } = "";
        public int OwnerScope { get; set; }
        public string? OwnerContractorOrgId { get; set; }
        public string OwnerActorId { get; set; } = "";
        public string Name { get; set; } = "";
        public int Dataset { get; set; }
        public List<string> Rows { get; set; } = [];
        public List<string> Columns { get; set; } = [];
        public int Measure { get; set; }
        public string MeasureField { get; set; } = "Count";
        public int WindowDays { get; set; } = 30;
        public bool IsSharedWithinScope { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public SavedReportDefinition ToModel() => new(
            ReportId, TenantId, (SavedReportOwnerScope)OwnerScope, OwnerContractorOrgId, OwnerActorId,
            Name, (ReportDatasetKind)Dataset, Rows, Columns, (ReportMeasureKind)Measure, MeasureField,
            WindowDays, IsSharedWithinScope, false, UpdatedAtUtc);

        public static SavedReportDoc FromModel(SavedReportDefinition m) => new()
        {
            Id = $"{m.TenantId}:{m.Id:N}",
            ReportId = m.Id,
            TenantId = m.TenantId,
            OwnerScope = (int)m.OwnerScope,
            OwnerContractorOrgId = m.OwnerContractorOrgId,
            OwnerActorId = m.OwnerActorId,
            Name = m.Name,
            Dataset = (int)m.Dataset,
            Rows = [.. m.Rows],
            Columns = [.. m.Columns],
            Measure = (int)m.Measure,
            MeasureField = m.MeasureField,
            WindowDays = m.WindowDays,
            IsSharedWithinScope = m.IsSharedWithinScope,
            UpdatedAtUtc = m.UpdatedAtUtc
        };
    }
}
