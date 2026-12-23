using CsCheck;
using Documenta.Domain.GatePass;
using NUnit.Framework;

namespace Documenta.Tests.PropertyBased;

[TestFixture]
public class ClearanceAndEntitlementPropertyTests
{
    [Test]
    public void EntitlementEvaluator_AddOns_MonotonicallyExpandFeaturesAndFiniteQuotas()
    {
        var plans = DefaultPackageCatalog.All.Where(p => p.Kind == PackageKind.Plan).ToList();
        var addOns = DefaultPackageCatalog.All.Where(p => p.Kind == PackageKind.AddOn).ToList();

        Gen.Select(
                Gen.Int[0, plans.Count - 1],
                Gen.Bool.Array[addOns.Count, addOns.Count])
            .Sample(t =>
            {
                var (planIdx, addOnMask) = t;
                var basePlan = plans[planIdx];
                var selectedAddOns = addOns.Where((_, i) => addOnMask[i]).ToList();

                var catalog = new InMemoryPackageCatalogStore();
                var store = new InMemoryTenantEntitlementStore();
                var meter = new InMemoryTenantUsageMeter();
                var evaluator = new EntitlementEvaluator(catalog, store, meter);

                store.UpsertAsync(new TenantEntitlementAssignment(
                    "tenant-pbt",
                    basePlan.Sku,
                    selectedAddOns.Select(a => a.Sku).ToList())).GetAwaiter().GetResult();

                var eff = evaluator.ResolveAsync("tenant-pbt").GetAwaiter().GetResult();

                Assert.That(basePlan.Features.IsSubsetOf(eff.Features), Is.True);
                foreach (var a in selectedAddOns)
                {
                    Assert.That(a.Features.IsSubsetOf(eff.Features), Is.True);
                }

                if (basePlan.Quotas.MaxMonthlyOcrDocs >= 0)
                {
                    var expectedOcr = basePlan.Quotas.MaxMonthlyOcrDocs + selectedAddOns.Sum(a => Math.Max(0, a.Quotas.MaxMonthlyOcrDocs));
                    Assert.That(eff.Quotas.MaxMonthlyOcrDocs, Is.EqualTo(expectedOcr));
                }

                if (basePlan.Quotas.MaxMonthlyWhatsAppConvs >= 0)
                {
                    var expectedWa = basePlan.Quotas.MaxMonthlyWhatsAppConvs + selectedAddOns.Sum(a => Math.Max(0, a.Quotas.MaxMonthlyWhatsAppConvs));
                    Assert.That(eff.Quotas.MaxMonthlyWhatsAppConvs, Is.EqualTo(expectedWa));
                }
            }, iter: 100);
    }

    [Test]
    public void EntitlementEvaluator_ExpiredPilotOrQuota_NeverDisablesCoreSafetyFeatures()
    {
        Gen.Select(Gen.Int[1, 365], Gen.Int[200, 5000])
            .Sample(t =>
            {
                var (daysExpired, extraWaConvs) = t;
                var catalog = new InMemoryPackageCatalogStore();
                var store = new InMemoryTenantEntitlementStore();
                var meter = new InMemoryTenantUsageMeter();
                var evaluator = new EntitlementEvaluator(catalog, store, meter);

                var now = DateTimeOffset.UtcNow;
                store.UpsertAsync(new TenantEntitlementAssignment(
                    "tenant-expired",
                    DefaultPackageCatalog.ShadowPilotSku,
                    [],
                    PilotExpiresAtUtc: now.AddDays(-daysExpired))).GetAwaiter().GetResult();

                var period = now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
                meter.IncrementAsync("tenant-expired", period, whatsAppConvsDelta: extraWaConvs).GetAwaiter().GetResult();

                var eff = evaluator.ResolveAsync("tenant-expired", now).GetAwaiter().GetResult();
                Assert.That(eff.IsPilotExpired, Is.True);
                Assert.That(eff.HasFeature(EntitlementFeature.CoreGatePassQr), Is.True);
                Assert.That(eff.HasFeature(EntitlementFeature.TierZeroStatutoryOcr), Is.True);
            }, iter: 60);
    }

    [Test]
    public void ClearanceEvaluator_MaintenanceHold_AlwaysDeniesEquipmentEntry()
    {
        Gen.String[Gen.Char.AlphaNumeric, 4, 12].Sample(suffix =>
        {
            var store = new InMemoryGatePassReadStore();
            var eqId = Guid.NewGuid();
            store.ApplyEventAsync(new EquipmentRegisteredEvent
            {
                TenantId = "t1",
                EquipmentId = eqId,
                ContractorOrgId = "org-1",
                AssetCategory = "CRANE",
                SerialNumber = $"SN-{suffix}",
                Label = $"Crane {suffix}",
                OccurredAtUtc = DateTimeOffset.UtcNow,
                ActorId = "admin"
            }).GetAwaiter().GetResult();
            store.ApplyEventAsync(new EquipmentStatusChangedEvent
            {
                TenantId = "t1",
                EquipmentId = eqId,
                Status = EquipmentStatus.MaintenanceHold,
                Reason = "Hydraulics leak",
                OccurredAtUtc = DateTimeOffset.UtcNow,
                ActorId = "admin"
            }).GetAwaiter().GetResult();

            var evaluator = new ClearanceEvaluator(store);
            var decision = evaluator.EvaluateEquipmentAsync("t1", eqId).GetAwaiter().GetResult();

            Assert.That(decision.IsGranted, Is.False);
            Assert.That(decision.Deficiencies, Has.Some.Matches<ClearanceDeficiency>(d =>
                d.Reason.Contains("maintenance", StringComparison.OrdinalIgnoreCase)));
        }, iter: 50);
    }
}
