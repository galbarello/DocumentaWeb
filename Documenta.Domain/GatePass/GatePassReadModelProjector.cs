using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Storage;

namespace Documenta.Domain.GatePass;

public sealed class GatePassReadModelProjector(
    IGatePassReadStore readStore,
    IProjectionEpochStore? epochStore = null)
{
    public void RegisterOn(IBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);

        bus.RegisterHandler<ComplianceProfileCreatedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<ComplianceRuleAddedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<ComplianceRuleRemovedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<ContractorOrgRegisteredEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<ContractorOrgStatusChangedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<WorkerRegisteredEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<WorkerProfilesAssignedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<WorkerStatusChangedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<WorkerWaiverGrantedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<WorkerPolicyAcknowledgedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<EquipmentRegisteredEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<EquipmentProfilesAssignedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<EquipmentStatusChangedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<EquipmentWaiverGrantedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<EquipmentPreUseCheckRecordedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<CredentialSubmittedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<CredentialApprovedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<CredentialRejectedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<CredentialRevokedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
        bus.RegisterHandler<GateAccessCheckedEvent>((e, ct) => ApplyAndBumpAsync(e, ct));
    }

    private async Task ApplyAndBumpAsync(GatePassEvent evt, CancellationToken ct)
    {
        await readStore.ApplyEventAsync(evt, ct).ConfigureAwait(false);
        if (epochStore is not null && !string.IsNullOrWhiteSpace(evt.TenantId))
        {
            await epochStore.IncrementAsync(evt.TenantId, ct).ConfigureAwait(false);
        }
    }

    public async Task RebuildFromStoreAsync(IEventStore eventStore, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventStore);
        await readStore.ResetAsync(cancellationToken).ConfigureAwait(false);
        var allEvents = await eventStore.GetAllEventsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var envelope in allEvents)
        {
            if (envelope.Event is GatePassEvent gpEvent)
            {
                await readStore.ApplyEventAsync(gpEvent, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
