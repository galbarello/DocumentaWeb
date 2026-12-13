using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using Documenta.Infrastructure.Observability;

namespace Documenta.Domain.GatePass;

public sealed partial class GateCheckService
{
    private sealed record OfflineReconciliation(
        bool SignatureValid,
        string LiveOutcome,
        List<string> DiscrepancyReasons,
        List<ClearanceDeficiency> LiveDeficiencies,
        IReadOnlyList<ClearanceWarning> LiveWarnings,
        RuleSubjectScope? SubjectScope,
        string SubjectId,
        string SubjectLabel,
        string ContractorOrgId,
        string? PhotoStorageKey,
        int BadgeVersion,
        DateTimeOffset? ValidUntilUtc);

    public async Task<OfflineScanSyncResponse> SyncOfflineScansAsync(
        string tenantId,
        OfflineScanSyncRequest request,
        TenantActorContext actor,
        DateTimeOffset? nowUtc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request.Scans);

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        TenantAuthorizationGuard.EnsureGateController(actor, tenantId);

        var normTenant = SlugNormalizer.Normalize(tenantId);
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("gatepass.gate.sync");
        activity?.SetTag("tenant.id", normTenant);
        activity?.SetTag("batch.size", request.Scans.Count);

        var ordered = request.Scans.OrderBy(s => s.ScannedAtUtc).ThenBy(s => s.Direction).ToList();
        var results = new List<OfflineScanSyncItemResult>(ordered.Count);
        var seenInBatch = new Dictionary<Guid, OfflineScanSyncItemResult>();
        var syncedCount = 0;
        var duplicateCount = 0;
        var discrepancyCount = 0;

        foreach (var item in ordered)
        {
            var normalizedOfflineOutcome = ValidateOfflineScanItem(normTenant, item, actor);

            if (seenInBatch.TryGetValue(item.ScanId, out var batchOriginal))
            {
                duplicateCount++;
                results.Add(batchOriginal with { SyncStatus = "Duplicate" });
                continue;
            }

            var existingLog = await readStore.GetGateLogByScanIdAsync(normTenant, item.ScanId, ct).ConfigureAwait(false);
            if (existingLog is not null)
            {
                duplicateCount++;
                var dupResult = MapDuplicateOfflineItem(existingLog, normalizedOfflineOutcome);
                seenInBatch[item.ScanId] = dupResult;
                results.Add(dupResult);
                continue;
            }

            var itemResult = await SyncSingleOfflineScanAsync(normTenant, item, normalizedOfflineOutcome, now, actor, ct).ConfigureAwait(false);
            syncedCount++;
            if (itemResult.HasDiscrepancy)
            {
                discrepancyCount++;
            }

            seenInBatch[item.ScanId] = itemResult;
            results.Add(itemResult);
        }

        activity?.SetTag("sync.synced", syncedCount);
        activity?.SetTag("sync.duplicates", duplicateCount);
        activity?.SetTag("sync.discrepancies", discrepancyCount);

