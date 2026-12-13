using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Domain.GatePass;

public sealed record LatamCountryRuleTemplate(
    string RuleCode,
    string DisplayName,
    RuleSubjectScope AppliesTo,
    bool RequiresExpiryDate,
    int WarningDaysBeforeExpiry,
    bool Mandatory,
    RulePeriodicity Periodicity = RulePeriodicity.FixedOrAnnual,
    int DueDayOfMonth = 15,
    int GraceDays = 5);

public sealed record LatamCountryProfileTemplate(
    string Code,
    string Name,
    string Description,
    IReadOnlyList<LatamCountryRuleTemplate> Rules);

public sealed record LatamCountryPack(
    string CountryCode,
    string CountryName,
    string Wave,
    bool IsBeachhead,
    string DefaultLanguage,
    string DefaultTimeZoneId,
    string TaxIdLabel,
    string LegalBasisSummary,
    IReadOnlyList<LatamCountryProfileTemplate> Profiles);

public sealed record CountryPackProvisionResult(
    string TenantId,
    string CountryCode,
    string CountryName,
    int ProfilesCreated,
    int ProfilesSkipped,
    int RulesAdded,
    IReadOnlyList<string> ProfileCodes);

public static class LatamCountryPackCatalog
{
    private static readonly IReadOnlyList<LatamCountryPack> Packs =
    [
        // Wave 1 Beachhead: Argentina & Chile first
        new LatamCountryPack(
            CountryCode: "AR",
            CountryName: "Argentina",
            Wave: "Wave 1 (Southern Cone Beachhead)",
            IsBeachhead: true,
            DefaultLanguage: "es",
            DefaultTimeZoneId: "America/Argentina/Buenos_Aires",
            TaxIdLabel: "CUIT / CUIL",
            LegalBasisSummary: "Ley 19.587, LCT Art. 30 (Responsabilidad Solidaria), SRT Res. 299/11 & ARCA F.931",
            Profiles:
            [
                new LatamCountryProfileTemplate(
                    "ar-base-entry",
                    "Ingreso General Contratistas (AR)",
                    "Requisitos legales obligatorios de ART, No Repetición, ARCA F.931 y EPP para ingreso a planta en Argentina.",
                    [
                        new("AR-ART-NOREP", "Póliza ART + Cláusula de No Repetición", RuleSubjectScope.ContractorOrg, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("AR-AFIP-F931", "ARCA/AFIP F.931 + Comprobante de Pago", RuleSubjectScope.ContractorOrg, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 15, GraceDays: 5),
                        new("AR-SVO-CERT", "Seguro de Vida Obligatorio (SVO)", RuleSubjectScope.ContractorOrg, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("AR-ART-NOMINA", "Nómina ART / Alta Temprana del Trabajador", RuleSubjectScope.Worker, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 10, GraceDays: 5),
                        new("AR-EPP-299", "Constancia de Entrega de EPP (Res. SRT 299/11)", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual)
                    ]),
                new LatamCountryProfileTemplate(
                    "ar-work-at-height",
                    "Trabajo en Altura > 2m (AR)",
                    "Habilitación médica y capacitación obligatoria para trabajos en altura según normativa SRT.",
                    [
                        new("AR-ALTURA-APTO", "Apto Médico para Trabajo en Altura", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("AR-ALTURA-CAP", "Certificado Capacitación Trabajo en Altura", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual)
                    ]),
                new LatamCountryProfileTemplate(
                    "ar-fleet-machinery",
                    "Vehículos y Maquinaria Pesada (AR)",
                    "Documentación habilitante para vehículos, autoelevadores, grúas y escaleras mecanizadas.",
                    [
                        new("AR-VTV-RTO", "VTV / RTO Vigente", RuleSubjectScope.Equipment, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("AR-SEG-AUTO", "Seguro Automotor / Maquinaria + No Repetición", RuleSubjectScope.Equipment, true, 30, true, RulePeriodicity.FixedOrAnnual)
                    ])
            ]),

        new LatamCountryPack(
            CountryCode: "CL",
            CountryName: "Chile",
            Wave: "Wave 1 (Southern Cone Beachhead)",
            IsBeachhead: true,
            DefaultLanguage: "es",
            DefaultTimeZoneId: "America/Santiago",
            TaxIdLabel: "RUT",
            LegalBasisSummary: "Ley 20.123 (Subcontratación), Dirección del Trabajo F30/F30-1, DS 44 & Ley Karin",
            Profiles:
            [
                new LatamCountryProfileTemplate(
                    "cl-subcontratacion",
                    "Ley de Subcontratación 20.123 (CL)",
                    "Cumplimiento laboral y previsional mensual (F30 / F30-1), Mutual y Derecho a Saber para faenas en Chile.",
                    [
                        new("CL-DT-F30", "Certificado F30 (Antecedentes Laborales DT)", RuleSubjectScope.ContractorOrg, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 12, GraceDays: 5),
                        new("CL-DT-F30-1", "Certificado F30-1 (Cumplimiento Previsional DT)", RuleSubjectScope.ContractorOrg, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 12, GraceDays: 5),
                        new("CL-MUTUAL-ADH", "Certificado Adhesión Mutual (ACHS / Mutual / IST)", RuleSubjectScope.ContractorOrg, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("CL-ODI-DAS", "Obligación de Informar / Derecho a Saber (DS 44)", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("CL-CONTRATO", "Contrato de Trabajo y Anexos Vigentes", RuleSubjectScope.Worker, false, 0, true, RulePeriodicity.OneTime)
                    ]),
                new LatamCountryProfileTemplate(
                    "cl-mineria-altura",
                    "Minería y Altura Física/Geográfica (CL)",
                    "Requisitos de salud ocupacional y acreditación minera para faenas de altura.",
                    [
                        new("CL-EXAM-ALTURA", "Examen Ocupacional Altura Física / Geográfica", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("CL-SERNAGEOMIN", "Acreditación Seguridad Minera / Faena", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual)
                    ]),
                new LatamCountryProfileTemplate(
                    "cl-equipos-flota",
                    "Equipos, Grúas y Vehículos (CL)",
                    "Revisión técnica y certificación operativa de maquinaria en faena.",
                    [
                        new("CL-REV-TECNICA", "Revisión Técnica y Permiso de Circulación", RuleSubjectScope.Equipment, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("CL-CERT-MAQ", "Certificación Operativa Maquinaria / Izaje", RuleSubjectScope.Equipment, true, 30, true, RulePeriodicity.FixedOrAnnual)
                    ])
            ]),

        // Wave 2: Mexico, Colombia, Peru
        new LatamCountryPack(
            CountryCode: "MX",
            CountryName: "México",
            Wave: "Wave 2 (Nearshoring & Andean)",
            IsBeachhead: false,
            DefaultLanguage: "es",
            DefaultTimeZoneId: "America/Mexico_City",
            TaxIdLabel: "RFC",
            LegalBasisSummary: "Reforma Subcontratación REPSE (STPS), SAT 32-D, IMSS SUA & NOM-009/029-STPS",
            Profiles:
            [
                new LatamCountryProfileTemplate(
                    "mx-repse-base",
                    "Cumplimiento REPSE & IMSS (MX)",
                    "Registro REPSE vigente, Opinión 32-D SAT/IMSS/INFONAVIT y pago mensual SUA.",
                    [
                        new("MX-REPSE-FOLIO", "Registro REPSE Vigente (STPS)", RuleSubjectScope.ContractorOrg, true, 45, true, RulePeriodicity.FixedOrAnnual),
                        new("MX-SAT-32D", "Opinión de Cumplimiento 32-D Positiva (SAT)", RuleSubjectScope.ContractorOrg, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 17, GraceDays: 5),
                        new("MX-IMSS-SUA", "Comprobante Pago Mensual IMSS / SUA", RuleSubjectScope.ContractorOrg, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 17, GraceDays: 5),
                        new("MX-DC3-NOM009", "Constancia DC-3 Trabajo en Alturas (NOM-009-STPS)", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual)
                    ])
            ]),

        new LatamCountryPack(
            CountryCode: "CO",
            CountryName: "Colombia",
            Wave: "Wave 2 (Nearshoring & Andean)",
            IsBeachhead: false,
            DefaultLanguage: "es",
            DefaultTimeZoneId: "America/Bogota",
            TaxIdLabel: "NIT",
            LegalBasisSummary: "SG-SST (Decreto 1072 / Res. 0312), ARL, PILA mensual & Res. 4272 Alturas",
            Profiles:
            [
                new LatamCountryProfileTemplate(
                    "co-sgsst-base",
                    "SG-SST, ARL y PILA (CO)",
                    "Afiliación ARL, evaluación anual SG-SST, planilla PILA mensual y certificación de alturas.",
                    [
                        new("CO-ARL-CERT", "Certificado Afiliación ARL Vigente", RuleSubjectScope.ContractorOrg, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("CO-PILA-MENSUAL", "Planilla PILA Pagada (Salud, Pensión y ARL)", RuleSubjectScope.ContractorOrg, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 15, GraceDays: 5),
                        new("CO-ALTURAS-4272", "Certificado Trabajo Seguro en Alturas (Res. 4272)", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual)
                    ])
            ]),

        new LatamCountryPack(
            CountryCode: "PE",
            CountryName: "Perú",
            Wave: "Wave 2 (Nearshoring & Andean)",
            IsBeachhead: false,
            DefaultLanguage: "es",
            DefaultTimeZoneId: "America/Lima",
            TaxIdLabel: "RUC",
            LegalBasisSummary: "Ley 29783 (SST / SUNAFIL), SCTR Salud + Pensión, PLAME & EMO",
            Profiles:
            [
                new LatamCountryProfileTemplate(
                    "pe-sst-sctr",
                    "SST & SCTR Alto Riesgo (PE)",
                    "Pólizas SCTR Salud y Pensión vigentes, PLAME SUNAT y Examen Médico Ocupacional.",
                    [
                        new("PE-SCTR-SALUD", "Póliza SCTR Salud + Comprobante", RuleSubjectScope.ContractorOrg, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 10, GraceDays: 5),
                        new("PE-SCTR-PENSION", "Póliza SCTR Pensión + Comprobante", RuleSubjectScope.ContractorOrg, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 10, GraceDays: 5),
                        new("PE-EMO-VIGENTE", "Examen Médico Ocupacional (EMO) Apto", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual)
                    ])
            ]),

        // Wave 3: Brazil
        new LatamCountryPack(
            CountryCode: "BR",
            CountryName: "Brasil",
            Wave: "Wave 3 (Brazil Mega-Market)",
            IsBeachhead: false,
            DefaultLanguage: "pt-BR",
            DefaultTimeZoneId: "America/Sao_Paulo",
            TaxIdLabel: "CNPJ / CPF",
            LegalBasisSummary: "CLT / Súmula 331 TST, eSocial (S-2210/2220/2240), NRs (01/07/10/35) & LGPD",
            Profiles:
            [
                new LatamCountryProfileTemplate(
                    "br-terceiros-esocial",
                    "Gestão de Terceiros & eSocial (BR)",
                    "CND, FGTS/INSS mensal, PGR (NR-01), PCMSO (NR-07), ASO e treinamentos NR-35.",
                    [
                        new("BR-CNPJ-CND", "Certidão Negativa de Débitos (Federal / Trabalhista)", RuleSubjectScope.ContractorOrg, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("BR-FGTS-INSS", "Guia FGTS / INSS + eSocial Mensal", RuleSubjectScope.ContractorOrg, false, 5, true, RulePeriodicity.MonthlyRolling, DueDayOfMonth: 15, GraceDays: 5),
                        new("BR-PGR-NR01", "PGR — Programa de Gerenciamento de Riscos (NR-01)", RuleSubjectScope.ContractorOrg, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("BR-ASO-NR07", "ASO — Atestado de Saúde Ocupacional (NR-07)", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual),
                        new("BR-NR35-CERT", "Certificado NR-35 Trabalho em Altura", RuleSubjectScope.Worker, true, 30, true, RulePeriodicity.FixedOrAnnual)
                    ])
            ])
    ];

    public static IReadOnlyList<LatamCountryPack> GetAll() => Packs;

    public static LatamCountryPack? FindByCountryCode(string? countryCode)
    {
        if (string.IsNullOrWhiteSpace(countryCode))
        {
            return null;
        }

        var code = countryCode.Trim().ToUpperInvariant();
        return Packs.FirstOrDefault(p => string.Equals(p.CountryCode, code, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class LatamCountryPackProvisioner(ISender sender, IGatePassReadStore readStore)
{
    public async Task<CountryPackProvisionResult> ProvisionAsync(
        string tenantId,
        string countryCode,
        TenantActorContext actor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);

        var pack = LatamCountryPackCatalog.FindByCountryCode(countryCode)
            ?? throw Infrastructure.Domain.DomainError.Named(
                "unknown-country-pack",
                "Unknown LATAM country pack '{0}'. Supported: AR, CL, MX, CO, PE, BR.",
                countryCode);

        var normTenant = SlugNormalizer.Normalize(tenantId);
        var existingProfiles = await readStore.GetProfilesAsync(normTenant, ct).ConfigureAwait(false);
        var existingByCode = existingProfiles.ToDictionary(p => p.Code, StringComparer.OrdinalIgnoreCase);

        var profilesCreated = 0;
        var profilesSkipped = 0;
        var rulesAdded = 0;
        var resultingCodes = new List<string>(pack.Profiles.Count);

        foreach (var profileTpl in pack.Profiles)
        {
            resultingCodes.Add(profileTpl.Code);
            if (existingByCode.ContainsKey(profileTpl.Code))
            {
                profilesSkipped++;
                continue;
            }

            var profileId = Guid.NewGuid();
            await sender.SendAsync(
                new CreateComplianceProfileCommand(profileId, normTenant, profileTpl.Code, profileTpl.Name, profileTpl.Description, actor),
                ct).ConfigureAwait(false);
            profilesCreated++;

            var expectedVersion = 0;
            foreach (var rule in profileTpl.Rules)
            {
                await sender.SendAsync(
                    new AddComplianceRuleCommand(
                        profileId,
                        normTenant,
                        expectedVersion,
                        rule.RuleCode,
                        rule.DisplayName,
                        rule.AppliesTo,
                        rule.RequiresExpiryDate,
                        rule.WarningDaysBeforeExpiry,
                        rule.Mandatory,
                        actor,
                        rule.Periodicity,
                        rule.DueDayOfMonth,
                        rule.GraceDays),
                    ct).ConfigureAwait(false);
                expectedVersion++;
                rulesAdded++;
            }
        }

        return new CountryPackProvisionResult(
            normTenant,
            pack.CountryCode,
            pack.CountryName,
            profilesCreated,
            profilesSkipped,
            rulesAdded,
            resultingCodes);
    }
}
