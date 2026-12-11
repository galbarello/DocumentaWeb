using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Documenta.Infrastructure.Storage;

public static class EventHashCalculator
{
    public const string GenesisHash =
        "0000000000000000000000000000000000000000000000000000000000000000";

    public static DateTimeOffset NormalizeTimestampUtc(DateTimeOffset timestampUtc)
    {
        var utc = timestampUtc.ToUniversalTime();
        var truncatedTicks = utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMillisecond);
        return new DateTimeOffset(truncatedTicks, TimeSpan.Zero);
    }

    public static string FormatTimestampUtc(DateTimeOffset timestampUtc) =>
        NormalizeTimestampUtc(timestampUtc)
            .ToString("yyyy-MM-ddTHH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static string BuildCanonicalInput(
        string previousHash,
        Guid aggregateId,
        int version,
        string eventType,
        string payload,
        DateTimeOffset timestampUtc)
    {
        ArgumentNullException.ThrowIfNull(previousHash);
        ArgumentNullException.ThrowIfNull(eventType);
        ArgumentNullException.ThrowIfNull(payload);

        return string.Concat(
            previousHash,
            "|",
            aggregateId.ToString("D", CultureInfo.InvariantCulture),
            "|",
            version.ToString(CultureInfo.InvariantCulture),
            "|",
            eventType,
            "|",
            payload,
            "|",
            FormatTimestampUtc(timestampUtc));
    }

    public static string ComputeHash(
        string previousHash,
        Guid aggregateId,
        int version,
        string eventType,
        string payload,
        DateTimeOffset timestampUtc)
    {
        var canonical = BuildCanonicalInput(previousHash, aggregateId, version, eventType, payload, timestampUtc);
        var bytes = Encoding.UTF8.GetBytes(canonical);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    public static string ComputeHash(StoredEventDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return ComputeHash(
            document.PreviousHash,
            document.AggregateId,
            document.Version,
            document.EventType,
            document.Payload,
            document.TimestampUtc);
    }
}
