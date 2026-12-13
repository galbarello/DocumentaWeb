using Documenta.Infrastructure.Normalization;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.GatePass;

public sealed class ContractorOrgAggregate : AggregateRoot
{
    private Guid _id;
    private readonly HashSet<string> _allowedSiteIds = new(StringComparer.OrdinalIgnoreCase);

    public override Guid Id => _id;
    public string TenantId { get; private set; } = string.Empty;
    public string ContractorOrgId { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string TaxId { get; private set; } = string.Empty;
    public bool IsIndependent { get; private set; }
    public SubjectStatus Status { get; private set; } = SubjectStatus.Active;
    public IReadOnlyCollection<string> AllowedSiteIds => _allowedSiteIds;
    public DateTimeOffset? ContractStartUtc { get; private set; }
    public DateTimeOffset? ContractEndUtc { get; private set; }

    public ContractorOrgAggregate()
    {
    }

    public static ContractorOrgAggregate Register(
        Guid aggregateId,
        string tenantId,
        string contractorOrgId,
        string name,
        string taxId,
        bool isIndependent,
        IEnumerable<string>? allowedSiteIds,
        DateTimeOffset? contractStartUtc,
        DateTimeOffset? contractEndUtc,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null)
    {
        if (aggregateId == Guid.Empty)
        {
            throw DomainError.Named("empty-id", "Contractor organization aggregate ID cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(contractorOrgId))
        {
            throw DomainError.Named("empty-contractor-org-id", "Contractor organization slug ID is required.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw DomainError.Named("empty-contractor-name", "Contractor name is required.");
        }

        if (contractStartUtc is not null && contractEndUtc is not null && contractEndUtc <= contractStartUtc)
        {
            throw DomainError.Named("invalid-contract-window", "Contract end date must be after start date.");
        }

        var sites = (allowedSiteIds ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => SlugNormalizer.Normalize(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var aggregate = new ContractorOrgAggregate();
        aggregate.ApplyChange(new ContractorOrgRegisteredEvent
        {
            ContractorOrgAggregateId = aggregateId,
            TenantId = SlugNormalizer.Normalize(tenantId),
            ContractorOrgId = SlugNormalizer.Normalize(contractorOrgId),
            Name = name.Trim(),
            TaxId = taxId?.Trim() ?? string.Empty,
            IsIndependent = isIndependent,
            AllowedSiteIds = sites,
            ContractStartUtc = contractStartUtc,
            ContractEndUtc = contractEndUtc,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
        return aggregate;
    }

    public void ChangeStatus(
        SubjectStatus newStatus,
        string reason,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw DomainError.Named("empty-reason", "A reason is required when changing contractor organization status.");
        }

        if (Status == newStatus)
        {
            return;
        }

        ApplyChange(new ContractorOrgStatusChangedEvent
        {
            ContractorOrgAggregateId = _id,
            TenantId = TenantId,
            ContractorOrgId = ContractorOrgId,
            Status = newStatus,
            Reason = reason.Trim(),
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    private void Apply(ContractorOrgRegisteredEvent e)
    {
        _id = e.ContractorOrgAggregateId;
        TenantId = e.TenantId;
        ContractorOrgId = e.ContractorOrgId;
        Name = e.Name;
        TaxId = e.TaxId;
        IsIndependent = e.IsIndependent;
        Status = SubjectStatus.Active;
        _allowedSiteIds.Clear();
        foreach (var site in e.AllowedSiteIds)
        {
            _allowedSiteIds.Add(site);
        }
        ContractStartUtc = e.ContractStartUtc;
        ContractEndUtc = e.ContractEndUtc;
    }

    private void Apply(ContractorOrgStatusChangedEvent e)
    {
        Status = e.Status;
    }
}
