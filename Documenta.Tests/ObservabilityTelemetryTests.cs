using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Observability;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class ObservabilityTelemetryTests
{
    private const string TenantId = "acme-plant";

    private static readonly TenantActorContext GateActor = new(
        "gate1", "Diego Morales", TenantId, null, "plant-north", [TenantId],
        new HashSet<GatePassRole> { GatePassRole.GateController });

    [Test]
    public async Task DomainTelemetry_EmitsActivitiesAndMetrics_ForCommandsClearanceGateScanAndExpirySweep()
    {
        var recordedActivities = new ConcurrentBag<string>();
        var recordedCounters = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        var recordedHistograms = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = src => src.Name == DocumentaTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => recordedActivities.Add(activity.OperationName)
        };
        ActivitySource.AddActivityListener(activityListener);

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == DocumentaTelemetry.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
        {
            recordedCounters.AddOrUpdate(instrument.Name, measurement, (_, existing) => existing + measurement);
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, _, _, _) =>
        {
            recordedHistograms.AddOrUpdate(instrument.Name, 1, (_, existing) => existing + 1);
        });
        meterListener.Start();

        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        new GatePassReadModelProjector(readStore).RegisterOn(bus);

        new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore)).RegisterOn(bus);
        new GateCheckCommandHandlers(new Repository<GateCheckAggregate>(eventStore)).RegisterOn(bus);

        var keyStore = new InMemoryTenantSigningKeyStore();
        var clearance = new ClearanceEvaluator(readStore);
        var tokenService = new GateQrTokenService(keyStore, readStore, clearance);
        var gateService = new GateCheckService(bus, readStore, clearance, tokenService, eventStore);
        var alertStore = new InMemoryExpiryAlertStore();
        var alertEvaluator = new ExpiryAlertEvaluator(readStore, alertStore);

        await new GatePassSampleSeeder(bus, readStore).SeedAsync();

        var juan = (await readStore.GetWorkersAsync(TenantId, "apex-contractors"))
            .First(w => w.FullName.Contains("Juan"));

        var qr = await tokenService.IssueWorkerQrTokenAsync(TenantId, juan.Id, "plant-north");
        var granted = await gateService.ScanAsync(
            TenantId, new GateScanRequest(qr.Token, "plant-north", "main-gate", GateDirection.Entry), GateActor);
        Assert.That(granted.IsGranted, Is.True);

        var tampered = await gateService.ScanAsync(
            TenantId, new GateScanRequest("not.a.valid-qr", "plant-north", "main-gate", GateDirection.Entry), GateActor);
        Assert.That(tampered.IsGranted, Is.False);

        var sweep = await alertEvaluator.SweepTenantAsync(TenantId);
        Assert.That(sweep.ActiveAlertsCount, Is.GreaterThanOrEqualTo(1));

        var integrity = await eventStore.VerifyIntegrityAsync();
        Assert.That(integrity.IsValid, Is.True);

        Assert.That(recordedActivities, Does.Contain("cqrs.command"));
        Assert.That(recordedActivities, Does.Contain("eventstore.save"));
        Assert.That(recordedActivities, Does.Contain("eventstore.verify_chain"));
        Assert.That(recordedActivities, Does.Contain("gatepass.clearance.evaluate"));
        Assert.That(recordedActivities, Does.Contain("gatepass.gate.scan"));
        Assert.That(recordedActivities, Does.Contain("gatepass.expiry.sweep"));

        Assert.That(recordedCounters.GetValueOrDefault("documenta.events.appended"), Is.GreaterThan(0));
        Assert.That(recordedCounters.GetValueOrDefault("documenta.clearance.evaluations"), Is.GreaterThan(0));
        Assert.That(recordedCounters.GetValueOrDefault("documenta.credentials.transitions"), Is.GreaterThan(0));
        Assert.That(recordedCounters.GetValueOrDefault("documenta.gate.scans"), Is.GreaterThanOrEqualTo(2));
        Assert.That(recordedCounters.GetValueOrDefault("documenta.security.denied"), Is.GreaterThanOrEqualTo(1));
        Assert.That(recordedCounters.GetValueOrDefault("documenta.expiry.alerts.active"), Is.GreaterThanOrEqualTo(1));
        Assert.That(recordedHistograms.GetValueOrDefault("documenta.gate.scan.duration"), Is.GreaterThanOrEqualTo(2));
    }

    [Test]
    public async Task RequestCorrelationMiddleware_EchoesCorrelationIdAndStampsTraceIdHeader()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();

        app.UseDocumentaRequestCorrelation();
        app.MapGet("/ping", () => Results.Ok(new { Ok = true }));

        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        // 1. Echoes caller-supplied correlation ID
        using var req1 = new HttpRequestMessage(HttpMethod.Get, "/ping");
        req1.Headers.Add(ObservabilityExtensions.CorrelationIdHeader, "corr-abc-123");
        using var resp1 = await client.SendAsync(req1);

        Assert.That(resp1.Headers.GetValues(ObservabilityExtensions.CorrelationIdHeader), Contains.Item("corr-abc-123"));
        Assert.That(resp1.Headers.Contains(ObservabilityExtensions.TraceIdHeader), Is.True);

        // 2. Generates a correlation ID when absent
        using var resp2 = await client.GetAsync("/ping");
        var generated = resp2.Headers.GetValues(ObservabilityExtensions.CorrelationIdHeader).Single();
        Assert.That(generated, Is.Not.Empty);
    }
}
