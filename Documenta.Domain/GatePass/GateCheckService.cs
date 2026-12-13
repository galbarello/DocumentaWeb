using Documenta.Infrastructure.Normalization;
using System.Diagnostics;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Observability;
using Documenta.Infrastructure.Storage;

namespace Documenta.Domain.GatePass;

public sealed partial class GateCheckService(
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
        ValidateGateScanRequest(request);

        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normSite = SlugNormalizer.Normalize(request.SiteId);
        var gateAggregateId = GateCheckAggregate.GetGateStreamId(normTenant, normSite, request.GateId);
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        if (request.ScanId is { } suppliedScanId)
        {
            var existing = await readStore.GetGateLogByScanIdAsync(normTenant, suppliedScanId, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                activity?.SetTag("outcome", existing.Outcome);
                activity?.SetTag("scan.duplicate", true);
                return MapDuplicateScanResponse(existing);
            }
        }

        var scanId = request.ScanId ?? Guid.NewGuid();
        var verification = await tokenService
            .VerifyTokenAsync(normTenant, request.Token, now, validateExpiry: true, ct)
            .ConfigureAwait(false);

        if (!verification.IsValid)
        {
            return await HandleInvalidQrScanAsync(
                normTenant, normSite, gateAggregateId, scanId, request, verification, now, actor, sw, activity, ct).ConfigureAwait(false);
        }

        return await HandleVerifiedQrScanAsync(
            normTenant, normSite, gateAggregateId, scanId, request, verification, now, actor, sw, activity, ct).ConfigureAwait(false);
    }

    private static void ValidateGateScanRequest(GateScanRequest request)
    {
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
    }

    private static GateScanResponse MapDuplicateScanResponse(GateLogEntryView existing) =>
        new(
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

    private async Task<GateScanResponse> HandleInvalidQrScanAsync(
        string normTenant,
        string normSite,
        Guid gateAggregateId,
        Guid scanId,
        GateScanRequest request,
        GateQrVerificationResult verification,
        DateTimeOffset now,
        TenantActorContext actor,
        Stopwatch sw,
        Activity? activity,
        CancellationToken ct)
    {
        var signatureValid = verification.Claims is not null
            && verification.SubjectGuid is not null
            && verification.SubjectScope is not null;

        var (subjectId, subjectLabel, contractorOrgId, photoStorageKey, badgeVersion) =
            await ResolveFailedTokenSubjectAsync(normTenant, verification, ct).ConfigureAwait(false);

        var deficiency = new ClearanceDeficiency(
            verification.ErrorCode ?? "INVALID-QR",
            "Signed QR Verification",
            verification.SubjectScope ?? RuleSubjectScope.Worker,
            verification.ErrorMessage ?? "QR token verification failed.");

        IReadOnlyList<ClearanceDeficiency> deficiencies = [deficiency];
        await sender.SendAsync(new RecordGateCheckCommand(
            gateAggregateId, scanId, normTenant, normSite, request.GateId.Trim(), request.Direction,
            verification.SubjectScope, subjectId, subjectLabel, contractorOrgId, photoStorageKey, badgeVersion,
            signatureValid, "DENIED", isOfflineSync: false, offlineOutcome: null, hasDiscrepancy: false,
            discrepancyReasons: [], deficiencies, warnings: [], validUntilUtc: null, checkedAtUtc: now, syncedAtUtc: null, actor), ct)
            .ConfigureAwait(false);

        RecordOnlineScanMetrics(normTenant, normSite, request.Direction, "DENIED", sw, activity, deficiency.RuleCode);

        return new GateScanResponse(
            scanId, gateAggregateId, "DENIED", false, request.Direction, normTenant, normSite, request.GateId.Trim(),
            verification.SubjectScope, subjectId, subjectLabel, contractorOrgId, photoStorageKey, badgeVersion,
            null, false, deficiencies, [], now, false);
    }

    private async Task<(string SubjectId, string SubjectLabel, string OrgId, string? PhotoKey, int BadgeVersion)> ResolveFailedTokenSubjectAsync(
        string normTenant,
        GateQrVerificationResult verification,
        CancellationToken ct)
    {
        if (verification.SubjectGuid is not { } subGuid || verification.SubjectScope is not { } subScope)
        {
            return (string.Empty, "Unknown", string.Empty, null, 0);
        }

        if (subScope == RuleSubjectScope.Worker)
        {
            var worker = await readStore.GetWorkerByIdAsync(normTenant, subGuid, ct).ConfigureAwait(false);
            return (subGuid.ToString(),
                worker?.FullName ?? FallbackLabel(verification.Claims?.Lbl),
                worker?.ContractorOrgId ?? verification.Claims?.Org ?? string.Empty,
                worker?.PhotoStorageKey,
                worker?.BadgeVersion ?? verification.Claims?.Ver ?? 0);
        }

        var eq = await readStore.GetEquipmentByIdAsync(normTenant, subGuid, ct).ConfigureAwait(false);
        return (subGuid.ToString(),
            eq?.Label ?? FallbackLabel(verification.Claims?.Lbl),
            eq?.ContractorOrgId ?? verification.Claims?.Org ?? string.Empty,
            null,
            eq?.BadgeVersion ?? verification.Claims?.Ver ?? 0);
    }

    private async Task<GateScanResponse> HandleVerifiedQrScanAsync(
        string normTenant,
        string normSite,
        Guid gateAggregateId,
        Guid scanId,
        GateScanRequest request,
        GateQrVerificationResult verification,
        DateTimeOffset now,
        TenantActorContext actor,
        Stopwatch sw,
        Activity? activity,
        CancellationToken ct)
    {
        var claims = verification.Claims!;
        var verifiedScope = verification.SubjectScope!.Value;
        var verifiedGuid = verification.SubjectGuid!.Value;

        var (decision, workerPhotoKey) = await EvaluateSubjectClearanceAsync(normTenant, normSite, verifiedScope, verifiedGuid, now, ct).ConfigureAwait(false);

        var evalDeficiencies = decision.Deficiencies.ToList();
        var isGranted = decision.IsGranted;
        if (claims.Ver != decision.BadgeVersion)
        {
            evalDeficiencies.Add(new ClearanceDeficiency(
                "BADGE-REVOKED", "Badge Version", verifiedScope,
                $"QR badge version v{claims.Ver} has been superseded by v{decision.BadgeVersion}."));
            isGranted = false;
        }

        var outcome = isGranted ? "GRANTED" : "DENIED";
        var validUntil = isGranted ? decision.ValidUntilUtc : null;
        var usedWaiver = isGranted && decision.UsedTemporaryWaiver;
        var resolvedLabel = string.IsNullOrWhiteSpace(decision.SubjectLabel) ? FallbackLabel(claims.Lbl) : decision.SubjectLabel;
        var resolvedOrg = string.IsNullOrWhiteSpace(decision.ContractorOrgId) ? claims.Org : decision.ContractorOrgId;

        await sender.SendAsync(new RecordGateCheckCommand(
            gateAggregateId, scanId, normTenant, normSite, request.GateId.Trim(), request.Direction,
            verifiedScope, verifiedGuid.ToString(), resolvedLabel, resolvedOrg, workerPhotoKey, claims.Ver,
            signatureValid: true, outcome, isOfflineSync: false, offlineOutcome: null, hasDiscrepancy: false,
            discrepancyReasons: [], evalDeficiencies, decision.Warnings, validUntil, checkedAtUtc: now, syncedAtUtc: null, actor), ct)
            .ConfigureAwait(false);

        RecordOnlineScanMetrics(normTenant, normSite, request.Direction, outcome, sw, activity, errorCode: null);

        if (!isGranted)
        {
            await _notifications.DispatchAsync(new NotificationPayload(
                Guid.NewGuid(), normTenant, NotificationEventType.GateAccessDenied,
                $"Gate Access Denied ({normSite}/{request.GateId})",
                $"{resolvedLabel} was denied {request.Direction} at {normSite}/{request.GateId}: {string.Join("; ", evalDeficiencies.Select(d => d.Reason))}",
                verifiedGuid.ToString(), resolvedOrg,
                new Dictionary<string, string> { ["siteId"] = normSite, ["gateId"] = request.GateId.Trim() }, now), ct)
                .ConfigureAwait(false);
        }

        return new GateScanResponse(
            scanId, gateAggregateId, outcome, isGranted, request.Direction, normTenant, normSite, request.GateId.Trim(),
            verifiedScope, verifiedGuid.ToString(), resolvedLabel, resolvedOrg, workerPhotoKey, claims.Ver,
            validUntil, usedWaiver, evalDeficiencies, decision.Warnings, now, false);
    }

    private async Task<(ClearanceDecision Decision, string? PhotoStorageKey)> EvaluateSubjectClearanceAsync(
        string normTenant,
        string normSite,
        RuleSubjectScope scope,
        Guid subjectGuid,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (scope == RuleSubjectScope.Worker)
        {
            var worker = await readStore.GetWorkerByIdAsync(normTenant, subjectGuid, ct).ConfigureAwait(false);
            if (worker is null)
            {
                var notFoundDecision = await clearanceEvaluator.EvaluateWorkerAsync(normTenant, subjectGuid, normSite, now, ct).ConfigureAwait(false);
                return (notFoundDecision, null);
            }

            var decision = await clearanceEvaluator.EvaluateWorkerAsync(worker, normSite, now, ct).ConfigureAwait(false);
            return (decision, worker.PhotoStorageKey);
        }

        var eqDecision = await clearanceEvaluator.EvaluateEquipmentAsync(normTenant, subjectGuid, normSite, now, ct).ConfigureAwait(false);
        return (eqDecision, null);
    }

    private static void RecordOnlineScanMetrics(
        string normTenant,
        string normSite,
        GateDirection direction,
        string outcome,
        Stopwatch sw,
        Activity? activity,
        string? errorCode)
    {
        sw.Stop();
        activity?.SetTag("outcome", outcome);
        if (errorCode is not null)
        {
            activity?.SetTag("error.code", errorCode);
            DocumentaTelemetry.SecurityDenied.Add(
                1,
                new KeyValuePair<string, object?>("tenant_id", normTenant),
                new KeyValuePair<string, object?>("code", errorCode));
        }

        DocumentaTelemetry.GateScans.Add(
            1,
            new KeyValuePair<string, object?>("tenant_id", normTenant),
            new KeyValuePair<string, object?>("site_id", normSite),
            new KeyValuePair<string, object?>("direction", direction.ToString()),
            new KeyValuePair<string, object?>("outcome", outcome),
            new KeyValuePair<string, object?>("mode", "online"));
        DocumentaTelemetry.GateScanDurationMs.Record(
            sw.Elapsed.TotalMilliseconds,
            new KeyValuePair<string, object?>("tenant_id", normTenant),
            new KeyValuePair<string, object?>("mode", "online"),
            new KeyValuePair<string, object?>("outcome", outcome));
    }

    public Task<OfflineScanSyncResponse> SyncOfflineScansAsync(
        string tenantId,
        OfflineScanSyncRequest request,
        TenantActorContext actor,
        CancellationToken ct = default) =>
        SyncOfflineScansAsync(tenantId, request, actor, nowUtc: null, ct);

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
        var normSite = string.IsNullOrWhiteSpace(siteId) ? null : SlugNormalizer.Normalize(siteId);
        var clampedLimit = Math.Clamp(limit, 1, 1000);

        var logs = await readStore
            .GetGateLogsAsync(normTenant, normSite, direction, subjectScope, subjectId, clampedLimit, ct)
            .ConfigureAwait(false);

        var relevantAggregateIds = logs.Select(l => l.GateAggregateId).ToHashSet();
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

        var integrity = await eventStore
            .VerifyAggregatesIntegrityAsync(relevantAggregateIds, allowLegacyUnhashed: false, ct)
            .ConfigureAwait(false);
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
        var normSite = string.IsNullOrWhiteSpace(siteId) ? null : SlugNormalizer.Normalize(siteId);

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

        var orgsTask = readStore.GetContractorOrgsAsync(normTenant, ct);
        var workersTask = readStore.GetWorkersAsync(normTenant, cancellationToken: ct);
        var equipmentTask = readStore.GetEquipmentAsync(normTenant, cancellationToken: ct);
        await Task.WhenAll(orgsTask, workersTask, equipmentTask).ConfigureAwait(false);

        var orgs = await orgsTask.ConfigureAwait(false);
        var workers = await workersTask.ConfigureAwait(false);
        var equipment = await equipmentTask.ConfigureAwait(false);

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
