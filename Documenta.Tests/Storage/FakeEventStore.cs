using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Storage;

namespace Documenta.Tests.Storage;

public class FakeEventStore(IPublisher? publisher = null) : InMemoryEventStore(publisher);
