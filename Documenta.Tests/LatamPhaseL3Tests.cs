using System.Net;
using Documenta.Domain.GatePass;
using Documenta.Web;
using Documenta.Web.Exports;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class LatamPhaseL3Tests
{
    private const string MxHostRfc = "ABC200101AB1";
    private const string CoHostNit = "900.123.456-8";
    private const string PeHostRuc = "20100047218";

    [Test]
    public void ClauseAnalyzer_MexicoRepseAndSat32D_ValidatesHostRfcAndPositiveOpinion()
    {
        var repseOk = StatutoryClauseAnalyzer.Analyze(
            "MX",
            $"Registro REPSE STPS Folio 998877. Contratante RFC {MxHostRfc}. Periodo: 03/2026.",
            MxHostRfc,
            expectedPeriod: "2026-03",
            ruleCode: "MX-REPSE-FOLIO");
        Assert.That(repseOk.IsClean, Is.True, string.Join("|", repseOk.Findings));
        Assert.That(repseOk.DocumentType, Is.EqualTo("REPSE"));
        Assert.That(repseOk.HostTaxIdMatched, Is.True);

        var satOk = StatutoryClauseAnalyzer.Analyze(
            "MX",
            $"Opinión de Cumplimiento 32-D SAT en sentido positivo. RFC {MxHostRfc}. Periodo: 2026-03.",
            MxHostRfc,
            expectedPeriod: "2026-03",
            ruleCode: "MX-SAT-32D");
        Assert.That(satOk.IsClean, Is.True, string.Join("|", satOk.Findings));
        Assert.That(satOk.DocumentType, Is.EqualTo("SAT-32D"));
        Assert.That(satOk.PositiveComplianceStatement, Is.True);

        var satMissingPositive = StatutoryClauseAnalyzer.Analyze(
            "MX",
            $"Opinión de Cumplimiento 32-D SAT negativa. RFC {MxHostRfc}.",
            MxHostRfc,
            ruleCode: "MX-SAT-32D");
        Assert.That(satMissingPositive.Findings, Has.Some.StartWith("sat-32d-positive-opinion-missing"));
    }

    [Test]
    public void ClauseAnalyzer_ColombiaPilaAndPeruSctrEmo_ValidatesTaxIdsAndVerdicts()
    {
        var pilaOk = StatutoryClauseAnalyzer.Analyze(
            "CO",
            $"Planilla PILA pagada y liquidada. NIT {CoHostNit}. Periodo: 03/2026.",
            CoHostNit,
            expectedPeriod: "2026-03",
            ruleCode: "CO-PILA-MENSUAL");
        Assert.That(pilaOk.IsClean, Is.True, string.Join("|", pilaOk.Findings));
        Assert.That(pilaOk.DocumentType, Is.EqualTo("PILA"));

        var pilaUnpaid = StatutoryClauseAnalyzer.Analyze(
            "CO",
            $"Planilla PILA borrador NIT {CoHostNit}. Periodo: 03/2026.",
            CoHostNit,
            expectedPeriod: "2026-03",
            ruleCode: "CO-PILA-MENSUAL");
        Assert.That(pilaUnpaid.Findings, Has.Some.StartWith("pila-payment-confirmation-missing"));

        var emoOk = StatutoryClauseAnalyzer.Analyze(
            "PE",
            $"Examen Médico Ocupacional (EMO). Resultado: APTO sin restricciones. RUC {PeHostRuc}.",
            PeHostRuc,
            ruleCode: "PE-EMO-VIGENTE");
        Assert.That(emoOk.IsClean, Is.True, string.Join("|", emoOk.Findings));
        Assert.That(emoOk.DocumentType, Is.EqualTo("EMO"));

        var emoMissing = StatutoryClauseAnalyzer.Analyze(
            "PE",
            $"Examen Médico Ocupacional pendiente de evaluación. RUC {PeHostRuc}.",
            PeHostRuc,
            ruleCode: "PE-EMO-VIGENTE");
        Assert.That(emoMissing.Findings, Has.Some.StartWith("emo-fitness-verdict-missing"));
    }

    [Test]
    public async Task RegistryService_SupportsMexicoSatColombiaDianPeruSunat()
    {
        var svc = new GovernmentRegistryService(
        [
            new OfflineRegistryValidator("MX"),
            new OfflineRegistryValidator("CO"),
            new OfflineRegistryValidator("PE")
        ]);

        var mx = await svc.LookupAsync("MX", MxHostRfc);
        var co = await svc.LookupAsync("CO", CoHostNit);
        var pe = await svc.LookupAsync("PE", PeHostRuc);

        Assert.That(mx.Found, Is.True);
        Assert.That(mx.Registry, Is.EqualTo("SAT"));
        Assert.That(co.Found, Is.True);
        Assert.That(co.Registry, Is.EqualTo("DIAN"));
        Assert.That(pe.Found, Is.True);
        Assert.That(pe.Registry, Is.EqualTo("SUNAT"));
    }

    [Test]
    public void ApErpExportBuilder_GeneratesSapAndTotvsCsvAndJsonPayloads()
    {
        var now = DateTimeOffset.UtcNow;
        var org = new ContractorOrgView(Guid.NewGuid(), "t1", "org-mx-1", "Ingeniería Norte S.A. de C.V.", MxHostRfc, false, SubjectStatus.Active, ["site-mty"], now.AddDays(-5), now.AddDays(90), 0, now);
        var blocked = new PaymentClearanceDecision("t1", "org-mx-1", "2026-03", "HOLD", false, "MX", [], ["MX-SAT-32D missing"], now);
        var rows = new List<(ContractorOrgView, PaymentClearanceDecision)> { (org, blocked) };

        var sapCsv = ApErpExportBuilder.BuildCsv("sap", rows);
        Assert.That(sapCsv, Does.StartWith("LIFNR,NAME1,STCD1,GJAHR_MONAT,CLEARANCE_STATUS,ZLSPR,BLOCK_REASON,EVALUATED_UTC"));
        Assert.That(sapCsv, Does.Contain("\"A\""));

        var totvsCsv = ApErpExportBuilder.BuildCsv("totvs", rows);
        Assert.That(totvsCsv, Does.StartWith("A2_COD;A2_NOME;A2_CGC;PERIODO;E2_STATLIB;BLOQUEIO;MOTIVO;EVALUADO_UTC"));
        Assert.That(totvsCsv, Does.Contain("\"S\""));

        var jsonItems = ApErpExportBuilder.BuildJsonItems("sap", rows);
        Assert.That(jsonItems, Has.Count.EqualTo(1));
        Assert.That(jsonItems[0].PaymentBlockCode, Is.EqualTo("A"));
        Assert.That(jsonItems[0].IsPaymentCleared, Is.False);
    }

    [Test]
    public void WhatsAppPrompts_InspectDocument_DetectsWave2Rules()
    {
        var rules = new List<WhatsAppRuleOption>
        {
            new("MX-REPSE-FOLIO", "Registro REPSE", RuleSubjectScope.ContractorOrg, true, RulePeriodicity.FixedOrAnnual, false),
            new("CO-PILA-MENSUAL", "Planilla PILA", RuleSubjectScope.ContractorOrg, false, RulePeriodicity.MonthlyRolling, true),
            new("PE-SCTR-SALUD", "Póliza SCTR", RuleSubjectScope.ContractorOrg, false, RulePeriodicity.MonthlyRolling, true)
        };

        var hint = WhatsAppPrompts.InspectDocument(
            "Registro REPSE STPS REPSE-88210 Periodo: 03/2026"u8.ToArray(),
            "text/plain",
            rules);

        Assert.That(hint.MatchedRule?.RuleCode, Is.EqualTo("MX-REPSE-FOLIO"));
        Assert.That(hint.BillingPeriod, Is.EqualTo("2026-03"));
    }
}
