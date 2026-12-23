using CsCheck;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Localization;
using NUnit.Framework;

namespace Documenta.Tests.PropertyBased;

[TestFixture]
public class LatamValidatorPropertyTests
{
    private static readonly int[] CuitWeights = [5, 4, 3, 2, 7, 6, 5, 4, 3, 2];

    private static string BuildValidArCuit(int prefixIdx, int body8Digits)
    {
        string[] prefixes = ["20", "23", "27", "30", "33"];
        var ten = $"{prefixes[prefixIdx]}{body8Digits:D8}";
        var sum = 0;
        for (var i = 0; i < 10; i++)
        {
            sum += (ten[i] - '0') * CuitWeights[i];
        }

        var mod = 11 - (sum % 11);
        var dv = mod == 11 ? 0 : (mod == 10 ? 9 : mod);
        if (mod == 10)
        {
            return BuildValidArCuit((prefixIdx + 1) % prefixes.Length, (body8Digits + 1) % 100_000_000);
        }

        return $"{ten}{dv}";
    }

    private static string BuildValidClRut(int body7Or8Digits)
    {
        var s = body7Or8Digits.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var sum = 0;
        var mul = 2;
        for (var i = s.Length - 1; i >= 0; i--)
        {
            sum += (s[i] - '0') * mul;
            mul = mul == 7 ? 2 : mul + 1;
        }

        var rem = 11 - (sum % 11);
        var dv = rem == 11 ? "0" : (rem == 10 ? "K" : rem.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return $"{s}-{dv}";
    }

    [Test]
    public void LatamTaxIdValidator_ValidArCuitAndClRut_DetectSingleDigitMutationAndAreIdempotent()
    {
        Gen.Select(Gen.Int[0, 4], Gen.Int[10_000_000, 99_999_999], Gen.Int[1, 9])
            .Sample(t =>
            {
                var (prefixIdx, body, delta) = t;
                var cuit = BuildValidArCuit(prefixIdx, body);
                var valid = LatamTaxIdValidator.Validate("AR", cuit);
                Assert.That(valid.IsValid, Is.True, $"Expected valid CUIT: {cuit}");

                var roundTrip = LatamTaxIdValidator.Validate("AR", valid.Formatted);
                Assert.That(roundTrip.IsValid, Is.True);
                Assert.That(roundTrip.Normalized, Is.EqualTo(valid.Normalized));

                var mutatedDv = ((cuit[^1] - '0' + delta) % 10).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var corrupted = cuit[..^1] + mutatedDv;
                Assert.That(LatamTaxIdValidator.Validate("AR", corrupted).IsValid, Is.False);
            }, iter: 150);

        Gen.Select(Gen.Int[5_000_000, 29_999_999], Gen.Int[1, 9])
            .Sample(t =>
            {
                var (body, delta) = t;
                var rut = BuildValidClRut(body);
                var valid = LatamTaxIdValidator.Validate("CL", rut);
                Assert.That(valid.IsValid, Is.True, $"Expected valid RUT: {rut}");

                var roundTrip = LatamTaxIdValidator.Validate("CL", valid.Formatted);
                Assert.That(roundTrip.IsValid, Is.True);
                Assert.That(roundTrip.Normalized, Is.EqualTo(valid.Normalized));

                var dvChar = rut[^1];
                var badDv = dvChar == 'K' ? '0' : (char)('0' + ((dvChar - '0' + delta) % 10));
                var corrupted = rut[..^1] + badDv;
                Assert.That(LatamTaxIdValidator.Validate("CL", corrupted).IsValid, Is.False);
            }, iter: 150);
    }

    [Test]
    public void StatutoryClauseAnalyzer_ArbitraryText_NeverThrowsAndNeverFalseMatchesHostTaxId()
    {
        string[] countries = ["AR", "CL", "MX", "CO", "PE"];
        Gen.Select(Gen.Int[0, countries.Length - 1], Gen.String)
            .Sample(t =>
            {
                var (ccIdx, text) = t;
                var cc = countries[ccIdx];
                var hostId = cc switch
                {
                    "AR" => "20-30123456-3",
                    "CL" => "11.111.111-1",
                    "MX" => "ABC200101AB1",
                    "CO" => "900.123.456-8",
                    "PE" => "20100047218",
                    _ => "20-30123456-3"
                };

                var safeText = (text ?? string.Empty).Replace(hostId, string.Empty, StringComparison.OrdinalIgnoreCase);
                var report = StatutoryClauseAnalyzer.Analyze(cc, safeText, hostId);
                Assert.That(report.CountryCode, Is.EqualTo(cc));
                if (!report.TaxIdsFound.Any(id => string.Equals(id, LatamTaxIdValidator.Validate(cc, hostId).Normalized, StringComparison.Ordinal)))
                {
                    Assert.That(report.HostTaxIdMatched, Is.False);
                }
            }, iter: 200);
    }
}
