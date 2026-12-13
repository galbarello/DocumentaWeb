using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Storage;

namespace Documenta.Domain.GatePass;

public sealed class GatePassReadModelProjector(IGatePassReadStore readStore)
{
    public void RegisterOn(IBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);

        bus.RegisterHandler<ComplianceProfileCreatedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<ComplianceRuleAddedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<ComplianceRuleRemovedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<ContractorOrgRegisteredEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<ContractorOrgStatusChangedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<WorkerRegisteredEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<WorkerProfilesAssignedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<WorkerStatusChangedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<WorkerWaiverGrantedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<WorkerPolicyAcknowledgedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<EquipmentRegisteredEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<EquipmentProfilesAssignedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<EquipmentStatusChangedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<EquipmentWaiverGrantedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<EquipmentPreUseCheckRecordedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<CredentialSubmittedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<CredentialApprovedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<CredentialRejectedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<CredentialRevokedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
        bus.RegisterHandler<GateAccessCheckedEvent>((e, cancellationToken) => readStore.ApplyEventAsync(e, cancellationToken));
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
