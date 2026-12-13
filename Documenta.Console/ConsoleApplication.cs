using System.Globalization;
using System.Text.Json;
using Documenta.Infrastructure.Storage;
using MongoDB.Driver;

namespace Documenta.Console;

public static class ConsoleApplication
{
    private const string DefaultCollectionName = "events";
    private const string DefaultDatabaseName = "documenta";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private sealed record VerifyChainOptions(
        string? ConnectionOverride,
        string? DatabaseOverride,
        string CollectionName,
        bool AllowLegacyUnhashed,
        bool JsonOutput);

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, string, string, IEventStore>? storeFactory = null,
        Func<string, string?>? getEnv = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        getEnv ??= Environment.GetEnvironmentVariable;
        storeFactory ??= CreateMongoStore;

        var index = args.Length > 0 && string.Equals(args[0], "documenta", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        if (index >= args.Length || IsHelpFlag(args[index]))
        {
            await WriteUsageAsync(stdout).ConfigureAwait(false);
            return 0;
        }

        if (!string.Equals(args[index], "verify-chain", StringComparison.Ordinal))
        {
            await stderr.WriteLineAsync($"Unknown command '{args[index]}'. Run with '--help' for usage.").ConfigureAwait(false);
            return 2;
        }

        var (options, showHelp, parseError) = ParseVerifyChainArgs(args, index + 1);
        if (showHelp)
        {
            await WriteUsageAsync(stdout).ConfigureAwait(false);
            return 0;
        }

        if (parseError is not null || options is null)
        {
            await stderr.WriteLineAsync(parseError ?? "Invalid arguments.").ConfigureAwait(false);
            return 2;
        }

        return await ExecuteVerifyChainAsync(options, stdout, stderr, storeFactory, getEnv, cancellationToken).ConfigureAwait(false);
    }

    private static (VerifyChainOptions? Options, bool ShowHelp, string? Error) ParseVerifyChainArgs(string[] args, int index)
    {
        string? connectionOverride = null;
        string? databaseOverride = null;
        var collectionName = DefaultCollectionName;
        var allowLegacyUnhashed = false;
        var jsonOutput = false;

        while (index < args.Length)
        {
            var token = args[index];
            if (IsHelpFlag(token))
            {
                return (null, ShowHelp: true, null);
            }

            if (TryReadOptionValue(args, ref index, token, "-c", "--connection", out var connValue, out var connError))
            {
                if (connError is not null)
                {
                    return (null, false, connError);
                }

                connectionOverride = connValue;
                continue;
            }

            if (TryReadOptionValue(args, ref index, token, "-d", "--database", out var dbValue, out var dbError))
            {
                if (dbError is not null)
                {
                    return (null, false, dbError);
                }

                databaseOverride = dbValue;
                continue;
            }

            if (TryReadOptionValue(args, ref index, token, null, "--collection", out var colValue, out var colError))
            {
                if (colError is not null)
                {
                    return (null, false, colError);
                }

                collectionName = colValue!;
                continue;
            }

            if (string.Equals(token, "--allow-legacy", StringComparison.Ordinal))
            {
                allowLegacyUnhashed = true;
                index++;
                continue;
            }

            if (string.Equals(token, "--json", StringComparison.Ordinal))
            {
                jsonOutput = true;
                index++;
                continue;
            }

            var message = token.StartsWith('-')
                ? $"Unknown option '{token}' for 'verify-chain'. Run with '--help' for usage."
                : $"Unexpected argument '{token}' for 'verify-chain'. Run with '--help' for usage.";
            return (null, false, message);
        }

        return (new VerifyChainOptions(connectionOverride, databaseOverride, collectionName, allowLegacyUnhashed, jsonOutput), false, null);
    }

