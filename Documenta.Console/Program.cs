using Documenta.Infrastructure.Bus;

IBus bus = new InMemoryBus();
Console.WriteLine($"Documenta Console ready (bus: {bus.GetType().Name}).");
