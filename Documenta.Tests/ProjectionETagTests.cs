using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class ProjectionETagTests
{
    private const string TenantId = "etag-plant";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    [Test]
    public async Task ProjectionEpoch_IncrementsOnEventProjection_AndETagHelperSkipsQueryOn304()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        var epochStore = new InMemoryProjectionEpochStore();
        new GatePassReadModelProjector(readStore, epochStore).RegisterOn(bus);
        new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore)).RegisterOn(bus);

        var sp = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IProjectionEpochStore>(epochStore)
            .BuildServiceProvider();

        // 1. Initial epoch 0 -> returns 200 OK with W/"etag-plant-0-..." and Cache-Control: private, no-cache
        var calls = 0;
        var ctx1 = new DefaultHttpContext { RequestServices = sp };
        var res1 = await ProjectionETagHelper.ExecuteWithETagAsync(ctx1, TenantId, "summary", () =>
        {
            calls++;
            return Task.FromResult(new { Count = 1 });
        });
        await res1.ExecuteAsync(ctx1);
        var etag1 = ctx1.Response.Headers.ETag.ToString();
        Assert.That(ctx1.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK));
        Assert.That(ctx1.Response.Headers.CacheControl.ToString(), Is.EqualTo("private, no-cache"));
        Assert.That(etag1, Does.StartWith("W/\"etag-plant-0"));
        Assert.That(calls, Is.EqualTo(1));

        // 2. Poll with matching If-None-Match -> returns 304 Not Modified WITHOUT calling loadPayload!
        var ctx2 = new DefaultHttpContext { RequestServices = sp };
        ctx2.Request.Headers.IfNoneMatch = etag1;
        var res2 = await ProjectionETagHelper.ExecuteWithETagAsync(ctx2, TenantId, "summary", () =>
        {
            calls++;
            return Task.FromResult(new { Count = 1 });
        });
        await res2.ExecuteAsync(ctx2);
        Assert.That(ctx2.Response.StatusCode, Is.EqualTo(StatusCodes.Status304NotModified));
        Assert.That(calls, Is.EqualTo(1), "304 short-circuit must skip projection query");

        // 3. Emit a domain event -> epoch bumps -> stale ETag returns 200 OK with new ETag!
        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantId, "org-1", "Andes SRL", "30-71122334-3", false,
            ["plant-north"], null, null, HostAdmin));

        var ctx3 = new DefaultHttpContext { RequestServices = sp };
        ctx3.Request.Headers.IfNoneMatch = etag1;
        var res3 = await ProjectionETagHelper.ExecuteWithETagAsync(ctx3, TenantId, "summary", () =>
        {
            calls++;
            return Task.FromResult(new { Count = 2 });
        });
        await res3.ExecuteAsync(ctx3);
        Assert.That(ctx3.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK));
        Assert.That(ctx3.Response.Headers.ETag.ToString(), Does.StartWith("W/\"etag-plant-1"));
        Assert.That(calls, Is.EqualTo(2));
    }
}
