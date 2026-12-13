using System.Diagnostics;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Observability;
using Documenta.Infrastructure.Storage;

namespace Documenta.Domain.GatePass;

public sealed record GateScanRequest(
    string Token,
    string SiteId,
    string GateId,
    GateDirection Direction = GateDirection.Entry,
    Guid? ScanId = null);

public sealed record GateScanResponse(
    Guid ScanId,
    Guid GateAggregateId,
    string Outcome, // "GRANTED" | "DENIED"
    bool IsGranted,
    GateDirection Direction,
    string TenantId,
    string SiteId,
    string GateId,
    RuleSubjectScope? SubjectScope,
    string SubjectId,
    string SubjectLabel,
    string ContractorOrgId,
    string? PhotoStorageKey,
    int BadgeVersion,
    DateTimeOffset? ValidUntilUtc,
    bool UsedTemporaryWaiver,
    IReadOnlyList<ClearanceDeficiency> Deficiencies,
    IReadOnlyList<ClearanceWarning> Warnings,
    DateTimeOffset CheckedAtUtc,
    bool WasDuplicate);

public sealed record OfflineScanItem(
    Guid ScanId,
    string Token,
    string SiteId,
    string GateId,
    GateDirection Direction,
    DateTimeOffset ScannedAtUtc,
    string OfflineOutcome, // "GRANTED" | "DENIED"
    string? OfflineReason = null);

public sealed record OfflineScanSyncRequest(
    IReadOnlyList<OfflineScanItem> Scans);

public sealed record OfflineScanSyncItemResult(
    Guid ScanId,
    string SyncStatus, // "Synced" | "Duplicate"
    string OfflineOutcome,
    string LiveOutcome,
    bool HasDiscrepancy,
    IReadOnlyList<string> DiscrepancyReasons,
    IReadOnlyList<ClearanceDeficiency> LiveDeficiencies,
    IReadOnlyList<ClearanceWarning> LiveWarnings,
    GateDirection Direction,
    string SiteId,
    string GateId,
    string SubjectId,
    string SubjectLabel,
    DateTimeOffset ScannedAtUtc);

public sealed record OfflineScanSyncResponse(
    string TenantId,
    int TotalSubmitted,
    int SyncedCount,
    int DuplicateCount,
    int DiscrepancyCount,
    IReadOnlyList<OfflineScanSyncItemResult> Results);

