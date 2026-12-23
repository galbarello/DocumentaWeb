using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Domain.GatePass;

/// <summary>
/// Orchestrates 1-tap emergency waiver escalations (up to 72h) from WhatsApp or portal while preserving
/// strict HostAdmin four-eyes sovereignty over <see cref="GrantWorkerWaiverCommand"/> and <see cref="GrantEquipmentWaiverCommand"/>.
/// </summary>
public sealed class EmergencyWaiverEscalationService(
    IEmergencyWaiverRequestStore store,
    IGatePassReadStore readStore,
    ISender commandBus,
    INotificationDispatcher notifications,
    TenantGovernanceAuditRecorder? auditRecorder = null)
{
    public const int MaxWaiverHours = 72;

    public async Task<EmergencyWaiverRequest> RequestAsync(
        string tenantId,
        string contractorOrgId,
        Guid credentialId,
        RuleSubjectScope subjectScope,
        string subjectId,
        string subjectLabel,
        string ruleCode,
        string ruleDisplayName,
        IReadOnlyList<string> preCheckMismatches,
        string? reason,
        TenantActorContext actor,
        int requestedHours = MaxWaiverHours,
        string? requestedByPhone = null,
        string? requestedLocale = null,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normOrg = SlugNormalizer.Normalize(contractorOrgId);
        TenantAuthorizationGuard.EnsureTenantAccess(actor, normTenant);

        if (requestedHours < 1 || requestedHours > MaxWaiverHours)
        {
            throw DomainError.Named(
                "invalid-waiver-duration",
                $"Emergency waiver duration must be between 1 and {MaxWaiverHours} hours.");
        }

        var existing = await store.FindPendingForCredentialAsync(normTenant, credentialId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var cleanMismatches = preCheckMismatches
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .Take(5)
            .ToList();
        var effectiveReason = !string.IsNullOrWhiteSpace(reason)
            ? reason.Trim()
            : cleanMismatches.Count > 0
                ? $"Borderline pre-check escalation: {string.Join("; ", cleanMismatches)}"
                : "Urgent gate-line 72h emergency waiver escalation.";

        var request = new EmergencyWaiverRequest(
            Id: Guid.NewGuid(),
            TenantId: normTenant,
            ContractorOrgId: normOrg,
            CredentialId: credentialId,
            SubjectScope: subjectScope,
            SubjectId: subjectId,
            SubjectLabel: string.IsNullOrWhiteSpace(subjectLabel) ? subjectId : subjectLabel.Trim(),
            RuleCode: ruleCode.Trim(),
            RuleDisplayName: string.IsNullOrWhiteSpace(ruleDisplayName) ? ruleCode.Trim() : ruleDisplayName.Trim(),
            RequestedByActorId: actor.ActorId,
            RequestedByDisplayName: actor.DisplayName,
            RequestedByPhone: string.IsNullOrWhiteSpace(requestedByPhone) ? null : requestedByPhone.Trim(),
            RequestedLocale: string.IsNullOrWhiteSpace(requestedLocale) ? null : requestedLocale.Trim(),
            RequestedHours: requestedHours,
            Reason: effectiveReason,
            PreCheckMismatches: cleanMismatches,
            Status: EmergencyWaiverRequestStatus.Pending,
            RequestedAtUtc: now);

        await store.CreateAsync(request, ct).ConfigureAwait(false);

        if (auditRecorder is not null)
        {
            await auditRecorder.RecordAsync(normTenant, new EmergencyWaiverRequestedEvent
            {
                TenantId = normTenant,
                OccurredAtUtc = now,
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                RequestId = request.Id,
                CredentialId = request.CredentialId,
                ContractorOrgId = request.ContractorOrgId,
                SubjectScope = request.SubjectScope,
                SubjectId = request.SubjectId,
                RuleCode = request.RuleCode,
                RequestedHours = request.RequestedHours,
                Reason = request.Reason,
                RequestedByPhone = request.RequestedByPhone
            }, ct).ConfigureAwait(false);
        }

        var metadata = new Dictionary<string, string>
        {
            ["waiverRequestId"] = request.Id.ToString(),
            ["credentialId"] = request.CredentialId.ToString(),
            ["ruleCode"] = request.RuleCode,
            ["subjectScope"] = request.SubjectScope.ToString(),
            ["requestedHours"] = request.RequestedHours.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(request.RequestedByPhone))
        {
            metadata["whatsappPhone"] = request.RequestedByPhone;
        }

        await notifications.DispatchAsync(new NotificationPayload(
            NotificationId: Guid.NewGuid(),
            TenantId: normTenant,
            EventType: NotificationEventType.EmergencyWaiverRequested,
            Title: $"72h Emergency Waiver Requested ({request.RuleCode})",
            Message: $"{request.RequestedByDisplayName} requested a {request.RequestedHours}h waiver for {request.SubjectLabel} ({request.RuleDisplayName}): {request.Reason}",
            SubjectId: request.SubjectId,
            ContractorOrgId: request.ContractorOrgId,
            Metadata: metadata,
            OccurredAtUtc: now), ct).ConfigureAwait(false);

        return request;
    }

    public async Task<EmergencyWaiverRequest> ApproveAsync(
        string tenantId,
        Guid requestId,
        TenantActorContext actor,
        int? durationHours = null,
        string? justification = null,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normTenant = SlugNormalizer.Normalize(tenantId);
        EnsureCanResolve(actor, normTenant);

        var current = await store.GetByIdAsync(normTenant, requestId, ct).ConfigureAwait(false)
            ?? throw DomainError.Named("waiver-request-not-found", $"Emergency waiver request '{requestId}' was not found.");
        if (current.Status != EmergencyWaiverRequestStatus.Pending)
        {
            throw DomainError.Named("waiver-request-already-resolved", "Emergency waiver request has already been resolved.");
        }

        var hours = durationHours ?? current.RequestedHours;
        if (hours < 1 || hours > MaxWaiverHours)
        {
            throw DomainError.Named(
                "invalid-waiver-duration",
                $"Emergency waiver duration must be between 1 and {MaxWaiverHours} hours.");
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var expiresAtUtc = now.AddHours(hours);
        var auditJustification = string.IsNullOrWhiteSpace(justification)
            ? $"Approved {hours}h emergency escalation (req {current.Id.ToString("N")[..8]}): {current.Reason}"
            : justification.Trim();

        await ApplyWaiverCommandsAsync(current, expiresAtUtc, auditJustification, actor, ct).ConfigureAwait(false);

        var updated = current with
        {
            Status = EmergencyWaiverRequestStatus.Approved,
            ResolvedAtUtc = now,
            ResolvedByActorId = actor.ActorId,
            ResolvedByDisplayName = actor.DisplayName,
            ResolutionNote = auditJustification,
            WaiverExpiresAtUtc = expiresAtUtc
        };
        await store.UpdateAsync(updated, ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(updated.RequestedByPhone))
        {
            await notifications.DispatchAsync(new NotificationPayload(
                NotificationId: Guid.NewGuid(),
                TenantId: normTenant,
                EventType: NotificationEventType.EmergencyWaiverGranted,
                Title: $"Emergency Waiver Approved ({updated.RuleCode})",
                Message: $"72h emergency waiver approved for {updated.SubjectLabel} ({updated.RuleDisplayName}) until {expiresAtUtc:yyyy-MM-dd HH:mm} UTC.",
                SubjectId: updated.SubjectId,
                ContractorOrgId: updated.ContractorOrgId,
                Metadata: BuildResolutionMetadata(updated, expiresAtUtc),
                OccurredAtUtc: now), ct).ConfigureAwait(false);
        }

        return updated;
    }

    public async Task<EmergencyWaiverRequest> DenyAsync(
        string tenantId,
        Guid requestId,
        string reason,
        TenantActorContext actor,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normTenant = SlugNormalizer.Normalize(tenantId);
        EnsureCanResolve(actor, normTenant);

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw DomainError.Named("waiver-denial-reason-required", "A denial reason is required.");
        }

        var current = await store.GetByIdAsync(normTenant, requestId, ct).ConfigureAwait(false)
            ?? throw DomainError.Named("waiver-request-not-found", $"Emergency waiver request '{requestId}' was not found.");
        if (current.Status != EmergencyWaiverRequestStatus.Pending)
        {
            throw DomainError.Named("waiver-request-already-resolved", "Emergency waiver request has already been resolved.");
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var updated = current with
        {
            Status = EmergencyWaiverRequestStatus.Denied,
            ResolvedAtUtc = now,
            ResolvedByActorId = actor.ActorId,
            ResolvedByDisplayName = actor.DisplayName,
            ResolutionNote = reason.Trim()
        };
        await store.UpdateAsync(updated, ct).ConfigureAwait(false);

        if (auditRecorder is not null)
        {
            await auditRecorder.RecordAsync(normTenant, new EmergencyWaiverDeniedEvent
            {
                TenantId = normTenant,
                OccurredAtUtc = now,
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                RequestId = updated.Id,
                CredentialId = updated.CredentialId,
                ContractorOrgId = updated.ContractorOrgId,
                SubjectId = updated.SubjectId,
                RuleCode = updated.RuleCode,
                Reason = updated.ResolutionNote ?? reason.Trim()
            }, ct).ConfigureAwait(false);
        }

        await notifications.DispatchAsync(new NotificationPayload(
            NotificationId: Guid.NewGuid(),
            TenantId: normTenant,
            EventType: NotificationEventType.EmergencyWaiverDenied,
            Title: $"Emergency Waiver Denied ({updated.RuleCode})",
            Message: $"Emergency waiver denied for {updated.SubjectLabel} ({updated.RuleDisplayName}): {updated.ResolutionNote}",
            SubjectId: updated.SubjectId,
            ContractorOrgId: updated.ContractorOrgId,
            Metadata: BuildResolutionMetadata(updated, null),
            OccurredAtUtc: now), ct).ConfigureAwait(false);

        return updated;
    }

    private async Task ApplyWaiverCommandsAsync(
        EmergencyWaiverRequest req,
        DateTimeOffset expiresAtUtc,
        string justification,
        TenantActorContext actor,
        CancellationToken ct)
    {
        if (req.SubjectScope == RuleSubjectScope.Worker)
        {
            if (!Guid.TryParse(req.SubjectId, out var workerId))
            {
                throw DomainError.Named("invalid-waiver-subject", $"Invalid worker subject id '{req.SubjectId}'.");
            }

            var worker = await readStore.GetWorkerByIdAsync(req.TenantId, workerId, ct).ConfigureAwait(false)
                ?? throw DomainError.Named("waiver-subject-not-found", $"Worker '{workerId}' was not found.");
            await commandBus.SendAsync(new GrantWorkerWaiverCommand(
                workerId, req.TenantId, worker.Version, req.RuleCode, expiresAtUtc, justification, actor), ct).ConfigureAwait(false);
            return;
        }

        if (req.SubjectScope == RuleSubjectScope.Equipment)
        {
            if (!Guid.TryParse(req.SubjectId, out var equipmentId))
            {
                throw DomainError.Named("invalid-waiver-subject", $"Invalid equipment subject id '{req.SubjectId}'.");
            }

            var equipment = await readStore.GetEquipmentByIdAsync(req.TenantId, equipmentId, ct).ConfigureAwait(false)
                ?? throw DomainError.Named("waiver-subject-not-found", $"Equipment '{equipmentId}' was not found.");
            await commandBus.SendAsync(new GrantEquipmentWaiverCommand(
                equipmentId, req.TenantId, equipment.Version, req.RuleCode, expiresAtUtc, justification, actor), ct).ConfigureAwait(false);
            return;
        }

        // ContractorOrg scope: apply temporary waiver to active workers under the contractor org so gate clearance unblocks.
        var workers = await readStore.GetWorkersAsync(req.TenantId, req.ContractorOrgId, ct).ConfigureAwait(false);
        foreach (var worker in workers.Where(w => w.Status == SubjectStatus.Active))
        {
            await commandBus.SendAsync(new GrantWorkerWaiverCommand(
                worker.Id, req.TenantId, worker.Version, req.RuleCode, expiresAtUtc, justification, actor), ct).ConfigureAwait(false);
        }
    }

    private static void EnsureCanResolve(TenantActorContext actor, string normTenant)
    {
        TenantAuthorizationGuard.EnsureTenantAccess(actor, normTenant);
        if (!actor.CanManageHostTenant(normTenant))
        {
            throw DomainError.Named(
                "forbidden-waiver-role",
                "Only HostAdmin or PlatformAdmin actors may approve or deny emergency waiver requests.");
        }
    }

    private static Dictionary<string, string> BuildResolutionMetadata(
        EmergencyWaiverRequest req,
        DateTimeOffset? expiresAtUtc)
    {
        var meta = new Dictionary<string, string>
        {
            ["waiverRequestId"] = req.Id.ToString(),
            ["credentialId"] = req.CredentialId.ToString(),
            ["ruleCode"] = req.RuleCode,
            ["status"] = req.Status.ToString()
        };
        if (!string.IsNullOrWhiteSpace(req.RequestedByPhone))
        {
            meta["whatsappPhone"] = req.RequestedByPhone;
        }

        if (!string.IsNullOrWhiteSpace(req.RequestedLocale))
        {
            meta["locale"] = req.RequestedLocale;
        }

        if (expiresAtUtc is not null)
        {
            meta["waiverExpiresAtUtc"] = expiresAtUtc.Value.ToString("O");
        }

        return meta;
    }
}
