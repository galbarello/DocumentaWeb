using System.Globalization;
using System.Text.RegularExpressions;

namespace Documenta.Infrastructure.Localization;

public sealed record TaxIdValidationResult(
    bool IsValid,
    string CountryCode,
    string IdType,
    string Normalized,
    string Formatted,
    string? ErrorMessage = null);

/// <summary>
/// Mathematical check-digit and format validators for primary LATAM tax and personal IDs:
/// Argentina (CUIT/CUIL), Chile (RUT), Brazil (CNPJ/CPF), Mexico (RFC), Colombia (NIT), Peru (RUC).
/// </summary>
public static partial class LatamTaxIdValidator
{
    private static readonly int[] CuitWeights = [5, 4, 3, 2, 7, 6, 5, 4, 3, 2];
    private static readonly int[] NitWeights = [3, 7, 13, 17, 19, 23, 29, 37, 41, 43, 47, 53, 59, 67, 71];
    private static readonly int[] CnpjWeights1 = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
    private static readonly int[] CnpjWeights2 = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];

    public static IReadOnlyList<string> SupportedCountries { get; } = ["AR", "CL", "MX", "CO", "PE", "BR"];

    [GeneratedRegex("^[A-ZÑ&]{3,4}[0-9]{6}[A-Z0-9]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex MexicoRfcRegex();

    public static TaxIdValidationResult Validate(string countryCode, string? rawValue)
    {
        var cc = countryCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return Invalid(cc, "TAX-ID", "Tax or personal ID value is required.");
        }

        return cc switch
        {
            "AR" => ValidateArgentinaCuit(rawValue),
            "CL" => ValidateChileRut(rawValue),
            "BR" => ValidateBrazilCpfOrCnpj(rawValue),
            "MX" => ValidateMexicoRfc(rawValue),
            "CO" => ValidateColombiaNit(rawValue),
            "PE" => ValidatePeruRuc(rawValue),
            _ => Invalid(cc, "TAX-ID", $"Unsupported country code '{countryCode}'. Supported: {string.Join(", ", SupportedCountries)}.")
        };
    }

    public static TaxIdValidationResult ValidateArgentinaCuit(string raw)
    {
        var digits = ExtractDigits(raw);
        if (digits.Length != 11)
        {
            return Invalid("AR", "CUIT/CUIL", "Argentina CUIT/CUIL must contain exactly 11 digits.");
        }

        var sum = 0;
        for (var i = 0; i < 10; i++)
        {
            sum += (digits[i] - '0') * CuitWeights[i];
        }

        var mod = 11 - (sum % 11);
        var expected = mod == 11 ? 0 : mod == 10 ? 9 : mod;
        var actual = digits[10] - '0';
        if (actual != expected)
        {
            return Invalid("AR", "CUIT/CUIL", $"Invalid CUIT/CUIL check digit (expected {expected}, got {actual}).");
        }

        var formatted = $"{digits[..2]}-{digits[2..10]}-{digits[10]}";
        return new TaxIdValidationResult(true, "AR", "CUIT/CUIL", digits, formatted);
    }

    public static TaxIdValidationResult ValidateChileRut(string raw)
    {
        var cleaned = ExtractAlphaNumericUpper(raw);
        if (cleaned.Length is < 8 or > 9)
        {
            return Invalid("CL", "RUT", "Chile RUT must contain 7-8 digits plus a verification character (0-9 or K).");
        }

        var body = cleaned[..^1];
        var dv = cleaned[^1];
        if (!body.All(char.IsAsciiDigit) || (!char.IsAsciiDigit(dv) && dv != 'K'))
        {
            return Invalid("CL", "RUT", "Chile RUT body must be numeric and verification character must be 0-9 or K.");
        }

        var sum = 0;
        var factor = 2;
        for (var i = body.Length - 1; i >= 0; i--)
        {
            sum += (body[i] - '0') * factor;
            factor = factor == 7 ? 2 : factor + 1;
        }

        var remainder = 11 - (sum % 11);
        var expected = remainder == 11 ? '0' : remainder == 10 ? 'K' : (char)('0' + remainder);
        if (dv != expected)
        {
            return Invalid("CL", "RUT", $"Invalid RUT verification character (expected {expected}, got {dv}).");
        }

        var bodyNumber = int.Parse(body, CultureInfo.InvariantCulture);
        var formatted = $"{bodyNumber.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.')}-{dv}";
        return new TaxIdValidationResult(true, "CL", "RUT", $"{body}-{dv}", formatted);
    }

    public static TaxIdValidationResult ValidateBrazilCpfOrCnpj(string raw)
    {
        var digits = ExtractDigits(raw);
        if (digits.Length == 11)
        {
            return ValidateBrazilCpf(digits);
        }

        if (digits.Length == 14)
        {
            return ValidateBrazilCnpj(digits);
        }

        return Invalid("BR", "CPF/CNPJ", "Brazil tax ID must be 11 digits (CPF) or 14 digits (CNPJ).");
    }

    private static TaxIdValidationResult ValidateBrazilCpf(string digits)
    {
        if (AllSameDigit(digits))
        {
            return Invalid("BR", "CPF", "CPF cannot consist of identical digits.");
        }

        var d1 = ComputeCpfDigit(digits, 9, 10);
        var d2 = ComputeCpfDigit(digits, 10, 11);
        if ((digits[9] - '0') != d1 || (digits[10] - '0') != d2)
        {
            return Invalid("BR", "CPF", "Invalid Brazil CPF check digits.");
        }

        var formatted = $"{digits[..3]}.{digits[3..6]}.{digits[6..9]}-{digits[9..]}";
        return new TaxIdValidationResult(true, "BR", "CPF", digits, formatted);
    }

    private static int ComputeCpfDigit(string digits, int length, int startWeight)
    {
        var sum = 0;
        for (var i = 0; i < length; i++)
        {
            sum += (digits[i] - '0') * (startWeight - i);
        }

        var rem = (sum * 10) % 11;
        return rem == 10 ? 0 : rem;
    }

    private static TaxIdValidationResult ValidateBrazilCnpj(string digits)
    {
        if (AllSameDigit(digits))
        {
            return Invalid("BR", "CNPJ", "CNPJ cannot consist of identical digits.");
        }

        var d1 = ComputeCnpjDigit(digits, CnpjWeights1);
        var d2 = ComputeCnpjDigit(digits, CnpjWeights2);
        if ((digits[12] - '0') != d1 || (digits[13] - '0') != d2)
        {
            return Invalid("BR", "CNPJ", "Invalid Brazil CNPJ check digits.");
        }

        var formatted = $"{digits[..2]}.{digits[2..5]}.{digits[5..8]}/{digits[8..12]}-{digits[12..]}";
        return new TaxIdValidationResult(true, "BR", "CNPJ", digits, formatted);
    }

    private static int ComputeCnpjDigit(string digits, int[] weights)
    {
        var sum = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            sum += (digits[i] - '0') * weights[i];
        }

        var rem = sum % 11;
        return rem < 2 ? 0 : 11 - rem;
    }

    public static TaxIdValidationResult ValidateMexicoRfc(string raw)
    {
        var cleaned = raw.Trim().Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        if (!MexicoRfcRegex().IsMatch(cleaned))
        {
            return Invalid("MX", "RFC", "Mexico RFC must be 12 (Persona Moral) or 13 (Persona Física) valid alphanumeric characters.");
        }

        var dateStart = cleaned.Length == 12 ? 3 : 4;
        var month = int.Parse(cleaned.AsSpan(dateStart + 2, 2), CultureInfo.InvariantCulture);
        var day = int.Parse(cleaned.AsSpan(dateStart + 4, 2), CultureInfo.InvariantCulture);
        if (month is < 1 or > 12 || day is < 1 or > 31)
        {
            return Invalid("MX", "RFC", "Mexico RFC contains an invalid YYMMDD date segment.");
        }

        var idType = cleaned.Length == 12 ? "RFC-Moral" : "RFC-Fisica";
        return new TaxIdValidationResult(true, "MX", idType, cleaned, cleaned);
    }

    public static TaxIdValidationResult ValidateColombiaNit(string raw)
    {
        var digits = ExtractDigits(raw);
        if (digits.Length is < 9 or > 11)
        {
            return Invalid("CO", "NIT", "Colombia NIT must contain 8-10 base digits plus 1 verification digit.");
        }

        var body = digits[..^1];
        var dv = digits[^1] - '0';
        var sum = 0;
        for (var i = 0; i < body.Length; i++)
        {
            var digit = body[body.Length - 1 - i] - '0';
            sum += digit * NitWeights[i];
        }

        var rem = sum % 11;
        var expected = rem > 1 ? 11 - rem : rem;
        if (dv != expected)
        {
            return Invalid("CO", "NIT", $"Invalid Colombia NIT verification digit (expected {expected}, got {dv}).");
        }

        var bodyNum = long.Parse(body, CultureInfo.InvariantCulture);
        var formatted = $"{bodyNum.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.')}-{dv}";
        return new TaxIdValidationResult(true, "CO", "NIT", $"{body}-{dv}", formatted);
    }

    public static TaxIdValidationResult ValidatePeruRuc(string raw)
    {
        var digits = ExtractDigits(raw);
        if (digits.Length != 11)
        {
            return Invalid("PE", "RUC", "Peru RUC must contain exactly 11 digits.");
        }

        var prefix = digits[..2];
        if (prefix is not ("10" or "15" or "17" or "20"))
        {
            return Invalid("PE", "RUC", "Peru RUC must start with 10, 15, 17, or 20.");
        }

        var sum = 0;
        for (var i = 0; i < 10; i++)
        {
            sum += (digits[i] - '0') * CuitWeights[i];
        }

        var expected = (11 - (sum % 11)) % 10;
        var actual = digits[10] - '0';
        if (actual != expected)
        {
            return Invalid("PE", "RUC", $"Invalid Peru RUC check digit (expected {expected}, got {actual}).");
        }

        return new TaxIdValidationResult(true, "PE", "RUC", digits, digits);
    }

    private static string ExtractDigits(string raw) =>
        new(raw.Where(char.IsAsciiDigit).ToArray());

    private static string ExtractAlphaNumericUpper(string raw) =>
        new(raw.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static bool AllSameDigit(string digits)
    {
        for (var i = 1; i < digits.Length; i++)
        {
            if (digits[i] != digits[0])
            {
                return false;
            }
        }

        return true;
    }

    private static TaxIdValidationResult Invalid(string cc, string idType, string message) =>
        new(false, cc, idType, string.Empty, string.Empty, message);
}