    private static async Task<int> ExecuteVerifyChainAsync(
        VerifyChainOptions options,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, string, string, IEventStore> storeFactory,
        Func<string, string?> getEnv,
        CancellationToken cancellationToken)
    {
        var connectionString = ResolveFirstNonEmpty(
            options.ConnectionOverride,
            getEnv("ConnectionStrings__MongoDb"),
            getEnv("DOCUMENTA_MONGODB_URI"),
            getEnv("MONGODB_URI"));

        if (connectionString is null)
        {
            await stderr.WriteLineAsync(
                "MongoDB connection string is required. Provide --connection (-c) or set ConnectionStrings__MongoDb, DOCUMENTA_MONGODB_URI, or MONGODB_URI.")
                .ConfigureAwait(false);
            return 2;
        }

        var databaseName = ResolveFirstNonEmpty(
            options.DatabaseOverride,
            getEnv("MongoDb__DatabaseName"),
            getEnv("DOCUMENTA_MONGODB_DATABASE"),
            TryExtractDatabaseName(connectionString))
            ?? DefaultDatabaseName;

        IntegrityVerificationResult result;
        try
        {
            var store = storeFactory(connectionString, databaseName, options.CollectionName);
            result = await store.VerifyIntegrityAsync(options.AllowLegacyUnhashed, cancellationToken).ConfigureAwait(false);
        }
        catch (MongoConfigurationException ex)
        {
            await stderr.WriteLineAsync($"Invalid MongoDB configuration: {ex.Message}").ConfigureAwait(false);
            return 2;
        }
        catch (MongoException ex)
        {
            await stderr.WriteLineAsync($"MongoDB error: {ex.Message}").ConfigureAwait(false);
            return 2;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await stderr.WriteLineAsync($"Failed to verify audit chain: {ex.Message}").ConfigureAwait(false);
            return 2;
        }

        if (options.JsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(result, JsonOptions)).ConfigureAwait(false);
        }
        else
        {
            await WriteHumanReadableReportAsync(stdout, result, databaseName, options.CollectionName).ConfigureAwait(false);
        }

