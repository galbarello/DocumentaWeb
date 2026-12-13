using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Observability;

namespace Documenta.Domain.GatePass;

public sealed class GatePassCommandHandlers(
    IRepository<ComplianceProfileAggregate> profileRepo,
    IRepository<ContractorOrgAggregate> orgRepo,
    IRepository<ContractorWorkerAggregate> workerRepo,
    IRepository<EquipmentAssetAggregate> equipmentRepo,
    IRepository<ComplianceCredentialAggregate> credentialRepo,
    INotificationDispatcher? notifications = null)
{
    private readonly INotificationDispatcher _notifications = notifications ?? NullNotificationDispatcher.Instance;
    public void RegisterOn(IBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);

        bus.RegisterHandler<CreateComplianceProfileCommand>(HandleAsync);
        bus.RegisterHandler<AddComplianceRuleCommand>(HandleAsync);
        bus.RegisterHandler<RemoveComplianceRuleCommand>(HandleAsync);
        bus.RegisterHandler<RegisterContractorOrgCommand>(HandleAsync);
        bus.RegisterHandler<RegisterSoloContractorCommand>(HandleAsync);
        bus.RegisterHandler<ChangeContractorOrgStatusCommand>(HandleAsync);
        bus.RegisterHandler<RegisterWorkerCommand>(HandleAsync);
        bus.RegisterHandler<ChangeWorkerStatusCommand>(HandleAsync);
        bus.RegisterHandler<GrantWorkerWaiverCommand>(HandleAsync);
        bus.RegisterHandler<AcknowledgeWorkerPolicyCommand>(HandleAsync);
        bus.RegisterHandler<RegisterEquipmentCommand>(HandleAsync);
        bus.RegisterHandler<ChangeEquipmentStatusCommand>(HandleAsync);
        bus.RegisterHandler<GrantEquipmentWaiverCommand>(HandleAsync);
        bus.RegisterHandler<RecordEquipmentPreUseCheckCommand>(HandleAsync);
        bus.RegisterHandler<SubmitCredentialCommand>(HandleAsync);
        bus.RegisterHandler<ApproveCredentialCommand>(HandleAsync);
        bus.RegisterHandler<RejectCredentialCommand>(HandleAsync);
        bus.RegisterHandler<RevokeCredentialCommand>(HandleAsync);
    }

    public async Task HandleAsync(CreateComplianceProfileCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(cmd.Actor, cmd.TenantId);
        var agg = ComplianceProfileAggregate.Create(cmd.ProfileId, cmd.TenantId, cmd.Code, cmd.Name, cmd.Description, cmd.Actor);
        await profileRepo.SaveAsync(agg, expectedVersion: -1, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(AddComplianceRuleCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(cmd.Actor, cmd.TenantId);
        var agg = await profileRepo.GetByIdAsync(cmd.ProfileId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.AddRule(
            cmd.RuleCode,
            cmd.DisplayName,
            cmd.AppliesTo,
            cmd.RequiresExpiryDate,
            cmd.WarningDaysBeforeExpiry,
            cmd.Mandatory,
            cmd.Actor,
            periodicity: cmd.Periodicity,
            dueDayOfMonth: cmd.DueDayOfMonth,
            graceDays: cmd.GraceDays);
        await profileRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(RemoveComplianceRuleCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(cmd.Actor, cmd.TenantId);
        var agg = await profileRepo.GetByIdAsync(cmd.ProfileId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.RemoveRule(cmd.RuleCode, cmd.Actor);
        await profileRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(RegisterContractorOrgCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(cmd.Actor, cmd.TenantId);
        var agg = ContractorOrgAggregate.Register(
            cmd.ContractorOrgAggregateId,
            cmd.TenantId,
            cmd.ContractorOrgId,
            cmd.Name,
            cmd.TaxId,
            cmd.IsIndependent,
            cmd.AllowedSiteIds,
            cmd.ContractStartUtc,
            cmd.ContractEndUtc,
            cmd.Actor);
        await orgRepo.SaveAsync(agg, expectedVersion: -1, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(RegisterSoloContractorCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(cmd.Actor, cmd.TenantId);
        var org = ContractorOrgAggregate.Register(
            cmd.ContractorOrgAggregateId,
            cmd.TenantId,
            cmd.ContractorOrgId,
            cmd.FullName,
            cmd.TaxId,
            isIndependent: true,
            cmd.AllowedSiteIds,
            cmd.ContractStartUtc,
            cmd.ContractEndUtc,
            cmd.Actor);
        await orgRepo.SaveAsync(org, expectedVersion: -1, ct).ConfigureAwait(false);

        var worker = ContractorWorkerAggregate.Register(
            cmd.WorkerId,
            cmd.TenantId,
            cmd.ContractorOrgId,
            cmd.FullName,
            cmd.DocumentNumber,
            cmd.AssignedProfileCodes,
            cmd.PhotoStorageKey,
            cmd.Actor);
        await workerRepo.SaveAsync(worker, expectedVersion: -1, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(ChangeContractorOrgStatusCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(cmd.Actor, cmd.TenantId);
        var agg = await orgRepo.GetByIdAsync(cmd.ContractorOrgAggregateId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.ChangeStatus(cmd.Status, cmd.Reason, cmd.Actor);
        await orgRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(RegisterWorkerCommand cmd, CancellationToken ct = default)
    {
        EnsureHostAdminOrContractorAdmin(cmd.Actor, cmd.TenantId, cmd.ContractorOrgId);
        var agg = ContractorWorkerAggregate.Register(
            cmd.WorkerId,
            cmd.TenantId,
            cmd.ContractorOrgId,
            cmd.FullName,
            cmd.DocumentNumber,
            cmd.AssignedProfileCodes,
            cmd.PhotoStorageKey,
            cmd.Actor);
        await workerRepo.SaveAsync(agg, expectedVersion: -1, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(ChangeWorkerStatusCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureComplianceReviewer(cmd.Actor, cmd.TenantId);
        var agg = await workerRepo.GetByIdAsync(cmd.WorkerId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.ChangeStatus(cmd.Status, cmd.Reason, cmd.Actor);
        await workerRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(GrantWorkerWaiverCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(cmd.Actor, cmd.TenantId);
        var agg = await workerRepo.GetByIdAsync(cmd.WorkerId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.GrantTemporaryWaiver(cmd.RuleCode, cmd.ExpiresAtUtc, cmd.Justification, cmd.Actor);
        await workerRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
        await _notifications.DispatchAsync(new NotificationPayload(
            Guid.NewGuid(), cmd.TenantId, NotificationEventType.EmergencyWaiverGranted,
            $"Emergency Waiver Granted ({cmd.RuleCode})",
            $"HostAdmin {cmd.Actor.DisplayName} granted a temporary waiver for worker {cmd.WorkerId} until {cmd.ExpiresAtUtc:u}: {cmd.Justification}",
            cmd.WorkerId.ToString(), agg.ContractorOrgId, null, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(AcknowledgeWorkerPolicyCommand cmd, CancellationToken ct = default)
    {
        var agg = await workerRepo.GetByIdAsync(cmd.WorkerId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        EnsureCanSubmitEvidence(cmd.Actor, cmd.TenantId, agg.ContractorOrgId, RuleSubjectScope.Worker);
        agg.AcknowledgePolicy(cmd.PolicyDocumentId, cmd.PolicyVersion, cmd.PolicyTitle, cmd.Actor);
        await workerRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(RegisterEquipmentCommand cmd, CancellationToken ct = default)
    {
        EnsureHostAdminOrContractorAdmin(cmd.Actor, cmd.TenantId, cmd.ContractorOrgId);
        var agg = EquipmentAssetAggregate.Register(
            cmd.EquipmentId,
            cmd.TenantId,
            cmd.ContractorOrgId,
            cmd.AssetCategory,
            cmd.SerialNumber,
            cmd.Label,
            cmd.AssignedProfileCodes,
            cmd.Actor);
        await equipmentRepo.SaveAsync(agg, expectedVersion: -1, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(ChangeEquipmentStatusCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureComplianceReviewer(cmd.Actor, cmd.TenantId);
        var agg = await equipmentRepo.GetByIdAsync(cmd.EquipmentId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.ChangeStatus(cmd.Status, cmd.Reason, cmd.Actor);
        await equipmentRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(GrantEquipmentWaiverCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(cmd.Actor, cmd.TenantId);
        var agg = await equipmentRepo.GetByIdAsync(cmd.EquipmentId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.GrantTemporaryWaiver(cmd.RuleCode, cmd.ExpiresAtUtc, cmd.Justification, cmd.Actor);
        await equipmentRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(RecordEquipmentPreUseCheckCommand cmd, CancellationToken ct = default)
    {
        var agg = await equipmentRepo.GetByIdAsync(cmd.EquipmentId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        EnsureCanInspectEquipment(cmd.Actor, cmd.TenantId, agg.ContractorOrgId);
        var previousStatus = agg.Status;
        agg.RecordPreUseCheck(cmd.CheckId, cmd.Items, cmd.Actor);
        await equipmentRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);

        if (agg.Status == EquipmentStatus.MaintenanceHold && previousStatus != EquipmentStatus.MaintenanceHold)
        {
            var failedCritical = string.Join(", ", cmd.Items.Where(i => i.IsCritical && !i.Passed).Select(i => i.Label));
            await _notifications.DispatchAsync(new NotificationPayload(
                Guid.NewGuid(),
                cmd.TenantId,
                NotificationEventType.GateAccessDenied,
                $"Equipment MaintenanceHold Triggered ({agg.Label})",
                $"Critical pre-use safety failure on {agg.Label} ({agg.SerialNumber}) reported by {cmd.Actor.DisplayName}: {failedCritical}. Active QR badge invalidated (v{agg.BadgeVersion}).",
                agg.Id.ToString(),
                agg.ContractorOrgId,
                null,
                DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
        }
    }

    public async Task HandleAsync(SubmitCredentialCommand cmd, CancellationToken ct = default)
    {
        EnsureCanSubmitEvidence(cmd.Actor, cmd.TenantId, cmd.ContractorOrgId, cmd.SubjectScope);
        var agg = ComplianceCredentialAggregate.Submit(
            cmd.CredentialId,
            cmd.TenantId,
            cmd.ContractorOrgId,
            cmd.SubjectScope,
            cmd.SubjectId,
            cmd.RuleCode,
            cmd.StorageKey,
            cmd.Sha256Hex,
            cmd.FileName,
            cmd.ContentType,
            cmd.PolicyNumber,
            cmd.IssuedAtUtc,
            cmd.ExpiresAtUtc,
            cmd.Actor,
            billingPeriod: cmd.BillingPeriod);
        await credentialRepo.SaveAsync(agg, expectedVersion: -1, ct).ConfigureAwait(false);
        DocumentaTelemetry.CredentialTransitions.Add(
            1,
            new KeyValuePair<string, object?>("tenant_id", cmd.TenantId),
            new KeyValuePair<string, object?>("action", "submitted"));
    }

    public async Task HandleAsync(ApproveCredentialCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureComplianceReviewer(cmd.Actor, cmd.TenantId);
        var agg = await credentialRepo.GetByIdAsync(cmd.CredentialId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.Approve(cmd.VerifiedExpiresAtUtc, cmd.Notes, cmd.Actor);
        await credentialRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
        DocumentaTelemetry.CredentialTransitions.Add(
            1,
            new KeyValuePair<string, object?>("tenant_id", cmd.TenantId),
            new KeyValuePair<string, object?>("action", "approved"));
        await _notifications.DispatchAsync(new NotificationPayload(
            Guid.NewGuid(), cmd.TenantId, NotificationEventType.CredentialApproved,
            $"Credential Approved ({agg.RuleCode})",
            $"Credential {cmd.CredentialId} ({agg.RuleCode}) was approved by {cmd.Actor.DisplayName}.",
            agg.SubjectId, agg.ContractorOrgId, null, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(RejectCredentialCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureComplianceReviewer(cmd.Actor, cmd.TenantId);
        var agg = await credentialRepo.GetByIdAsync(cmd.CredentialId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.Reject(cmd.Reason, cmd.Actor);
        await credentialRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
        DocumentaTelemetry.CredentialTransitions.Add(
            1,
            new KeyValuePair<string, object?>("tenant_id", cmd.TenantId),
            new KeyValuePair<string, object?>("action", "rejected"));
        await _notifications.DispatchAsync(new NotificationPayload(
            Guid.NewGuid(), cmd.TenantId, NotificationEventType.CredentialRejected,
            $"Credential Rejected ({agg.RuleCode})",
            $"Credential {cmd.CredentialId} ({agg.RuleCode}) was rejected by {cmd.Actor.DisplayName}: {cmd.Reason}",
            agg.SubjectId, agg.ContractorOrgId, null, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(RevokeCredentialCommand cmd, CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureComplianceReviewer(cmd.Actor, cmd.TenantId);
        var agg = await credentialRepo.GetByIdAsync(cmd.CredentialId, ct).ConfigureAwait(false);
        EnsureAggregateTenant(agg.TenantId, cmd.TenantId);
        agg.Revoke(cmd.Reason, cmd.Actor);
        await credentialRepo.SaveAsync(agg, cmd.ExpectedVersion, ct).ConfigureAwait(false);
        DocumentaTelemetry.CredentialTransitions.Add(
            1,
            new KeyValuePair<string, object?>("tenant_id", cmd.TenantId),
            new KeyValuePair<string, object?>("action", "revoked"));
        await _notifications.DispatchAsync(new NotificationPayload(
            Guid.NewGuid(), cmd.TenantId, NotificationEventType.CredentialRevoked,
            $"Credential Revoked ({agg.RuleCode})",
            $"Credential {cmd.CredentialId} ({agg.RuleCode}) was revoked by {cmd.Actor.DisplayName}: {cmd.Reason}",
            agg.SubjectId, agg.ContractorOrgId, null, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    }

    private static void EnsureAggregateTenant(string aggregateTenantId, string requestedTenantId)
    {
        if (!string.Equals(aggregateTenantId, requestedTenantId, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Resource does not belong to tenant '{0}'.",
                requestedTenantId);
        }
    }

    private static void EnsureHostAdminOrContractorAdmin(TenantActorContext actor, string tenantId, string contractorOrgId)
    {
        if (actor.CanManageHostTenant(tenantId) || actor.CanManageContractorOrg(tenantId, contractorOrgId))
        {
            return;
        }

        throw DomainError.Named(
            "tenant-forbidden",
            "Actor '{0}' is not authorized to manage resources for contractor org '{1}' in tenant '{2}'.",
            actor.ActorId,
            contractorOrgId,
            tenantId);
    }

    private static void EnsureCanSubmitEvidence(
        TenantActorContext actor,
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope scope)
    {
        if (actor.CanManageHostTenant(tenantId) || actor.CanManageContractorOrg(tenantId, contractorOrgId))
        {
            return;
        }

        if (scope == RuleSubjectScope.Worker
            && actor.HasRole(GatePassRole.ContractorWorker)
            && string.Equals(actor.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase)
            && actor.CanAccessTenant(tenantId))
        {
            return;
        }

        throw DomainError.Named(
            "tenant-forbidden",
            "Actor '{0}' is not authorized to submit {1} compliance credentials for contractor org '{2}' in tenant '{3}'.",
            actor.ActorId,
            scope,
            contractorOrgId,
            tenantId);
    }

    private static void EnsureCanInspectEquipment(TenantActorContext actor, string tenantId, string contractorOrgId)
    {
        if (actor.CanManageHostTenant(tenantId)
            || actor.CanReviewCompliance(tenantId)
            || actor.CanScanAtGate(tenantId)
            || actor.CanManageContractorOrg(tenantId, contractorOrgId))
        {
            return;
        }

        if (actor.HasRole(GatePassRole.ContractorWorker)
            && string.Equals(actor.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase)
            && actor.CanAccessTenant(tenantId))
        {
            return;
        }

        throw DomainError.Named(
            "tenant-forbidden",
            "Actor '{0}' is not authorized to record pre-use equipment inspections for contractor org '{1}' in tenant '{2}'.",
            actor.ActorId,
            contractorOrgId,
            tenantId);
    }
}
