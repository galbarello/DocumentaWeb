using Documenta.Infrastructure.Localization;

namespace Documenta.Domain.GatePass;

public sealed record RegistryLookupResult(
    string CountryCode,
    string Registry,
    string TaxId,
    bool Found,
    string Status,
    string? LegalName,
    string Source,
    DateTimeOffset CheckedAtUtc,
    string? Detail = null);

/// <summary>Pluggable government registry validator (ARCA/AFIP, SII, DT ...).</summary>
public interface IGovernmentRegistryValidator
{
    string CountryCode { get; }

    Task<RegistryLookupResult> LookupTaxStatusAsync(string taxId, CancellationToken ct = default);
}

/// <summary>Deterministic offline validator: mathematical check-digit only. Always available, zero network.</summary>
public sealed class OfflineRegistryValidator(string countryCode) : IGovernmentRegistryValidator
{
    public string CountryCode { get; } = countryCode.Trim().ToUpperInvariant();

    public Task<RegistryLookupResult> LookupTaxStatusAsync(string taxId, CancellationToken ct = default)
    {
        var res = LatamTaxIdValidator.Validate(CountryCode, taxId);
        return Task.FromResult(new RegistryLookupResult(
            CountryCode,
            RegistryName(CountryCode),
            res.Formatted,
            Found: res.IsValid,
            Status: res.IsValid ? "FORMAT-VALID" : "INVALID",
            LegalName: null,
            Source: "offline-checksum",
            CheckedAtUtc: DateTimeOffset.UtcNow,
            Detail: res.ErrorMessage));
    }

    public static string RegistryName(string cc) => cc switch
    {
        "AR" => "ARCA/AFIP",
        "CL" => "SII",
        "BR" => "Receita Federal",
        "MX" => "SAT",
        "CO" => "DIAN",
        "PE" => "SUNAT",
        _ => "UNKNOWN"
    };
}

/// <summary>Routes lookups to the configured validator per country, falling back to offline checksum.</summary>
public sealed class GovernmentRegistryService(IEnumerable<IGovernmentRegistryValidator> validators)
{
    private readonly Dictionary<string, IGovernmentRegistryValidator> _byCountry = validators
        .GroupBy(v => v.CountryCode, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

    public async Task<RegistryLookupResult> LookupAsync(string countryCode, string taxId, CancellationToken ct = default)
    {
        var cc = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        var validator = _byCountry.TryGetValue(cc, out var v) ? v : new OfflineRegistryValidator(cc);
        return await validator.LookupTaxStatusAsync(taxId, ct).ConfigureAwait(false);
    }
}