        return result.IsValid ? 0 : 1;
    }

    private static IEventStore CreateMongoStore(string connectionString, string databaseName, string collectionName)
    {
        var client = new MongoClient(connectionString);
        var database = client.GetDatabase(databaseName);
        return new MongoStore(database, publisher: null, collectionName: collectionName);
    }

    private static string? TryExtractDatabaseName(string connectionString)
    {
        try
        {
            var url = MongoUrl.Create(connectionString);
            return string.IsNullOrWhiteSpace(url.DatabaseName) ? null : url.DatabaseName;
        }
        catch (MongoConfigurationException)
        {
            return null;
        }
    }

    private static string? ResolveFirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return null;
    }

    private static bool IsHelpFlag(string token) =>
        string.Equals(token, "-h", StringComparison.Ordinal) ||
        string.Equals(token, "--help", StringComparison.Ordinal);

    private static bool IsKnownOption(string token) =>
        IsHelpFlag(token) ||
        string.Equals(token, "-c", StringComparison.Ordinal) ||
        string.Equals(token, "--connection", StringComparison.Ordinal) ||
        token.StartsWith("--connection=", StringComparison.Ordinal) ||
        string.Equals(token, "-d", StringComparison.Ordinal) ||
        string.Equals(token, "--database", StringComparison.Ordinal) ||
        token.StartsWith("--database=", StringComparison.Ordinal) ||
        string.Equals(token, "--collection", StringComparison.Ordinal) ||
        token.StartsWith("--collection=", StringComparison.Ordinal) ||
        string.Equals(token, "--allow-legacy", StringComparison.Ordinal) ||
        string.Equals(token, "--json", StringComparison.Ordinal);

    private static bool TryReadOptionValue(
        string[] args,
        ref int index,
        string token,
        string? shortName,
        string longName,
        out string? value,
        out string? error)
    {
        var prefix = longName + "=";
        if (token.StartsWith(prefix, StringComparison.Ordinal))
        {
            var inlineValue = token[prefix.Length..];
            if (string.IsNullOrWhiteSpace(inlineValue))
            {
                value = null;
                error = $"Missing value for option '{longName}'.";
                return true;
            }

            value = inlineValue;
            error = null;
            index++;
            return true;
        }

        var matchesShort = shortName is not null && string.Equals(token, shortName, StringComparison.Ordinal);
        var matchesLong = string.Equals(token, longName, StringComparison.Ordinal);
        if (!matchesShort && !matchesLong)
        {
            value = null;
            error = null;
            return false;
        }

        if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]) || IsKnownOption(args[index + 1]))
        {
            value = null;
            error = $"Missing value for option '{token}'.";
            return true;
        }

        value = args[index + 1];
        error = null;
        index += 2;
        return true;
    }

    private static async Task WriteHumanReadableReportAsync(
        TextWriter stdout,
        IntegrityVerificationResult result,
        string databaseName,
        string collectionName)
    {
        var status = result.IsValid ? "VALID" : "COMPROMISED";
        await stdout.WriteLineAsync($"Audit chain status: {status}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"Target: database='{databaseName}', collection='{collectionName}'").ConfigureAwait(false);
        await stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Total events checked: {result.TotalEventsChecked}")).ConfigureAwait(false);
        await stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Verified events: {result.VerifiedEvents}")).ConfigureAwait(false);
        await stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Unhashed events: {result.UnhashedEvents}")).ConfigureAwait(false);
        await stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Aggregates checked: {result.AggregatesChecked}")).ConfigureAwait(false);
        await stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Verified at (UTC): {result.VerifiedAtUtc:O}")).ConfigureAwait(false);

        if (result.CompromisedEvents.Count > 0)
        {
            await stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Compromised events ({result.CompromisedEvents.Count}):")).ConfigureAwait(false);
            foreach (var item in result.CompromisedEvents)
            {
                var line = string.Create(
                    CultureInfo.InvariantCulture,
                    $"  - AggregateId={item.AggregateId:D} Version=v{item.Version} EventType={item.EventType} Reason={item.Reason} ExpectedHash={item.ExpectedHash ?? "<none>"} ActualHash={item.ActualHash ?? "<none>"}");
                await stdout.WriteLineAsync(line).ConfigureAwait(false);
            }
        }
    }

    private static async Task WriteUsageAsync(TextWriter stdout)
    {
        await stdout.WriteLineAsync("Documenta CLI").ConfigureAwait(false);
        await stdout.WriteLineAsync().ConfigureAwait(false);
        await stdout.WriteLineAsync("Usage:").ConfigureAwait(false);
        await stdout.WriteLineAsync("  documenta verify-chain [options]").ConfigureAwait(false);
        await stdout.WriteLineAsync().ConfigureAwait(false);
        await stdout.WriteLineAsync("Commands:").ConfigureAwait(false);
        await stdout.WriteLineAsync("  verify-chain          Verify SHA-256 hash chain integrity across the MongoDB event store.").ConfigureAwait(false);
        await stdout.WriteLineAsync().ConfigureAwait(false);
        await stdout.WriteLineAsync("Options for verify-chain:").ConfigureAwait(false);
        await stdout.WriteLineAsync("  -c, --connection <uri>   MongoDB connection string (env: ConnectionStrings__MongoDb, DOCUMENTA_MONGODB_URI, MONGODB_URI)").ConfigureAwait(false);
        await stdout.WriteLineAsync("  -d, --database <name>    MongoDB database name (env: MongoDb__DatabaseName, DOCUMENTA_MONGODB_DATABASE, or URI, default: documenta)").ConfigureAwait(false);
        await stdout.WriteLineAsync("      --collection <name>  Event collection name (default: events)").ConfigureAwait(false);
        await stdout.WriteLineAsync("      --allow-legacy       Tolerate legacy unhashed prefix events").ConfigureAwait(false);
        await stdout.WriteLineAsync("      --json               Emit structured IntegrityVerificationResult JSON to stdout").ConfigureAwait(false);
        await stdout.WriteLineAsync("  -h, --help               Show this help message").ConfigureAwait(false);
        await stdout.WriteLineAsync().ConfigureAwait(false);
        await stdout.WriteLineAsync("Exit codes:").ConfigureAwait(false);
        await stdout.WriteLineAsync("  0  Audit chain valid (or help displayed)").ConfigureAwait(false);
        await stdout.WriteLineAsync("  1  Audit chain compromised / tampered events detected").ConfigureAwait(false);
        await stdout.WriteLineAsync("  2  Invalid CLI usage, missing configuration, or MongoDB connectivity error").ConfigureAwait(false);
    }
}
