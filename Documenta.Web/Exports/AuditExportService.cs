using Documenta.Infrastructure.Normalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;

namespace Documenta.Web.Exports;

public sealed class AuditExportService(
    IGatePassReadStore readStore,
    IEventStore eventStore,
    IBlobStorage blobStorage,
    ClearanceEvaluator clearanceEvaluator)
{
    private static readonly JsonSerializerOptions PrettyJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public async Task<byte[]> BuildAuditBundleZipAsync(
        string tenantId,
        string? contractorOrgId = null,
        Guid? workerId = null,
        Guid? equipmentId = null,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var generatedAtUtc = DateTimeOffset.UtcNow;

        var profiles = await readStore.GetProfilesAsync(normTenant, ct).ConfigureAwait(false);
        var orgs = await readStore.GetContractorOrgsAsync(normTenant, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            orgs = orgs.Where(o => string.Equals(o.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var workers = await readStore.GetWorkersAsync(normTenant, contractorOrgId, ct).ConfigureAwait(false);
        if (workerId.HasValue)
        {
            workers = workers.Where(w => w.Id == workerId.Value).ToList();
        }

        var equipment = await readStore.GetEquipmentAsync(normTenant, contractorOrgId, ct).ConfigureAwait(false);
        if (equipmentId.HasValue)
        {
            equipment = equipment.Where(e => e.Id == equipmentId.Value).ToList();
        }

        var credentials = await readStore.GetCredentialsAsync(normTenant, contractorOrgId, cancellationToken: ct).ConfigureAwait(false);
        if (workerId.HasValue)
        {
            credentials = credentials.Where(c =>
                string.Equals(c.SubjectId, workerId.Value.ToString(), StringComparison.OrdinalIgnoreCase)
                || c.SubjectScope == RuleSubjectScope.ContractorOrg).ToList();
        }
        else if (equipmentId.HasValue)
        {
            credentials = credentials.Where(c =>
                string.Equals(c.SubjectId, equipmentId.Value.ToString(), StringComparison.OrdinalIgnoreCase)
                || c.SubjectScope == RuleSubjectScope.ContractorOrg).ToList();
        }

        var gateLogs = await readStore.GetGateLogsAsync(normTenant, limit: 1000, cancellationToken: ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            gateLogs = gateLogs.Where(g => string.Equals(g.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var muster = await readStore.GetMusterEntriesAsync(normTenant, cancellationToken: ct).ConfigureAwait(false);
        var integrity = await eventStore.VerifyIntegrityAsync(ct).ConfigureAwait(false);
        var allEvents = await eventStore.GetAllEventsAsync(ct).ConfigureAwait(false);
        var tenantEvents = allEvents
            .Where(e => e.Event is GatePassEvent gp && string.Equals(gp.TenantId, normTenant, StringComparison.OrdinalIgnoreCase))
            .Select(e => new
            {
                e.AggregateId,
                e.Version,
                EventType = e.Event.GetType().Name,
                e.TimestampUtc,
                Event = (object)e.Event
            })
            .ToList();

        var manifestLines = new List<string>();
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void AddBytes(string entryPath, byte[] bytes)
            {
                var entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(bytes, 0, bytes.Length);
                var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
                manifestLines.Add($"{sha}  {entryPath}");
            }

            void AddJson(string entryPath, object obj) =>
                AddBytes(entryPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(obj, PrettyJson)));

            AddJson("summary.json", new
            {
                TenantId = normTenant,
                GeneratedAtUtc = generatedAtUtc,
                Filter = new { ContractorOrgId = contractorOrgId, WorkerId = workerId, EquipmentId = equipmentId },
                ProfilesCount = profiles.Count,
                ContractorOrgs = orgs,
                Workers = workers,
                Equipment = equipment,
                Credentials = credentials,
                GateLogsCount = gateLogs.Count,
                MusterEntries = muster
            });

            AddJson("events.json", tenantEvents);
            AddJson("gate-logs.json", gateLogs);
            AddJson("chain-verification.json", integrity);

            // Include original evidence blobs from S3/MinIO when present
            var addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cred in credentials)
            {
                if (string.IsNullOrWhiteSpace(cred.StorageKey) || !addedKeys.Add(cred.StorageKey))
                {
                    continue;
                }

                try
                {
                    await using var blob = await blobStorage.GetAsync(normTenant, cred.StorageKey, ct).ConfigureAwait(false);
                    if (blob is null)
                    {
                        continue;
                    }

                    using var blobMs = new MemoryStream();
                    await blob.Content.CopyToAsync(blobMs, ct).ConfigureAwait(false);
                    var safeName = SanitizeFileName(cred.FileName);
                    var prefix = cred.Sha256Hex.Length >= 8 ? cred.Sha256Hex[..8] : cred.Id.ToString("N")[..8];
                    AddBytes($"evidence/{prefix}_{safeName}", blobMs.ToArray());
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Skip missing/seed-only placeholder blobs gracefully
                }
            }

            // Write sha256sum-compatible manifest.sha256 covering every entry in the bundle
            var manifestBytes = Encoding.UTF8.GetBytes(string.Join("\n", manifestLines) + "\n");
            var manifestEntry = archive.CreateEntry("manifest.sha256", CompressionLevel.Optimal);
            using var manifestStream = manifestEntry.Open();
            manifestStream.Write(manifestBytes, 0, manifestBytes.Length);
        }

        return ms.ToArray();
    }

    public async Task<string> BuildGateLogsCsvAsync(string tenantId, string? siteId = null, CancellationToken ct = default)
    {
        var logs = await readStore.GetGateLogsAsync(tenantId, siteId, limit: 1000, cancellationToken: ct).ConfigureAwait(false);
        var sb = new StringBuilder();
        sb.AppendLine("ScanId,CheckedAtUtc,SiteId,GateId,Direction,Outcome,SubjectScope,SubjectLabel,ContractorOrgId,BadgeVersion,IsOfflineSync,HasDiscrepancy,Deficiencies");
        foreach (var l in logs)
        {
            var defs = string.Join(" | ", l.Deficiencies.Select(d => $"{d.RuleCode}: {d.Reason}"));
            sb.AppendLine(CsvRow(
                l.ScanId.ToString(),
                l.CheckedAtUtc.ToString("O"),
                l.SiteId,
                l.GateId,
                l.Direction.ToString(),
                l.Outcome,
                l.SubjectScope?.ToString() ?? string.Empty,
                l.SubjectLabel,
                l.ContractorOrgId,
                l.BadgeVersion.ToString(),
                l.IsOfflineSync.ToString(),
                l.HasDiscrepancy.ToString(),
                defs));
        }

        return sb.ToString();
    }

    public async Task<string> BuildMusterCsvAsync(string tenantId, string? siteId = null, CancellationToken ct = default)
    {
        var entries = await readStore.GetMusterEntriesAsync(tenantId, siteId, cancellationToken: ct).ConfigureAwait(false);
        var sb = new StringBuilder();
        sb.AppendLine("SiteId,SubjectScope,SubjectId,SubjectLabel,ContractorOrgId,EntryGateId,CheckedInAtUtc,BadgeVersion,HasDiscrepancy");
        foreach (var m in entries)
        {
            sb.AppendLine(CsvRow(
                m.SiteId,
                m.SubjectScope.ToString(),
                m.SubjectId,
                m.SubjectLabel,
                m.ContractorOrgId,
                m.EntryGateId,
                m.CheckedInAtUtc.ToString("O"),
                m.BadgeVersion.ToString(),
                m.HasDiscrepancy.ToString()));
        }

        return sb.ToString();
    }

    public async Task<string> BuildComplianceMatrixCsvAsync(string tenantId, string? contractorOrgId = null, CancellationToken ct = default)
    {
        var workers = await readStore.GetWorkersAsync(tenantId, contractorOrgId, ct).ConfigureAwait(false);
        var equipment = await readStore.GetEquipmentAsync(tenantId, contractorOrgId, ct).ConfigureAwait(false);

        var sb = new StringBuilder();
        sb.AppendLine("SubjectScope,SubjectId,SubjectLabel,ContractorOrgId,ClearanceStatus,IsGranted,ValidUntilUtc,UsedWaiver,Profiles,Deficiencies");

        foreach (var w in workers)
        {
            var d = await clearanceEvaluator.EvaluateWorkerAsync(tenantId, w.Id, ct: ct).ConfigureAwait(false);
            sb.AppendLine(CsvRow(
                "Worker",
                w.Id.ToString(),
                w.FullName,
                w.ContractorOrgId,
                d.Status.ToString(),
                d.IsGranted.ToString(),
                d.ValidUntilUtc?.ToString("O") ?? string.Empty,
                d.UsedTemporaryWaiver.ToString(),
                string.Join(";", w.AssignedProfileCodes),
                string.Join(" | ", d.Deficiencies.Select(x => $"{x.RuleCode}: {x.Reason}"))));
        }

        foreach (var eq in equipment)
        {
            var d = await clearanceEvaluator.EvaluateEquipmentAsync(tenantId, eq.Id, ct: ct).ConfigureAwait(false);
            sb.AppendLine(CsvRow(
                "Equipment",
                eq.Id.ToString(),
                eq.Label,
                eq.ContractorOrgId,
                d.Status.ToString(),
                d.IsGranted.ToString(),
                d.ValidUntilUtc?.ToString("O") ?? string.Empty,
                d.UsedTemporaryWaiver.ToString(),
                string.Join(";", eq.AssignedProfileCodes),
                string.Join(" | ", d.Deficiencies.Select(x => $"{x.RuleCode}: {x.Reason}"))));
        }

        return sb.ToString();
    }

    /// <summary>
    /// RFC-4180 CSV escaping with spreadsheet formula-injection neutralization (prefixes leading =,+,-,@ with ').
    /// </summary>
    public static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var safe = value;
        if (safe[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            safe = "'" + safe;
        }

        if (safe.Contains(',') || safe.Contains('"') || safe.Contains('\n') || safe.Contains('\r'))
        {
            return $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return safe;
    }

    private static string CsvRow(params string?[] fields) =>
        string.Join(",", fields.Select(EscapeCsvField));

    private static string SanitizeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "evidence.bin";
        }

        var name = Path.GetFileName(fileName);
        var clean = new string(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "evidence.bin" : clean;
    }
}
