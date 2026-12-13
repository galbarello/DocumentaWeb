using Documenta.Domain.GatePass;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;

namespace Documenta.Web.Components.Pages;

public partial class HostProfiles
{
    private sealed class RuleDraft
    {
        public string RuleCode { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public RuleSubjectScope AppliesTo { get; set; } = RuleSubjectScope.Worker;
        public RulePeriodicity Periodicity { get; set; } = RulePeriodicity.FixedOrAnnual;
        public bool RequiresExpiryDate { get; set; } = true;
        public int WarningDaysBeforeExpiry { get; set; } = 30;
        public int DueDayOfMonth { get; set; } = 15;
        public int GraceDays { get; set; } = 5;
        public bool Mandatory { get; set; } = true;
    }

    private string _tenantId = GatePassSampleSeeder.DefaultTenantId;
    private IReadOnlyList<ComplianceProfileView> _profiles = [];
    private readonly Dictionary<Guid, RuleDraft> _ruleDrafts = [];

    private string _selectedCountryPack = "MX";
    private string _newCode = string.Empty;
    private string _newName = string.Empty;
    private string _newDescription = string.Empty;

    private bool _isBusy;
    private bool _disposed;
    private string? _feedbackMessage;
    private string? _errorMessage;

    private bool CanViewHostData =>
        ActorService.IsAuthenticated
        && GatePassEndpoints.IsHostWideReader(ActorService.TenantActor, _tenantId);

    private bool CanManageHost =>
        ActorService.IsAuthenticated
        && ActorService.TenantActor.CanManageHostTenant(_tenantId);

    protected override async Task OnInitializedAsync()
    {
        await ActorService.RefreshAsync();
        _tenantId = ResolveActiveTenant();
        await RefreshAsync();
        GatePassStore.Changed += OnStoreChanged;
    }

    private async Task RefreshAsync()
    {
        if (!CanViewHostData)
        {
            _profiles = [];
            _ruleDrafts.Clear();
            return;
        }

        _profiles = await GatePassStore.GetProfilesAsync(_tenantId);
        foreach (var profile in _profiles)
        {
            _ = GetOrCreateRuleDraft(profile.Id);
        }
    }

    private RuleDraft GetOrCreateRuleDraft(Guid profileId)
    {
        if (!_ruleDrafts.TryGetValue(profileId, out var draft))
        {
            draft = new RuleDraft();
            _ruleDrafts[profileId] = draft;
        }

        return draft;
    }

    private string FormatPeriodicity(ComplianceRuleDefinition rule) => rule.Periodicity switch
    {
        RulePeriodicity.MonthlyRolling => $"{L.T("latam.period.monthly")} (D{rule.DueDayOfMonth}+{rule.GraceDays}d)",
        RulePeriodicity.OneTime => L.T("latam.period.onetime"),
        _ => rule.RequiresExpiryDate ? L.T("latam.period.annual") : "No expiry"
    };

    private void OnStoreChanged()
    {
        if (_disposed)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            if (_disposed)
            {
                return;
            }

            await ActorService.RefreshAsync();
            await RefreshAsync();
            StateHasChanged();
        });
    }

    private async Task ProvisionCountryPackAsync(string countryCode)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var provisioner = new LatamCountryPackProvisioner(Sender, GatePassStore);
            var res = await provisioner.ProvisionAsync(_tenantId, countryCode, ActorService.TenantActor);
            await RefreshAsync();
            _feedbackMessage =
                $"Loaded {res.CountryName} ({res.CountryCode}) pack: {res.ProfilesCreated} profile(s) created, {res.RulesAdded} statutory rule(s) added ({res.ProfilesSkipped} existing skipped).";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to load country pack: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task CreateProfileAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var code = _newCode.Trim();
            var name = _newName.Trim();
            await Sender.SendAsync(new CreateComplianceProfileCommand(
                Guid.NewGuid(),
                _tenantId,
                code,
                name,
                _newDescription,
                ActorService.TenantActor));

            _newCode = string.Empty;
            _newName = string.Empty;
            _newDescription = string.Empty;
            await RefreshAsync();
            _feedbackMessage = $"Created compliance profile '{code}' ({name}).";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _errorMessage = ex.Message;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to create profile: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task AddRuleAsync(ComplianceProfileView profile)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var draft = GetOrCreateRuleDraft(profile.Id);
            var ruleCode = draft.RuleCode.Trim();
            await Sender.SendAsync(new AddComplianceRuleCommand(
                profile.Id,
                _tenantId,
                profile.Version,
                ruleCode,
                draft.DisplayName,
                draft.AppliesTo,
                draft.RequiresExpiryDate,
                draft.WarningDaysBeforeExpiry,
                draft.Mandatory,
                ActorService.TenantActor,
                draft.Periodicity,
                draft.DueDayOfMonth,
                draft.GraceDays));

            _ruleDrafts[profile.Id] = new RuleDraft();
            await RefreshAsync();
            _feedbackMessage = $"Added rule '{ruleCode.ToUpperInvariant()}' to profile '{profile.Code}'.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _errorMessage = ex.Message;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to add rule: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task RemoveRuleAsync(ComplianceProfileView profile, ComplianceRuleDefinition rule)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            await Sender.SendAsync(new RemoveComplianceRuleCommand(
                profile.Id,
                _tenantId,
                profile.Version,
                rule.RuleCode,
                ActorService.TenantActor));

            await RefreshAsync();
            _feedbackMessage = $"Removed rule '{rule.RuleCode}' from profile '{profile.Code}'.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _errorMessage = ex.Message;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to remove rule: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        GatePassStore.Changed -= OnStoreChanged;
    }
}
