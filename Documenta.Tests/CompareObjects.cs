using KellermanSoftware.CompareNetObjects;

namespace Documenta.Tests;

public static class CompareObjects
{
    public static string? FindDifferences(object? expected, object? actual)
    {
        var compare = new CompareLogic(new ComparisonConfig
        {
            MaxDifferences = 10
        });

        var result = compare.Compare(expected, actual);
        if (result.AreEqual)
        {
            return null;
        }

        return result.DifferencesString
            .Trim('\r', '\n')
            .Replace("Object1", "expected", StringComparison.OrdinalIgnoreCase)
            .Replace("Object2", "actual", StringComparison.OrdinalIgnoreCase);
    }
}