public sealed class GateCheckService(
    ISender sender,
    IGatePassReadStore readStore,
    ClearanceEvaluator clearanceEvaluator,
    GateQrTokenService tokenService,
    IEventStore eventStore,
    INotificationDispatcher? notifications = null)
{
    private readonly INotificationDispatcher _notifications = notifications ?? NullNotificationDispatcher.Instance;
    public Task<GateScanResponse> ScanAsync(
        string tenantId,
        GateScanRequest request,
        TenantActorContext actor,
        CancellationToken ct = default) =>
        ScanAsync(tenantId, request, actor, nowUtc: null, ct);

    public async Task<GateScanResponse> ScanAsync(
        string tenantId,
        GateScanRequest request,
        TenantActorContext actor,
        DateTimeOffset? nowUtc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);

        var sw = Stopwatch.StartNew();
        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("gatepass.gate.scan");
        activity?.SetTag("tenant.id", tenantId);
        activity?.SetTag("site.id", request.SiteId);
        activity?.SetTag("gate.id", request.GateId);
        activity?.SetTag("direction", request.Direction.ToString());

        TenantAuthorizationGuard.EnsureGateController(actor, tenantId, request.SiteId);

        if (string.IsNullOrWhiteSpace(request.SiteId))
        {
            throw DomainError.Named("invalid-gate-request", "SiteId is required.");
        }

        if (string.IsNullOrWhiteSpace(request.GateId))
        {
            throw DomainError.Named("invalid-gate-request", "GateId is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Token))
        {
            throw DomainError.Named("invalid-gate-request", "Token is required.");
        }

        if (request.ScanId == Guid.Empty)
        {
            throw DomainError.Named("invalid-gate-request", "ScanId cannot be empty.");
        }

        var normTenant = tenantId.Trim().ToLowerInvariant();
        var normSite = request.SiteId.Trim().ToLowerInvariant();
        var gateAggregateId = GateCheckAggregate.GetSiteStreamId(normTenant, normSite);
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        if (request.ScanId is { } suppliedScanId)
        {
            var existing = await readStore.GetGateLogByScanIdAsync(normTenant, suppliedScanId, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                activity?.SetTag("outcome", existing.Outcome);
                activity?.SetTag("scan.duplicate", true);
                return new GateScanResponse(
                    ScanId: existing.ScanId,
                    GateAggregateId: existing.GateAggregateId,
                    Outcome: existing.Outcome,
                    IsGranted: string.Equals(existing.Outcome, "GRANTED", StringComparison.Ordinal),
                    Direction: existing.Direction,
                    TenantId: existing.TenantId,
                    SiteId: existing.SiteId,
                    GateId: existing.GateId,
                    SubjectScope: existing.SubjectScope,
                    SubjectId: existing.SubjectId,
                    SubjectLabel: existing.SubjectLabel,
                    ContractorOrgId: existing.ContractorOrgId,
                    PhotoStorageKey: existing.PhotoStorageKey,
                    BadgeVersion: existing.BadgeVersion,
                    ValidUntilUtc: null,
                    UsedTemporaryWaiver: existing.Warnings.Any(w =>
                        w.Message.Contains("Temporary waiver", StringComparison.OrdinalIgnoreCase)),
                    Deficiencies: existing.Deficiencies,
                    Warnings: existing.Warnings,
                    CheckedAtUtc: existing.CheckedAtUtc,
                    WasDuplicate: true);
            }
        }

        var scanId = request.ScanId ?? Guid.NewGuid();
        var verification = await tokenService
            .VerifyTokenAsync(normTenant, request.Token, now, validateExpiry: true, ct)
            .ConfigureAwait(false);

        var signatureValid = verification.IsValid
            || (verification.Claims is not null
                && verification.SubjectGuid is not null
                && verification.SubjectScope is not null);

        if (!verification.IsValid)
        {
            var subScope = verification.SubjectScope;
            var subjectId = string.Empty;
            var subjectLabel = "Unknown";
            var contractorOrgId = string.Empty;
            string? photoStorageKey = null;
            var badgeVersion = 0;

            if (verification.SubjectGuid is { } subGuid && subScope is not null)
            {
                subjectId = subGuid.ToString();
                if (subScope == RuleSubjectScope.Worker)
                {
                    var worker = await readStore.GetWorkerByIdAsync(normTenant, subGuid, ct).ConfigureAwait(false);
                    subjectLabel = worker?.FullName ?? FallbackLabel(verification.Claims?.Lbl);
                    contractorOrgId = worker?.ContractorOrgId ?? verification.Claims?.Org ?? string.Empty;
                    photoStorageKey = worker?.PhotoStorageKey;
                    badgeVersion = worker?.BadgeVersion ?? verification.Claims?.Ver ?? 0;
                }
                else
                {
                    var eq = await readStore.GetEquipmentByIdAsync(normTenant, subGuid, ct).ConfigureAwait(false);
                    subjectLabel = eq?.Label ?? FallbackLabel(verification.Claims?.Lbl);
                    contractorOrgId = eq?.ContractorOrgId ?? verification.Claims?.Org ?? string.Empty;
                    badgeVersion = eq?.BadgeVersion ?? verification.Claims?.Ver ?? 0;
                }
            }

            var deficiency = new ClearanceDeficiency(
                verification.ErrorCode ?? "INVALID-QR",
                "Signed QR Verification",
                subScope ?? RuleSubjectScope.Worker,
                verification.ErrorMessage ?? "QR token verification failed.");

            IReadOnlyList<ClearanceDeficiency> deficiencies = [deficiency];
            await sender.SendAsync(new RecordGateCheckCommand(
                gateAggregateId,
                scanId,
                normTenant,
                normSite,
                request.GateId.Trim(),
                request.Direction,
                subScope,
                subjectId,
                subjectLabel,
                contractorOrgId,
                photoStorageKey,
                badgeVersion,
                signatureValid,
                "DENIED",
                isOfflineSync: false,
                offlineOutcome: null,
                hasDiscrepancy: false,
                discrepancyReasons: [],
                deficiencies,
                warnings: [],
                validUntilUtc: null,
                checkedAtUtc: now,
                syncedAtUtc: null,
                actor), ct).ConfigureAwait(false);

            sw.Stop();
            activity?.SetTag("outcome", "DENIED");
            activity?.SetTag("error.code", deficiency.RuleCode);
            DocumentaTelemetry.GateScans.Add(
                1,
                new KeyValuePair<string, object?>("tenant_id", normTenant),
                new KeyValuePair<string, object?>("site_id", normSite),
                new KeyValuePair<string, object?>("direction", request.Direction.ToString()),
                new KeyValuePair<string, object?>("outcome", "DENIED"),
                new KeyValuePair<string, object?>("mode", "online"));
            DocumentaTelemetry.GateScanDurationMs.Record(
                sw.Elapsed.TotalMilliseconds,
                new KeyValuePair<string, object?>("tenant_id", normTenant),
                new KeyValuePair<string, object?>("mode", "online"),
                new KeyValuePair<string, object?>("outcome", "DENIED"));
            DocumentaTelemetry.SecurityDenied.Add(
                1,
                new KeyValuePair<string, object?>("tenant_id", normTenant),
                new KeyValuePair<string, object?>("code", deficiency.RuleCode));

            return new GateScanResponse(
                ScanId: scanId,
                GateAggregateId: gateAggregateId,
                Outcome: "DENIED",
                IsGranted: false,
                Direction: request.Direction,
                TenantId: normTenant,
                SiteId: normSite,
                GateId: request.GateId.Trim(),
                SubjectScope: subScope,
                SubjectId: subjectId,
                SubjectLabel: subjectLabel,
                ContractorOrgId: contractorOrgId,
                PhotoStorageKey: photoStorageKey,
                BadgeVersion: badgeVersion,
                ValidUntilUtc: null,
                UsedTemporaryWaiver: false,
                Deficiencies: deficiencies,
                Warnings: [],
                CheckedAtUtc: now,
                WasDuplicate: false);
        }

        var claims = verification.Claims!;
        var verifiedScope = verification.SubjectScope!.Value;
        var verifiedGuid = verification.SubjectGuid!.Value;

        ClearanceDecision decision;
        string? workerPhotoKey = null;
        if (verifiedScope == RuleSubjectScope.Worker)
        {
            decision = await clearanceEvaluator
                .EvaluateWorkerAsync(normTenant, verifiedGuid, normSite, now, ct)
                .ConfigureAwait(false);
            var worker = await readStore.GetWorkerByIdAsync(normTenant, verifiedGuid, ct).ConfigureAwait(false);
            workerPhotoKey = worker?.PhotoStorageKey;
        }
        else
        {
            decision = await clearanceEvaluator
                .EvaluateEquipmentAsync(normTenant, verifiedGuid, normSite, now, ct)
                .ConfigureAwait(false);
        }

        var evalDeficiencies = decision.Deficiencies.ToList();
        var isGranted = decision.IsGranted;
        if (claims.Ver != decision.BadgeVersion)
        {
            evalDeficiencies.Add(new ClearanceDeficiency(
                "BADGE-REVOKED",
                "Badge Version",
                verifiedScope,
                $"QR badge version v{claims.Ver} has been superseded by v{decision.BadgeVersion}."));
            isGranted = false;
        }

        var outcome = isGranted ? "GRANTED" : "DENIED";
        var validUntil = isGranted ? decision.ValidUntilUtc : null;
        var usedWaiver = isGranted && decision.UsedTemporaryWaiver;
        var resolvedLabel = string.IsNullOrWhiteSpace(decision.SubjectLabel) ? FallbackLabel(claims.Lbl) : decision.SubjectLabel;
        var resolvedOrg = string.IsNullOrWhiteSpace(decision.ContractorOrgId) ? claims.Org : decision.ContractorOrgId;

        await sender.SendAsync(new RecordGateCheckCommand(
            gateAggregateId,
            scanId,
            normTenant,
            normSite,
            request.GateId.Trim(),
            request.Direction,
            verifiedScope,
            verifiedGuid.ToString(),
            resolvedLabel,
            resolvedOrg,
            workerPhotoKey,
            claims.Ver,
            signatureValid: true,
            outcome,
            isOfflineSync: false,
            offlineOutcome: null,
            hasDiscrepancy: false,
            discrepancyReasons: [],
            evalDeficiencies,
            decision.Warnings,
            validUntil,
            checkedAtUtc: now,
            syncedAtUtc: null,
            actor), ct).ConfigureAwait(false);

        var response = new GateScanResponse(
            ScanId: scanId,
            GateAggregateId: gateAggregateId,
            Outcome: outcome,
            IsGranted: isGranted,
            Direction: request.Direction,
            TenantId: normTenant,
            SiteId: normSite,
            GateId: request.GateId.Trim(),
            SubjectScope: verifiedScope,
            SubjectId: verifiedGuid.ToString(),
            SubjectLabel: resolvedLabel,
            ContractorOrgId: resolvedOrg,
            PhotoStorageKey: workerPhotoKey,
            BadgeVersion: claims.Ver,
            ValidUntilUtc: validUntil,
            UsedTemporaryWaiver: usedWaiver,
            Deficiencies: evalDeficiencies,
            Warnings: decision.Warnings,
            CheckedAtUtc: now,
            WasDuplicate: false);

        sw.Stop();
        activity?.SetTag("outcome", outcome);
        DocumentaTelemetry.GateScans.Add(
            1,
            new KeyValuePair<string, object?>("tenant_id", normTenant),
            new KeyValuePair<string, object?>("site_id", normSite),
            new KeyValuePair<string, object?>("direction", request.Direction.ToString()),
            new KeyValuePair<string, object?>("outcome", outcome),
            new KeyValuePair<string, object?>("mode", "online"));
        DocumentaTelemetry.GateScanDurationMs.Record(
            sw.Elapsed.TotalMilliseconds,
            new KeyValuePair<string, object?>("tenant_id", normTenant),
            new KeyValuePair<string, object?>("mode", "online"),
            new KeyValuePair<string, object?>("outcome", outcome));

        if (!isGranted)
        {
            await _notifications.DispatchAsync(new NotificationPayload(
                Guid.NewGuid(),
                normTenant,
                NotificationEventType.GateAccessDenied,
                $"Gate Access Denied ({normSite}/{request.GateId})",
                $"{resolvedLabel} was denied {request.Direction} at {normSite}/{request.GateId}: {string.Join("; ", evalDeficiencies.Select(d => d.Reason))}",
                verifiedGuid.ToString(),
                resolvedOrg,
                new Dictionary<string, string> { ["siteId"] = normSite, ["gateId"] = request.GateId.Trim() },
                now), ct).ConfigureAwait(false);
        }

        return response;
    }

    public Task<OfflineScanSyncResponse> SyncOfflineScansAsync(
        string tenantId,
        OfflineScanSyncRequest request,
        TenantActorContext actor,
        CancellationToken ct = default) =>
        SyncOfflineScansAsync(tenantId, request, actor, nowUtc: null, ct);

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

        var normTenant = tenantId.Trim().ToLowerInvariant();
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("gatepass.gate.sync");
        activity?.SetTag("tenant.id", normTenant);
        activity?.SetTag("batch.size", request.Scans.Count);

        var ordered = request.Scans
            .OrderBy(s => s.ScannedAtUtc)
            .ThenBy(s => s.Direction)
            .ToList();

        var results = new List<OfflineScanSyncItemResult>(ordered.Count);
        var seenInBatch = new Dictionary<Guid, OfflineScanSyncItemResult>();
        var syncedCount = 0;
        var duplicateCount = 0;
        var discrepancyCount = 0;

        foreach (var item in ordered)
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
                var dupResult = new OfflineScanSyncItemResult(
                    ScanId: existingLog.ScanId,
                    SyncStatus: "Duplicate",
                    OfflineOutcome: existingLog.OfflineOutcome ?? normalizedOfflineOutcome,
                    LiveOutcome: existingLog.Outcome,
                    HasDiscrepancy: existingLog.HasDiscrepancy,
                    DiscrepancyReasons: existingLog.DiscrepancyReasons,
                    LiveDeficiencies: existingLog.Deficiencies,
                    LiveWarnings: existingLog.Warnings,
                    Direction: existingLog.Direction,
                    SiteId: existingLog.SiteId,
                    GateId: existingLog.GateId,
                    SubjectId: existingLog.SubjectId,
                    SubjectLabel: existingLog.SubjectLabel,
                    ScannedAtUtc: existingLog.CheckedAtUtc);
                seenInBatch[item.ScanId] = dupResult;
                results.Add(dupResult);
                continue;
            }

            var normSite = item.SiteId.Trim().ToLowerInvariant();
            var gateAggregateId = GateCheckAggregate.GetSiteStreamId(normTenant, normSite);

            var verification = await tokenService
                .VerifyTokenAsync(normTenant, item.Token, item.ScannedAtUtc, validateExpiry: false, ct)
                .ConfigureAwait(false);

            var signatureValid = verification.IsValid
                && verification.Claims is not null
                && verification.SubjectGuid is not null
                && verification.SubjectScope is not null;

            string liveOutcome;
            var discrepancyReasons = new List<string>();
            List<ClearanceDeficiency> liveDeficiencies;
            IReadOnlyList<ClearanceWarning> liveWarnings;
            RuleSubjectScope? subjectScope;
            string subjectId;
            string subjectLabel;
            string contractorOrgId;
            string? photoStorageKey = null;
            int badgeVersion;
            DateTimeOffset? validUntil = null;

            if (!signatureValid)
            {
                liveOutcome = "DENIED";
                if (string.Equals(normalizedOfflineOutcome, "GRANTED", StringComparison.Ordinal))
                {
                    discrepancyReasons.Add(
                        $"INVALID-SIGNATURE: {verification.ErrorCode ?? "INVALID-QR"} - {verification.ErrorMessage}");
                }

                liveDeficiencies =
                [
                    new ClearanceDeficiency(
                        verification.ErrorCode ?? "INVALID-QR",
                        "Signed QR Verification",
                        RuleSubjectScope.Worker,
                        verification.ErrorMessage ?? "QR token signature verification failed.")
                ];
                liveWarnings = [];
                subjectScope = null;
                subjectId = string.Empty;
                subjectLabel = "Unknown";
                contractorOrgId = string.Empty;
                badgeVersion = 0;
            }
            else
            {
                var claims = verification.Claims!;
                var verifiedScope = verification.SubjectScope!.Value;
                var verifiedGuid = verification.SubjectGuid!.Value;

                var expiredAtScan = claims.Exp < item.ScannedAtUtc.ToUnixTimeSeconds();

                ClearanceDecision liveDecision;
                if (verifiedScope == RuleSubjectScope.Worker)
                {
                    liveDecision = await clearanceEvaluator
                        .EvaluateWorkerAsync(normTenant, verifiedGuid, normSite, now, ct)
                        .ConfigureAwait(false);
                    var worker = await readStore.GetWorkerByIdAsync(normTenant, verifiedGuid, ct).ConfigureAwait(false);
                    photoStorageKey = worker?.PhotoStorageKey;
                    subjectLabel = worker?.FullName ?? FallbackLabel(claims.Lbl);
                    contractorOrgId = worker?.ContractorOrgId ?? claims.Org;
                }
                else
                {
                    liveDecision = await clearanceEvaluator
                        .EvaluateEquipmentAsync(normTenant, verifiedGuid, normSite, now, ct)
                        .ConfigureAwait(false);
                    var eq = await readStore.GetEquipmentByIdAsync(normTenant, verifiedGuid, ct).ConfigureAwait(false);
                    subjectLabel = eq?.Label ?? FallbackLabel(claims.Lbl);
                    contractorOrgId = eq?.ContractorOrgId ?? claims.Org;
                }

                var versionMatches = claims.Ver == liveDecision.BadgeVersion;
                var liveGranted = !expiredAtScan && versionMatches && liveDecision.IsGranted;
                liveOutcome = liveGranted ? "GRANTED" : "DENIED";
                validUntil = liveGranted ? liveDecision.ValidUntilUtc : null;

                liveDeficiencies = liveDecision.Deficiencies.ToList();
                if (expiredAtScan)
                {
                    liveDeficiencies.Add(new ClearanceDeficiency(
                        "TOKEN-EXPIRED-AT-SCAN",
                        "QR Token Expiry",
                        verifiedScope,
                        "QR token was expired at ScannedAtUtc."));
                }

                if (!versionMatches)
                {
                    liveDeficiencies.Add(new ClearanceDeficiency(
                        "BADGE-REVOKED",
                        "Badge Version",
                        verifiedScope,
                        $"Offline badge v{claims.Ver} superseded by current v{liveDecision.BadgeVersion}."));
                }

                liveWarnings = liveDecision.Warnings;
                subjectScope = verifiedScope;
                subjectId = verifiedGuid.ToString();
                badgeVersion = claims.Ver;

                if (string.Equals(normalizedOfflineOutcome, "GRANTED", StringComparison.Ordinal))
                {
                    if (expiredAtScan)
                    {
                        discrepancyReasons.Add("TOKEN-EXPIRED-AT-SCAN: QR token was expired at ScannedAtUtc.");
                    }

                    if (!versionMatches)
                    {
                        discrepancyReasons.Add(
                            $"BADGE-VERSION-SUPERSEDED: Offline badge v{claims.Ver} superseded by current v{liveDecision.BadgeVersion}.");
                    }

                    if (!liveDecision.IsGranted)
                    {
                        foreach (var d in liveDecision.Deficiencies)
                        {
                            discrepancyReasons.Add($"POST-HOC-DEFICIENCY: {d.RuleCode} - {d.Reason}");
                        }
                    }
                }
                else if (string.Equals(liveOutcome, "GRANTED", StringComparison.Ordinal))
                {
                    discrepancyReasons.Add(
                        "OFFLINE-DENIED-LIVE-GRANTED: Offline scan denied a subject that is currently cleared.");
                }
            }

            var hasDiscrepancy = discrepancyReasons.Count > 0
                || !string.Equals(normalizedOfflineOutcome, liveOutcome, StringComparison.Ordinal);

            await sender.SendAsync(new RecordGateCheckCommand(
                gateAggregateId,
                item.ScanId,
                normTenant,
                normSite,
                item.GateId.Trim(),
                item.Direction,
                subjectScope,
                subjectId,
                subjectLabel,
                contractorOrgId,
                photoStorageKey,
                badgeVersion,
                signatureValid,
                liveOutcome,
                isOfflineSync: true,
                offlineOutcome: normalizedOfflineOutcome,
                hasDiscrepancy,
                discrepancyReasons,
                liveDeficiencies,
                liveWarnings,
                validUntil,
                checkedAtUtc: item.ScannedAtUtc,
                syncedAtUtc: now,
                actor), ct).ConfigureAwait(false);

            syncedCount++;
            if (hasDiscrepancy)
            {
                discrepancyCount++;
            }

            var itemResult = new OfflineScanSyncItemResult(
                ScanId: item.ScanId,
                SyncStatus: "Synced",
                OfflineOutcome: normalizedOfflineOutcome,
                LiveOutcome: liveOutcome,
                HasDiscrepancy: hasDiscrepancy,
                DiscrepancyReasons: discrepancyReasons,
                LiveDeficiencies: liveDeficiencies,
                LiveWarnings: liveWarnings,
                Direction: item.Direction,
                SiteId: normSite,
                GateId: item.GateId.Trim(),
                SubjectId: subjectId,
                SubjectLabel: subjectLabel,
                ScannedAtUtc: item.ScannedAtUtc);

            seenInBatch[item.ScanId] = itemResult;
            results.Add(itemResult);
            DocumentaTelemetry.GateScans.Add(
                1,
                new KeyValuePair<string, object?>("tenant_id", normTenant),
                new KeyValuePair<string, object?>("site_id", normSite),
                new KeyValuePair<string, object?>("direction", item.Direction.ToString()),
                new KeyValuePair<string, object?>("outcome", liveOutcome),
                new KeyValuePair<string, object?>("mode", "offline"));
        }

        activity?.SetTag("sync.synced", syncedCount);
        activity?.SetTag("sync.duplicates", duplicateCount);
        activity?.SetTag("sync.discrepancies", discrepancyCount);

        return new OfflineScanSyncResponse(
            TenantId: normTenant,
            TotalSubmitted: ordered.Count,
            SyncedCount: syncedCount,
            DuplicateCount: duplicateCount,
            DiscrepancyCount: discrepancyCount,
            Results: results);
    }

    public async Task<GateLogsResponse> GetGateLogsAsync(
        string tenantId,
        string? siteId = null,
        GateDirection? direction = null,
        RuleSubjectScope? subjectScope = null,
        string? subjectId = null,
        int limit = 200,
        CancellationToken ct = default)
    {
        var normTenant = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var normSite = string.IsNullOrWhiteSpace(siteId) ? null : siteId.Trim().ToLowerInvariant();
        var clampedLimit = Math.Clamp(limit, 1, 1000);

        var logs = await readStore
            .GetGateLogsAsync(normTenant, normSite, direction, subjectScope, subjectId, clampedLimit, ct)
            .ConfigureAwait(false);

        HashSet<Guid> relevantAggregateIds;
        if (normSite is not null)
        {
            relevantAggregateIds = [GateCheckAggregate.GetSiteStreamId(normTenant, normSite)];
        }
        else
        {
            var allTenantLogs = await readStore
                .GetGateLogsAsync(normTenant, limit: int.MaxValue, cancellationToken: ct)
                .ConfigureAwait(false);
            relevantAggregateIds = allTenantLogs.Select(l => l.GateAggregateId).ToHashSet();
        }

        if (relevantAggregateIds.Count == 0)
        {
            return new GateLogsResponse(
                TenantId: normTenant,
                SiteId: normSite,
                ChainIntegrityValid: true,
                TotalLogsReturned: logs.Count,
                CompromisedGateEvents: [],
                Logs: logs);
        }

        var integrity = await eventStore.VerifyIntegrityAsync(ct).ConfigureAwait(false);
        var compromisedGateEvents = integrity.CompromisedEvents
            .Where(c => relevantAggregateIds.Contains(c.AggregateId))
            .ToList();

        return new GateLogsResponse(
            TenantId: normTenant,
            SiteId: normSite,
            ChainIntegrityValid: compromisedGateEvents.Count == 0,
            TotalLogsReturned: logs.Count,
            CompromisedGateEvents: compromisedGateEvents,
            Logs: logs);
    }

    public async Task<MusterListResponse> GetMusterAsync(
        string tenantId,
        string? siteId = null,
        RuleSubjectScope? subjectScope = null,
        CancellationToken ct = default)
    {
        var normTenant = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var normSite = string.IsNullOrWhiteSpace(siteId) ? null : siteId.Trim().ToLowerInvariant();

        var entries = await readStore
            .GetMusterEntriesAsync(normTenant, normSite, subjectScope, ct)
            .ConfigureAwait(false);

        var workersOnSite = entries.Count(e => e.SubjectScope == RuleSubjectScope.Worker);
        var equipmentOnSite = entries.Count(e => e.SubjectScope == RuleSubjectScope.Equipment);

        return new MusterListResponse(
            TenantId: normTenant,
            SiteId: normSite,
            TotalOnSite: entries.Count,
            WorkersOnSite: workersOnSite,
            EquipmentOnSite: equipmentOnSite,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Entries: entries);
    }

    public async Task<GateRevocationsResponse> GetRevocationsAsync(
        string tenantId,
        CancellationToken ct = default)
    {
        var normTenant = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);

        var orgs = await readStore.GetContractorOrgsAsync(normTenant, ct).ConfigureAwait(false);
        var workers = await readStore.GetWorkersAsync(normTenant, cancellationToken: ct).ConfigureAwait(false);
        var equipment = await readStore.GetEquipmentAsync(normTenant, cancellationToken: ct).ConfigureAwait(false);

        var orgStatuses = orgs
            .GroupBy(o => o.ContractorOrgId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(o => o.UpdatedAtUtc).First().Status,
                StringComparer.OrdinalIgnoreCase);

        var allSubjects = new List<GateSubjectBadgeStatus>(workers.Count + equipment.Count);

        foreach (var w in workers)
        {
            var hasOrg = orgStatuses.TryGetValue(w.ContractorOrgId, out var orgStatus);
            var orgStatusStr = hasOrg ? orgStatus.ToString() : "Missing";
            var isInactive = w.Status != SubjectStatus.Active || !hasOrg || orgStatus != SubjectStatus.Active;

            allSubjects.Add(new GateSubjectBadgeStatus(
                SubjectScope: RuleSubjectScope.Worker,
                SubjectId: w.Id.ToString(),
                ContractorOrgId: w.ContractorOrgId,
                BadgeVersion: w.BadgeVersion,
                SubjectStatus: w.Status.ToString(),
                OrgStatus: orgStatusStr,
                IsRevokedOrInactive: isInactive,
                UpdatedAtUtc: w.UpdatedAtUtc));
        }

        foreach (var eq in equipment)
        {
            var hasOrg = orgStatuses.TryGetValue(eq.ContractorOrgId, out var orgStatus);
            var orgStatusStr = hasOrg ? orgStatus.ToString() : "Missing";
            var isInactive = eq.Status != EquipmentStatus.Operational || !hasOrg || orgStatus != SubjectStatus.Active;

            allSubjects.Add(new GateSubjectBadgeStatus(
                SubjectScope: RuleSubjectScope.Equipment,
                SubjectId: eq.Id.ToString(),
                ContractorOrgId: eq.ContractorOrgId,
                BadgeVersion: eq.BadgeVersion,
                SubjectStatus: eq.Status.ToString(),
                OrgStatus: orgStatusStr,
                IsRevokedOrInactive: isInactive,
                UpdatedAtUtc: eq.UpdatedAtUtc));
        }

        var revokedOrInactive = allSubjects.Where(s => s.IsRevokedOrInactive).ToList();

        return new GateRevocationsResponse(
            TenantId: normTenant,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            RevokedOrInactive: revokedOrInactive,
            AllSubjects: allSubjects);
    }

    private static string FallbackLabel(string? claimLabel) =>
        string.IsNullOrWhiteSpace(claimLabel) ? "Unknown" : claimLabel.Trim();
}