        return new OfflineScanSyncResponse(normTenant, ordered.Count, syncedCount, duplicateCount, discrepancyCount, results);
    }

    private static string ValidateOfflineScanItem(string normTenant, OfflineScanItem item, TenantActorContext actor)
    {
        TenantAuthorizationGuard.EnsureGateController(actor, normTenant, item.SiteId);

        if (item.ScanId == Guid.Empty
            || string.IsNullOrWhiteSpace(item.SiteId)
            || string.IsNullOrWhiteSpace(item.GateId)
            || string.IsNullOrWhiteSpace(item.Token))
        {
            throw DomainError.Named(
                "invalid-gate-request",
                "Each offline scan must include a non-empty ScanId, SiteId, GateId, and Token.");
        }

        var normalizedOfflineOutcome = item.OfflineOutcome?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalizedOfflineOutcome is not ("GRANTED" or "DENIED"))
        {
            throw DomainError.Named(
                "invalid-gate-request",
                $"OfflineOutcome '{item.OfflineOutcome}' must be 'GRANTED' or 'DENIED'.");
        }

        return normalizedOfflineOutcome;
    }

    private static OfflineScanSyncItemResult MapDuplicateOfflineItem(GateLogEntryView existingLog, string normalizedOfflineOutcome) =>
        new(
            existingLog.ScanId, "Duplicate", existingLog.OfflineOutcome ?? normalizedOfflineOutcome,
            existingLog.Outcome, existingLog.HasDiscrepancy, existingLog.DiscrepancyReasons,
            existingLog.Deficiencies, existingLog.Warnings, existingLog.Direction,
            existingLog.SiteId, existingLog.GateId, existingLog.SubjectId, existingLog.SubjectLabel, existingLog.CheckedAtUtc);

    private async Task<OfflineScanSyncItemResult> SyncSingleOfflineScanAsync(
        string normTenant,
        OfflineScanItem item,
        string normalizedOfflineOutcome,
        DateTimeOffset now,
        TenantActorContext actor,
        CancellationToken ct)
    {
        var normSite = SlugNormalizer.Normalize(item.SiteId);
        var gateAggregateId = GateCheckAggregate.GetGateStreamId(normTenant, normSite, item.GateId);
        var verification = await tokenService
            .VerifyTokenAsync(normTenant, item.Token, item.ScannedAtUtc, validateExpiry: false, ct)
            .ConfigureAwait(false);

        var signatureValid = verification.IsValid
            && verification.Claims is not null
            && verification.SubjectGuid is not null
            && verification.SubjectScope is not null;

        var rec = signatureValid
            ? await ReconcileValidOfflineSignatureAsync(normTenant, normSite, item, normalizedOfflineOutcome, verification, now, ct).ConfigureAwait(false)
            : BuildInvalidOfflineReconciliation(normalizedOfflineOutcome, verification);

        var hasDiscrepancy = rec.DiscrepancyReasons.Count > 0
            || !string.Equals(normalizedOfflineOutcome, rec.LiveOutcome, StringComparison.Ordinal);

        await sender.SendAsync(new RecordGateCheckCommand(
            gateAggregateId, item.ScanId, normTenant, normSite, item.GateId.Trim(), item.Direction,
            rec.SubjectScope, rec.SubjectId, rec.SubjectLabel, rec.ContractorOrgId, rec.PhotoStorageKey, rec.BadgeVersion,
            rec.SignatureValid, rec.LiveOutcome, isOfflineSync: true, offlineOutcome: normalizedOfflineOutcome,
            hasDiscrepancy, rec.DiscrepancyReasons, rec.LiveDeficiencies, rec.LiveWarnings, rec.ValidUntilUtc,
            checkedAtUtc: item.ScannedAtUtc, syncedAtUtc: now, actor), ct).ConfigureAwait(false);

        DocumentaTelemetry.GateScans.Add(
            1,
            new KeyValuePair<string, object?>("tenant_id", normTenant),
            new KeyValuePair<string, object?>("site_id", normSite),
            new KeyValuePair<string, object?>("direction", item.Direction.ToString()),
            new KeyValuePair<string, object?>("outcome", rec.LiveOutcome),
            new KeyValuePair<string, object?>("mode", "offline"));

        return new OfflineScanSyncItemResult(
            item.ScanId, "Synced", normalizedOfflineOutcome, rec.LiveOutcome, hasDiscrepancy,
            rec.DiscrepancyReasons, rec.LiveDeficiencies, rec.LiveWarnings, item.Direction,
            normSite, item.GateId.Trim(), rec.SubjectId, rec.SubjectLabel, item.ScannedAtUtc);
    }

    private static OfflineReconciliation BuildInvalidOfflineReconciliation(
        string normalizedOfflineOutcome,
        GateQrVerificationResult verification)
    {
        var reasons = new List<string>();
        if (string.Equals(normalizedOfflineOutcome, "GRANTED", StringComparison.Ordinal))
        {
            reasons.Add($"INVALID-SIGNATURE: {verification.ErrorCode ?? "INVALID-QR"} - {verification.ErrorMessage}");
        }

        List<ClearanceDeficiency> deficiencies =
        [
            new ClearanceDeficiency(
                verification.ErrorCode ?? "INVALID-QR",
                "Signed QR Verification",
                RuleSubjectScope.Worker,
                verification.ErrorMessage ?? "QR token signature verification failed.")
        ];

        return new OfflineReconciliation(false, "DENIED", reasons, deficiencies, [], null, string.Empty, "Unknown", string.Empty, null, 0, null);
    }

    private async Task<OfflineReconciliation> ReconcileValidOfflineSignatureAsync(
        string normTenant,
        string normSite,
        OfflineScanItem item,
        string normalizedOfflineOutcome,
        GateQrVerificationResult verification,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var claims = verification.Claims!;
        var verifiedScope = verification.SubjectScope!.Value;
        var verifiedGuid = verification.SubjectGuid!.Value;
        var expiredAtScan = claims.Exp < item.ScannedAtUtc.ToUnixTimeSeconds();

        var (liveDecision, photoStorageKey, subjectLabel, contractorOrgId) =
            await EvaluateOfflineSubjectAsync(normTenant, normSite, verifiedScope, verifiedGuid, claims, now, ct).ConfigureAwait(false);

        var versionMatches = claims.Ver == liveDecision.BadgeVersion;
        var liveGranted = !expiredAtScan && versionMatches && liveDecision.IsGranted;
        var liveOutcome = liveGranted ? "GRANTED" : "DENIED";
        var liveDeficiencies = liveDecision.Deficiencies.ToList();

        if (expiredAtScan)
        {
            liveDeficiencies.Add(new ClearanceDeficiency("TOKEN-EXPIRED-AT-SCAN", "QR Token Expiry", verifiedScope, "QR token was expired at ScannedAtUtc."));
        }

        if (!versionMatches)
        {
            liveDeficiencies.Add(new ClearanceDeficiency("BADGE-REVOKED", "Badge Version", verifiedScope, $"Offline badge v{claims.Ver} superseded by current v{liveDecision.BadgeVersion}."));
        }

        var discrepancyReasons = CollectDiscrepancyReasons(normalizedOfflineOutcome, liveOutcome, expiredAtScan, versionMatches, claims.Ver, liveDecision);

        return new OfflineReconciliation(
            true, liveOutcome, discrepancyReasons, liveDeficiencies, liveDecision.Warnings,
            verifiedScope, verifiedGuid.ToString(), subjectLabel, contractorOrgId, photoStorageKey,
            claims.Ver, liveGranted ? liveDecision.ValidUntilUtc : null);
    }

    private async Task<(ClearanceDecision Decision, string? PhotoKey, string Label, string OrgId)> EvaluateOfflineSubjectAsync(
        string normTenant,
        string normSite,
        RuleSubjectScope verifiedScope,
        Guid verifiedGuid,
        GateQrClaims claims,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (verifiedScope == RuleSubjectScope.Worker)
        {
            var worker = await readStore.GetWorkerByIdAsync(normTenant, verifiedGuid, ct).ConfigureAwait(false);
            var decision = worker is not null
                ? await clearanceEvaluator.EvaluateWorkerAsync(worker, normSite, now, ct).ConfigureAwait(false)
                : await clearanceEvaluator.EvaluateWorkerAsync(normTenant, verifiedGuid, normSite, now, ct).ConfigureAwait(false);
            return (decision, worker?.PhotoStorageKey, worker?.FullName ?? FallbackLabel(claims.Lbl), worker?.ContractorOrgId ?? claims.Org);
        }

        var eq = await readStore.GetEquipmentByIdAsync(normTenant, verifiedGuid, ct).ConfigureAwait(false);
        var eqDecision = eq is not null
            ? await clearanceEvaluator.EvaluateEquipmentAsync(eq, normSite, now, ct).ConfigureAwait(false)
            : await clearanceEvaluator.EvaluateEquipmentAsync(normTenant, verifiedGuid, normSite, now, ct).ConfigureAwait(false);
        return (eqDecision, null, eq?.Label ?? FallbackLabel(claims.Lbl), eq?.ContractorOrgId ?? claims.Org);
    }

    private static List<string> CollectDiscrepancyReasons(
        string normalizedOfflineOutcome,
        string liveOutcome,
        bool expiredAtScan,
        bool versionMatches,
        int claimVersion,
        ClearanceDecision liveDecision)
    {
        var reasons = new List<string>();
        if (string.Equals(normalizedOfflineOutcome, "GRANTED", StringComparison.Ordinal))
        {
            if (expiredAtScan)
            {
                reasons.Add("TOKEN-EXPIRED-AT-SCAN: QR token was expired at ScannedAtUtc.");
            }

            if (!versionMatches)
            {
                reasons.Add($"BADGE-VERSION-SUPERSEDED: Offline badge v{claimVersion} superseded by current v{liveDecision.BadgeVersion}.");
            }

            if (!liveDecision.IsGranted)
            {
                foreach (var d in liveDecision.Deficiencies)
                {
                    reasons.Add($"POST-HOC-DEFICIENCY: {d.RuleCode} - {d.Reason}");
                }
            }
        }
        else if (string.Equals(liveOutcome, "GRANTED", StringComparison.Ordinal))
        {
            reasons.Add("OFFLINE-DENIED-LIVE-GRANTED: Offline scan denied a subject that is currently cleared.");
        }

        return reasons;
    }
}
