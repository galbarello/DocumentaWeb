using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Localization;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Auth;
using Documenta.Web.Components.Pages;
using Documenta.Web.Localization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class LatamPhaseL1Tests
{
    private const string TenantId = "acme-plant";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext Reviewer = new(
        "bob", "Bob Martinez", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext ContractorApex = new(
        "contractor1", "Elena Rojas", null, "apex-contractors", null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    // =========================================================================
    // 1. LATAM Tax & Personal ID Mathematical Check-Digit Validators
    // =========================================================================

    [Test]
    public void LatamTaxIdValidator_ValidatesAllSixCountriesAndRejectsInvalidInputs()
    {
        Assert.That(LatamTaxIdValidator.SupportedCountries, Has.Count.EqualTo(6));

        // Argentina CUIT/CUIL (including mod-11 normal, mod=11->0, mod=10->9)
        var arValid = LatamTaxIdValidator.Validate("AR", "20-30123456-3");
        Assert.That(arValid.IsValid, Is.True);
        Assert.That(arValid.IdType, Is.EqualTo("CUIT/CUIL"));
        Assert.That(arValid.Normalized, Is.EqualTo("20301234563"));
        Assert.That(arValid.Formatted, Is.EqualTo("20-30123456-3"));

        Assert.That(LatamTaxIdValidator.Validate("ar", "20301234660").IsValid, Is.True); // mod 11 -> 0
        Assert.That(LatamTaxIdValidator.Validate("AR", "20301235569").IsValid, Is.True); // mod 10 -> 9
        Assert.That(LatamTaxIdValidator.Validate("AR", "20-30123456-9").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("AR", "12345").IsValid, Is.False);

        // Chile RUT (numeric DV, 'K' DV, '0' DV, invalid DV/length/body)
        var clNum = LatamTaxIdValidator.Validate("CL", "11.111.111-1");
        Assert.That(clNum.IsValid, Is.True);
        Assert.That(clNum.Formatted, Is.EqualTo("11.111.111-1"));

        var clK = LatamTaxIdValidator.Validate("CL", "12344678k");
        Assert.That(clK.IsValid, Is.True);
        Assert.That(clK.Formatted, Is.EqualTo("12.344.678-K"));
        Assert.That(clK.Normalized, Is.EqualTo("12344678-K"));

        Assert.That(LatamTaxIdValidator.Validate("CL", "12.335.678-0").IsValid, Is.True);
        Assert.That(LatamTaxIdValidator.Validate("CL", "12.345.678-9").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("CL", "12345").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("CL", "1234A678-1").IsValid, Is.False);

        // Brazil CPF (11 digits) & CNPJ (14 digits)
        var brCpf = LatamTaxIdValidator.Validate("BR", "529.982.247-25");
        Assert.That(brCpf.IsValid, Is.True);
        Assert.That(brCpf.IdType, Is.EqualTo("CPF"));
        Assert.That(brCpf.Formatted, Is.EqualTo("529.982.247-25"));

        var brCnpj = LatamTaxIdValidator.Validate("BR", "11.222.333/0001-81");
        Assert.That(brCnpj.IsValid, Is.True);
        Assert.That(brCnpj.IdType, Is.EqualTo("CNPJ"));
        Assert.That(brCnpj.Formatted, Is.EqualTo("11.222.333/0001-81"));

        Assert.That(LatamTaxIdValidator.Validate("BR", "111.111.111-11").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("BR", "529.982.247-00").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("BR", "00.000.000/0000-00").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("BR", "11.222.333/0001-99").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("BR", "123456").IsValid, Is.False);

        // Mexico RFC (Persona Moral & Persona Física)
        var mxMoral = LatamTaxIdValidator.Validate("MX", "ACM-980515-AB3");
        Assert.That(mxMoral.IsValid, Is.True);
        Assert.That(mxMoral.IdType, Is.EqualTo("RFC-Moral"));
        Assert.That(mxMoral.Normalized, Is.EqualTo("ACM980515AB3"));

        var mxFisica = LatamTaxIdValidator.Validate("MX", "ROJE850722H9A");
        Assert.That(mxFisica.IsValid, Is.True);
        Assert.That(mxFisica.IdType, Is.EqualTo("RFC-Fisica"));

        Assert.That(LatamTaxIdValidator.Validate("MX", "ACM981345AB3").IsValid, Is.False); // invalid date
        Assert.That(LatamTaxIdValidator.Validate("MX", "INVALID").IsValid, Is.False);

        // Colombia NIT
        var coNit = LatamTaxIdValidator.Validate("CO", "900.123.456-8");
        Assert.That(coNit.IsValid, Is.True);
        Assert.That(coNit.Formatted, Is.EqualTo("900.123.456-8"));
        Assert.That(LatamTaxIdValidator.Validate("CO", "900.123.456-1").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("CO", "12345").IsValid, Is.False);

        // Peru RUC
        var peRuc = LatamTaxIdValidator.Validate("PE", "20100047218");
        Assert.That(peRuc.IsValid, Is.True);
        Assert.That(peRuc.IdType, Is.EqualTo("RUC"));
        Assert.That(LatamTaxIdValidator.Validate("PE", "20100047210").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("PE", "99100047218").IsValid, Is.False); // invalid prefix
        Assert.That(LatamTaxIdValidator.Validate("PE", "12345").IsValid, Is.False);

        // Empty / unsupported country
        Assert.That(LatamTaxIdValidator.Validate("AR", "   ").IsValid, Is.False);
        Assert.That(LatamTaxIdValidator.Validate("ZZ", "12345678901").IsValid, Is.False);
    }

    // =========================================================================
    // 2. LATAM Country Packs & Idempotent Provisioning (AR + CL Wave 1 Beachhead)
    // =========================================================================

    [Test]
    public async Task LatamCountryPackProvisioner_FlagsArgentinaAndChileAsBeachheadAndProvisionsIdempotently()
    {
        var packs = LatamCountryPackCatalog.GetAll();
        Assert.That(packs, Has.Count.EqualTo(6));
        Assert.That(packs.Where(p => p.IsBeachhead).Select(p => p.CountryCode), Is.EquivalentTo(new[] { "AR", "CL" }));
        Assert.That(LatamCountryPackCatalog.FindByCountryCode(null), Is.Null);
        Assert.That(LatamCountryPackCatalog.FindByCountryCode("ar")?.CountryName, Is.EqualTo("Argentina"));

        var (bus, readStore, _, _, provisioner) = BuildDomainHarness();

        // Provision Argentina Wave 1 pack
        var arFirst = await provisioner.ProvisionAsync(TenantId, "AR", HostAdmin);
        Assert.That(arFirst.CountryCode, Is.EqualTo("AR"));
        Assert.That(arFirst.ProfilesCreated, Is.EqualTo(3));
        Assert.That(arFirst.ProfilesSkipped, Is.EqualTo(0));
        Assert.That(arFirst.RulesAdded, Is.EqualTo(9));

        // Second run is idempotent — skips all existing profiles
        var arSecond = await provisioner.ProvisionAsync(TenantId, "AR", HostAdmin);
        Assert.That(arSecond.ProfilesCreated, Is.EqualTo(0));
        Assert.That(arSecond.ProfilesSkipped, Is.EqualTo(3));
        Assert.That(arSecond.RulesAdded, Is.EqualTo(0));

        // Provision Chile Wave 1 pack
        var clFirst = await provisioner.ProvisionAsync(TenantId, "CL", HostAdmin);
        Assert.That(clFirst.CountryCode, Is.EqualTo("CL"));
        Assert.That(clFirst.ProfilesCreated, Is.EqualTo(3));
        Assert.That(clFirst.RulesAdded, Is.EqualTo(9));

        var profiles = await readStore.GetProfilesAsync(TenantId);
        Assert.That(profiles, Has.Count.EqualTo(6));
        var arBase = profiles.Single(p => p.Code == "ar-base-entry");
        var f931 = arBase.Rules.Single(r => r.RuleCode == "AR-AFIP-F931");
        Assert.That(f931.Periodicity, Is.EqualTo(RulePeriodicity.MonthlyRolling));
        Assert.That(f931.DueDayOfMonth, Is.EqualTo(15));
        Assert.That(f931.GraceDays, Is.EqualTo(5));

        // Unknown pack throws DomainError
        var unknownEx = Assert.ThrowsAsync<DomainError>(() => provisioner.ProvisionAsync(TenantId, "UY", HostAdmin));
        Assert.That(unknownEx!.Name, Is.EqualTo("unknown-country-pack"));

        // Non-HostAdmin rejected
        var authEx = Assert.ThrowsAsync<DomainError>(() => provisioner.ProvisionAsync(TenantId, "MX", ContractorApex));
        Assert.That(authEx!.Name, Is.EqualTo("tenant-forbidden"));
    }

    // =========================================================================
    // 3. Monthly Rolling Compliance Engine (Due Window, Grace, Overdue, Waiver)
    // =========================================================================

    [Test]
    public async Task MonthlyRollingEngine_EnforcesRequiredPeriodDueWindowGraceOverdueAndWaiver()
    {
        var (bus, readStore, clearance, _, _) = BuildDomainHarness();

        var profileId = Guid.NewGuid();
        await bus.SendAsync(new CreateComplianceProfileCommand(
            profileId, TenantId, "ar-f931-only", "AR F.931 Monthly", "Monthly rolling test", HostAdmin));
        await bus.SendAsync(new AddComplianceRuleCommand(
            profileId, TenantId, 0, "AR-AFIP-F931", "ARCA F.931",
            RuleSubjectScope.ContractorOrg, false, 5, true, HostAdmin,
            RulePeriodicity.MonthlyRolling, dueDayOfMonth: 15, graceDays: 5));

        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantId, "apex-contractors", "Apex SRL", "20-30123456-3",
            false, ["plant-north"], null, null, HostAdmin));

        var workerId = Guid.NewGuid();
        await bus.SendAsync(new RegisterWorkerCommand(
            workerId, TenantId, "apex-contractors", "Martín Gómez", "20-30123456-3",
            ["ar-f931-only"], null, HostAdmin));

        // Invalid BillingPeriod format rejected by aggregate invariant
        var invalidPeriodEx = Assert.ThrowsAsync<DomainError>(() => bus.SendAsync(new SubmitCredentialCommand(
            Guid.NewGuid(), TenantId, "apex-contractors", RuleSubjectScope.ContractorOrg, "apex-contractors",
            "AR-AFIP-F931", "blob/bad", "hash", "bad.pdf", "application/pdf", null,
            DateTimeOffset.UtcNow, null, ContractorApex, billingPeriod: "2026-13")));
        Assert.That(invalidPeriodEx!.Name, Is.EqualTo("invalid-billing-period"));

        // Evaluate on 2026-12-10 (requiredPeriod = 2026-11, priorAllowed = 2026-10, dueDay = 15, grace cutoff = 20)
        var dec10 = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var missingDecision = await clearance.EvaluateWorkerAsync(TenantId, workerId, asOfUtc: dec10);
        Assert.That(missingDecision.Status, Is.EqualTo(ClearanceStatus.Denied));
        Assert.That(missingDecision.Deficiencies[0].Reason, Does.Contain("Missing monthly certificate"));

        // Submit & approve 2026-10 (prior month): on Dec 10 (<= dueDay 15) -> ExpiringSoon with due date warning
        var credOctId = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            credOctId, TenantId, "apex-contractors", RuleSubjectScope.ContractorOrg, "apex-contractors",
            "AR-AFIP-F931", "blob/oct", "hash-oct", "f931-2026-10.pdf", "application/pdf", null,
            new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero), null, ContractorApex, billingPeriod: "2026-10"));
        await bus.SendAsync(new ApproveCredentialCommand(credOctId, TenantId, 0, null, "OK Oct", Reviewer));

        var dueWindowDecision = await clearance.EvaluateWorkerAsync(TenantId, workerId, asOfUtc: dec10);
        Assert.That(dueWindowDecision.Status, Is.EqualTo(ClearanceStatus.ExpiringSoon));
        Assert.That(dueWindowDecision.Warnings[0].Message, Does.Contain("due by 2026-12-15"));

        // On Dec 18 (between dueDay 15 and grace cutoff 20) -> ExpiringSoon grace period warning
        var dec18 = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var graceDecision = await clearance.EvaluateWorkerAsync(TenantId, workerId, asOfUtc: dec18);
        Assert.That(graceDecision.Status, Is.EqualTo(ClearanceStatus.ExpiringSoon));
        Assert.That(graceDecision.Warnings[0].Message, Does.Contain("grace period until 2026-12-20"));

        // On Dec 22 (past cutoff Dec 20, before any waiver is granted) -> Denied (overdue)
        var dec22 = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var overdueDecision = await clearance.EvaluateWorkerAsync(TenantId, workerId, asOfUtc: dec22);
        Assert.That(overdueDecision.Status, Is.EqualTo(ClearanceStatus.Denied));
        Assert.That(overdueDecision.Deficiencies[0].Reason, Does.Contain("overdue"));

        // Temporary waiver overrides missing/overdue monthly rule (works on any calendar day)
        var nowUtc = DateTimeOffset.UtcNow;
        var workerView = await readStore.GetWorkerByIdAsync(TenantId, workerId);
        await bus.SendAsync(new GrantWorkerWaiverCommand(
            workerView!.Id, TenantId, workerView.Version, "AR-AFIP-F931",
            nowUtc.AddHours(24), "ARCA portal outage", HostAdmin));

        var waivedDecision = await clearance.EvaluateWorkerAsync(TenantId, workerId, asOfUtc: nowUtc);
        Assert.That(waivedDecision.Status, Is.EqualTo(ClearanceStatus.ExpiringSoon));
        Assert.That(waivedDecision.UsedTemporaryWaiver, Is.True);

        // Submit & approve required period 2026-11 -> Cleared!
        var credNovId = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            credNovId, TenantId, "apex-contractors", RuleSubjectScope.ContractorOrg, "apex-contractors",
            "AR-AFIP-F931", "blob/nov", "hash-nov", "f931-2026-11.pdf", "application/pdf", null,
            dec18, null, ContractorApex, billingPeriod: "2026-11"));
        await bus.SendAsync(new ApproveCredentialCommand(credNovId, TenantId, 0, null, "OK Nov", Reviewer));

        var clearedDecision = await clearance.EvaluateWorkerAsync(TenantId, workerId, asOfUtc: dec22);
        Assert.That(clearedDecision.Status, Is.EqualTo(ClearanceStatus.Cleared));
        Assert.That(clearedDecision.Deficiencies, Is.Empty);
    }

    // =========================================================================
    // 4. ERP / AP Invoice Payment-Clearance Service (Chile F30 / F30-1 / Mutual)
    // =========================================================================

    [Test]
    public async Task PaymentClearanceEvaluator_HoldsUnverifiedContractorsAndClearsWhenMonthlyF30AndAnnualMutualApproved()
    {
        var (bus, _, _, paymentEval, provisioner) = BuildDomainHarness();

        await provisioner.ProvisionAsync(TenantId, "CL", HostAdmin);

        // Unregistered contractor -> HOLD
        var unknown = await paymentEval.EvaluateAsync(TenantId, "missing-org", "2026-11");
        Assert.That(unknown.Status, Is.EqualTo("HOLD"));
        Assert.That(unknown.IsPaymentCleared, Is.False);

        // Register Chilean contractor
        var orgAggId = Guid.NewGuid();
        await bus.SendAsync(new RegisterContractorOrgCommand(
            orgAggId, TenantId, "apex-contractors", "Apex Minería SpA", "12.345.678-5",
            false, ["plant-north"], null, null, HostAdmin));

        var asOf = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var hold = await paymentEval.EvaluateAsync(TenantId, "apex-contractors", "2026-11", asOf);
        Assert.That(hold.Status, Is.EqualTo("HOLD"));
        Assert.That(hold.IsPaymentCleared, Is.False);
        Assert.That(hold.Rules.Select(r => r.RuleCode), Is.EquivalentTo(new[] { "CL-DT-F30", "CL-DT-F30-1", "CL-MUTUAL-ADH" }));
        Assert.That(hold.BlockingReasons, Has.Count.EqualTo(3));

        // Submit + approve CL-DT-F30 (2026-11), CL-DT-F30-1 (2026-11), and CL-MUTUAL-ADH (annual)
        await SubmitAndApproveOrgCredAsync(bus, "CL-DT-F30", asOf, null, "2026-11");
        await SubmitAndApproveOrgCredAsync(bus, "CL-DT-F30-1", asOf, null, "2026-11");
        await SubmitAndApproveOrgCredAsync(bus, "CL-MUTUAL-ADH", asOf, asOf.AddDays(180), null);

        var cleared = await paymentEval.EvaluateAsync(TenantId, "apex-contractors", "2026-11", asOf);
        Assert.That(cleared.Status, Is.EqualTo("CLEARED"));
        Assert.That(cleared.IsPaymentCleared, Is.True);
        Assert.That(cleared.BlockingReasons, Is.Empty);

        // Suspending contractor org immediately places payment back on HOLD
        await bus.SendAsync(new ChangeContractorOrgStatusCommand(orgAggId, TenantId, 0, SubjectStatus.Suspended, "DT fine", HostAdmin));
        var suspended = await paymentEval.EvaluateAsync(TenantId, "apex-contractors", "2026-11", asOf);
        Assert.That(suspended.Status, Is.EqualTo("HOLD"));
        Assert.That(suspended.BlockingReasons[0], Does.Contain("Suspended"));
    }

    // =========================================================================
    // 5. Trilingual Localization (EN / ES / PT-BR)
    // =========================================================================

    [Test]
    public void UiLocalizer_SupportsTrilingualEnEsPtBrCycleAndLocaleNormalization()
    {
        var loc = new UiLocalizer();
        var changeCount = 0;
        loc.Changed += () => changeCount++;

        Assert.That(loc.Language, Is.EqualTo("en"));
        Assert.That(loc.ShortCode, Is.EqualTo("EN"));
        Assert.That(loc.T("latam.payment.cleared"), Is.EqualTo("PAYMENT CLEARED"));

        loc.ToggleLanguage();
        Assert.That(loc.Language, Is.EqualTo("es"));
        Assert.That(loc.ShortCode, Is.EqualTo("ES"));
        Assert.That(loc.T("latam.payment.cleared"), Is.EqualTo("PAGO LIBERADO"));

        loc.ToggleLanguage();
        Assert.That(loc.Language, Is.EqualTo("es-AR"));
        Assert.That(loc.ShortCode, Is.EqualTo("ES-AR"));
        Assert.That(loc.T("latam.payment.cleared"), Is.EqualTo("PAGO LIBERADO"), "es-AR falls back to es");

        loc.ToggleLanguage();
        Assert.That(loc.Language, Is.EqualTo("es-CL"));

        loc.ToggleLanguage();
        Assert.That(loc.Language, Is.EqualTo("pt-BR"));
        Assert.That(loc.ShortCode, Is.EqualTo("PT"));
        Assert.That(loc.T("latam.payment.cleared"), Is.EqualTo("PAGAMENTO LIBERADO"));
        Assert.That(loc.T("gate.denied"), Is.EqualTo("ACESSO BLOQUEADO"));

        loc.ToggleLanguage();
        Assert.That(loc.Language, Is.EqualTo("en"));
        Assert.That(changeCount, Is.EqualTo(5));

        // Normalization & no-op when unchanged
        loc.SetLanguage("es-AR");
        Assert.That(loc.Language, Is.EqualTo("es-AR"));
        loc.SetLanguage("es_ar"); // same locale, no event fired
        Assert.That(changeCount, Is.EqualTo(6));
        loc.SetLanguage("es-MX");
        Assert.That(loc.Language, Is.EqualTo("es"));

        loc.SetLanguage("pt");
        Assert.That(loc.Language, Is.EqualTo("pt-BR"));
        loc.SetLanguage("   ");
        Assert.That(loc.Language, Is.EqualTo("en"));
    }

    // =========================================================================
    // 6. End-to-End Web API Integration (LatamEndpoints)
    // =========================================================================

    [Test]
    public async Task LatamEndpoints_ServePacksValidateTaxIdsProvisionAndEvaluatePaymentClearance()
    {
        var (app, client) = await StartInMemoryWebHostAsync();
        await using var _ = app;
        using var __ = client;

        var adminJwt = await LoginJwtAsync(client, "alice");
        var contractorJwt = await LoginJwtAsync(client, "contractor1");

        // 1. GET /api/v1/latam/country-packs
        using var packsResp = await client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/latam/country-packs", adminJwt));
        Assert.That(packsResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var packsJson = await packsResp.Content.ReadAsStringAsync();
        Assert.That(packsJson, Does.Contain("\"countryCode\":\"AR\""));
        Assert.That(packsJson, Does.Contain("\"countryCode\":\"CL\""));

        // 2. POST /api/v1/latam/validate-tax-id
        using var validResp = await client.SendAsync(AuthReq(
            HttpMethod.Post,
            "/api/v1/latam/validate-tax-id",
            adminJwt,
            new { countryCode = "AR", value = "20-30123456-3" }));
        Assert.That(validResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var validBody = await validResp.Content.ReadAsStringAsync();
        Assert.That(validBody, Does.Contain("\"isValid\":true"));

        // 3. POST /api/v1/tenants/acme-plant/country-packs/AR/provision
        using var provResp = await client.SendAsync(AuthReq(
            HttpMethod.Post,
            "/api/v1/tenants/acme-plant/country-packs/AR/provision",
            adminJwt));
        Assert.That(provResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var provBody = await provResp.Content.ReadAsStringAsync();
        Assert.That(provBody, Does.Contain("\"profilesCreated\":3"));

        // 4. GET /api/v1/tenants/acme-plant/contractors/{org}/payment-clearance (CLEARED for apex, HOLD for solo-mendez)
        using var payClearedResp = await client.SendAsync(AuthReq(
            HttpMethod.Get,
            "/api/v1/tenants/acme-plant/contractors/apex-contractors/payment-clearance?period=2026-11",
            adminJwt));
        Assert.That(payClearedResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var payClearedBody = await payClearedResp.Content.ReadAsStringAsync();
        Assert.That(payClearedBody, Does.Contain("\"status\":\"CLEARED\""));

        using var payHoldResp = await client.SendAsync(AuthReq(
            HttpMethod.Get,
            "/api/v1/tenants/acme-plant/contractors/solo-mendez/payment-clearance?period=2026-11",
            adminJwt));
        Assert.That(payHoldResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var payHoldBody = await payHoldResp.Content.ReadAsStringAsync();
        Assert.That(payHoldBody, Does.Contain("\"status\":\"HOLD\""));

        // 5. Cross-org contractor cannot read another contractor's payment clearance (403)
        using var crossResp = await client.SendAsync(AuthReq(
            HttpMethod.Get,
            "/api/v1/tenants/acme-plant/contractors/solo-mendez/payment-clearance?period=2026-11",
            contractorJwt));
        Assert.That(crossResp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    // =========================================================================
    // 7. bUnit UI Test: HostProfiles 1-Click Argentina Beachhead Pack
    // =========================================================================

    [Test]
    public void HostProfiles_OneClickArgentinaPackButtonProvisionsMonthlyRollingRules()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        var (bus, readStore, _, _, _) = BuildDomainHarness();
        var docActor = new ActorContext("alice", "Alice Chen", DocumentRole.Editor);
        var actorService = new StaticCurrentActorService(docActor, true, HostAdmin);

        ctx.Services.AddSingleton<ISender>(bus);
        ctx.Services.AddSingleton<IGatePassReadStore>(readStore);
        ctx.Services.AddSingleton<ICurrentActorService>(actorService);
        ctx.Services.AddSingleton<IUiLocalizer, UiLocalizer>();

        var cut = ctx.Render<HostProfiles>();
        Assert.That(cut.Markup, Does.Contain("LATAM Statutory Compliance Packs"));
        Assert.That(cut.Markup, Does.Contain("+ Argentina (ART · F.931 · SRT)"));

        var arButton = cut.FindAll("button").First(b => b.TextContent.Contains("Argentina", StringComparison.Ordinal));
        arButton.Click();

        cut.WaitForAssertion(() =>
        {
            Assert.That(cut.Markup, Does.Contain("ar-base-entry"));
            Assert.That(cut.Markup, Does.Contain("AR-AFIP-F931"));
            Assert.That(cut.Markup, Does.Contain("Monthly Rolling (D15+5d)"));
        });
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static (
        InMemoryBus Bus,
        InMemoryGatePassReadStore ReadStore,
        ClearanceEvaluator Clearance,
        PaymentClearanceEvaluator PaymentEval,
        LatamCountryPackProvisioner Provisioner) BuildDomainHarness()
    {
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

        var clearance = new ClearanceEvaluator(readStore);
        var paymentEval = new PaymentClearanceEvaluator(readStore);
        var provisioner = new LatamCountryPackProvisioner(bus, readStore);
        return (bus, readStore, clearance, paymentEval, provisioner);
    }

    private static async Task SubmitAndApproveOrgCredAsync(
        InMemoryBus bus,
        string ruleCode,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset? expiresAtUtc,
        string? billingPeriod)
    {
        var credId = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            credId, TenantId, "apex-contractors", RuleSubjectScope.ContractorOrg, "apex-contractors",
            ruleCode, $"blob/{ruleCode}", $"hash-{ruleCode}", $"{ruleCode}.pdf", "application/pdf", null,
            issuedAtUtc, expiresAtUtc, ContractorApex, billingPeriod: billingPeriod));
        await bus.SendAsync(new ApproveCredentialCommand(credId, TenantId, 0, expiresAtUtc, "Verified", Reviewer));
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartInMemoryWebHostAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MongoDb"] = "",
            ["BlobStorage:ServiceUrl"] = "",
            ["Auth:Jwt:SigningKey"] = "latam-l1-integration-test-jwt-signing-key-32-bytes!",
            ["ExpiryAlerts:Enabled"] = "false"
        });

        var (bus, authOptions, blobOptions, usesMongo) = builder.AddDocumentaServices();
        var app = builder.Build();

        app.Services.GetRequiredService<DocumentCommandHandlers>().RegisterOn(bus);
        app.Services.GetRequiredService<GatePassReadModelProjector>().RegisterOn(bus);
        app.Services.GetRequiredService<GatePassCommandHandlers>().RegisterOn(bus);
        app.Services.GetRequiredService<GateCheckCommandHandlers>().RegisterOn(bus);

        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealthAndDocumentApiEndpoints(usesMongo, blobOptions);

        var apiV1 = app.MapGroup("/api/v1");
        apiV1.MapApiV1AuthAndEvidence(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapGatePassApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapLatamApiV1(ServiceCollectionExtensions.ApiAuthSchemes);

        await app.StartAsync();
        await app.Services.GetRequiredService<GatePassSampleSeeder>().SeedAsync();

        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) });
    }

    private static async Task<string> LoginJwtAsync(HttpClient client, string username, string password = "documenta")
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/token", new TokenLoginRequest(username, password));
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("accessToken").GetString()!;
    }

    private static HttpRequestMessage AuthReq(HttpMethod method, string path, string jwt, object? body = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }

        return req;
    }
}
