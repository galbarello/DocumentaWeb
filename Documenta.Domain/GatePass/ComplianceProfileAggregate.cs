using Documenta.Infrastructure.Normalization;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.GatePass;

public sealed record ComplianceRuleDefinition(
    string RuleCode,
    string DisplayName,
    RuleSubjectScope AppliesTo,
    bool RequiresExpiryDate,
    int WarningDaysBeforeExpiry,
    bool Mandatory);

public sealed class ComplianceProfileAggregate : AggregateRoot
{
    private Guid _id;
    private readonly Dictionary<string, ComplianceRuleDefinition> _rules = new(StringComparer.OrdinalIgnoreCase);

    public override Guid Id => _id;
    public string TenantId { get; private set; } = string.Empty;
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public IReadOnlyCollection<ComplianceRuleDefinition> Rules => _rules.Values;

    public ComplianceProfileAggregate()
    {
    }

    public static ComplianceProfileAggregate Create(
        Guid profileId,
        string tenantId,
        string code,
        string name,
        string description,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null)
    {
        if (profileId == Guid.Empty)
        {
            throw DomainError.Named("empty-id", "Profile ID cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            throw DomainError.Named("empty-profile-code", "Profile code is required.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw DomainError.Named("empty-profile-name", "Profile name is required.");
        }

        var aggregate = new ComplianceProfileAggregate();
        aggregate.ApplyChange(new ComplianceProfileCreatedEvent
        {
            ProfileId = profileId,
            TenantId = SlugNormalizer.Normalize(tenantId),
            Code = SlugNormalizer.Normalize(code),
            Name = name.Trim(),
            Description = description?.Trim() ?? string.Empty,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
        return aggregate;
    }

    public void AddRule(
        string ruleCode,
        string displayName,
        RuleSubjectScope appliesTo,
        bool requiresExpiryDate,
        int warningDaysBeforeExpiry,
        bool mandatory,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null)
    {
        if (string.IsNullOrWhiteSpace(ruleCode))
        {
            throw DomainError.Named("empty-rule-code", "Rule code is required.");
        }

        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw DomainError.Named("empty-rule-name", "Rule display name is required.");
        }

        if (warningDaysBeforeExpiry < 0)
        {
            throw DomainError.Named("invalid-warning-days", "Warning days before expiry cannot be negative.");
        }

        var normalizedCode = ruleCode.Trim().ToUpperInvariant();
        if (_rules.ContainsKey(normalizedCode))
        {
            throw DomainError.Named("duplicate-rule", "Rule '{0}' already exists on profile '{1}'.", normalizedCode, Code);
        }

        ApplyChange(new ComplianceRuleAddedEvent
        {
            ProfileId = _id,
            TenantId = TenantId,
            RuleCode = normalizedCode,
            DisplayName = displayName.Trim(),
            AppliesTo = appliesTo,
            RequiresExpiryDate = requiresExpiryDate,
            WarningDaysBeforeExpiry = warningDaysBeforeExpiry,
            Mandatory = mandatory,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    public void RemoveRule(string ruleCode, TenantActorContext actor, DateTimeOffset? timestampUtc = null)
    {
        var normalizedCode = ruleCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!_rules.ContainsKey(normalizedCode))
        {
            throw DomainError.Named("rule-not-found", "Rule '{0}' does not exist on profile '{1}'.", normalizedCode, Code);
        }

        ApplyChange(new ComplianceRuleRemovedEvent
        {
            ProfileId = _id,
            TenantId = TenantId,
            RuleCode = normalizedCode,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    private void Apply(ComplianceProfileCreatedEvent e)
    {
        _id = e.ProfileId;
        TenantId = e.TenantId;
        Code = e.Code;
        Name = e.Name;
        Description = e.Description;
    }

    private void Apply(ComplianceRuleAddedEvent e)
    {
        _rules[e.RuleCode] = new ComplianceRuleDefinition(
            e.RuleCode,
            e.DisplayName,
            e.AppliesTo,
            e.RequiresExpiryDate,
            e.WarningDaysBeforeExpiry,
            e.Mandatory);
    }

    private void Apply(ComplianceRuleRemovedEvent e)
    {
        _rules.Remove(e.RuleCode);
    }
}
