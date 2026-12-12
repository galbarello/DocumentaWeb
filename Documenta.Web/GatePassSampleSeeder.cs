using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;

namespace Documenta.Web;

public sealed class GatePassSampleSeeder(ISender sender, IGatePassReadStore readStore)
{
    public const string DefaultTenantId = "acme-plant";

    private static readonly TenantActorContext HostAdminActor = new(
        "alice",
        "Alice Chen",
        DefaultTenantId,
        ContractorOrgId: null,
        AssignedSiteId: null,
        AuthorizedTenantIds: [DefaultTenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext ReviewerActor = new(
        "bob",
        "Bob Martinez",
        DefaultTenantId,
        ContractorOrgId: null,
        AssignedSiteId: null,
        AuthorizedTenantIds: [DefaultTenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext ContractorActor = new(
        "contractor1",
        "Apex Safety Lead",
        TenantId: null,
        ContractorOrgId: "apex-contractors",
        AssignedSiteId: null,
        AuthorizedTenantIds: [DefaultTenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    public async Task SeedAsync(CancellationToken ct = default)
    {
        var existing = await readStore.GetProfilesAsync(DefaultTenantId, ct).ConfigureAwait(false);
        if (existing.Count > 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;

        // 1. Compliance Profiles & Rules
        var baseProfileId = Guid.NewGuid();
        await sender.SendAsync(new CreateComplianceProfileCommand(
            baseProfileId,
            DefaultTenantId,
            "base-entry",
            "General Site Entry",
            "Baseline insurance and government identity verification required for all personnel.",
            HostAdminActor), ct).ConfigureAwait(false);

        await sender.SendAsync(new AddComplianceRuleCommand(
            baseProfileId, DefaultTenantId, expectedVersion: 0,
            "GEN-LIABILITY-INS", "General Liability Insurance",
            RuleSubjectScope.ContractorOrg, requiresExpiryDate: true, warningDaysBeforeExpiry: 30, mandatory: true,
            HostAdminActor), ct).ConfigureAwait(false);

        await sender.SendAsync(new AddComplianceRuleCommand(
            baseProfileId, DefaultTenantId, expectedVersion: 1,
            "GOV-ID-CHECK", "Government ID Verification",
            RuleSubjectScope.Worker, requiresExpiryDate: false, warningDaysBeforeExpiry: 0, mandatory: true,
            HostAdminActor), ct).ConfigureAwait(false);

        var heightProfileId = Guid.NewGuid();
        await sender.SendAsync(new CreateComplianceProfileCommand(
            heightProfileId,
            DefaultTenantId,
            "work-at-height",
            "Work at Height (> 1.8m)",
            "Mandatory occupational risk insurance and certified height-work training.",
            HostAdminActor), ct).ConfigureAwait(false);

        await sender.SendAsync(new AddComplianceRuleCommand(
            heightProfileId, DefaultTenantId, expectedVersion: 0,
            "WORK-AT-HEIGHT-INS", "Work-at-Height Occupational Insurance",
            RuleSubjectScope.Worker, requiresExpiryDate: true, warningDaysBeforeExpiry: 30, mandatory: true,
            HostAdminActor), ct).ConfigureAwait(false);

        await sender.SendAsync(new AddComplianceRuleCommand(
            heightProfileId, DefaultTenantId, expectedVersion: 1,
            "HEIGHT-TRAINING-CERT", "Certified Work-at-Height Training",
            RuleSubjectScope.Worker, requiresExpiryDate: true, warningDaysBeforeExpiry: 30, mandatory: true,
            HostAdminActor), ct).ConfigureAwait(false);

        var ladderProfileId = Guid.NewGuid();
        await sender.SendAsync(new CreateComplianceProfileCommand(
            ladderProfileId,
            DefaultTenantId,
            "automated-ladder",
            "Automated Ladder Operations",
            "Operational certification and annual load test required for mechanized lifting equipment.",
            HostAdminActor), ct).ConfigureAwait(false);

        await sender.SendAsync(new AddComplianceRuleCommand(
            ladderProfileId, DefaultTenantId, expectedVersion: 0,
            "LADDER-OPS-CERT", "Automated Ladder Operational Certification",
            RuleSubjectScope.Equipment, requiresExpiryDate: true, warningDaysBeforeExpiry: 30, mandatory: true,
            HostAdminActor), ct).ConfigureAwait(false);

        await sender.SendAsync(new AddComplianceRuleCommand(
            ladderProfileId, DefaultTenantId, expectedVersion: 1,
            "ANNUAL-LOAD-TEST", "Annual Hydraulic & Load Test Certificate",
            RuleSubjectScope.Equipment, requiresExpiryDate: true, warningDaysBeforeExpiry: 30, mandatory: true,
            HostAdminActor), ct).ConfigureAwait(false);

        // 2. Contracting Company & Independent (Solo) Contractor
        var apexOrgId = Guid.NewGuid();
        await sender.SendAsync(new RegisterContractorOrgCommand(
            apexOrgId,
            DefaultTenantId,
            "apex-contractors",
            "Apex Industrial Services LLC",
            "TAX-30-71122334-9",
            isIndependent: false,
            ["plant-north", "plant-south"],
            now.AddDays(-30),
            now.AddDays(335),
            HostAdminActor), ct).ConfigureAwait(false);

        var soloOrgId = Guid.NewGuid();
        var soloWorkerId = Guid.NewGuid();
        await sender.SendAsync(new RegisterSoloContractorCommand(
            soloOrgId,
            soloWorkerId,
            DefaultTenantId,
            "solo-mendez",
            "Carlos Mendez (Independent)",
            "TAX-20-31445566-1",
            "ID-31445566",
            ["plant-north"],
            ["base-entry", "work-at-height"],
            now.AddDays(-7),
            now.AddDays(180),
            photoStorageKey: null,
            HostAdminActor), ct).ConfigureAwait(false);

        // 3. Workers & Automated Ladder under Apex Industrial Services
        var juanId = Guid.NewGuid();
        await sender.SendAsync(new RegisterWorkerCommand(
            juanId,
            DefaultTenantId,
            "apex-contractors",
            "Juan Perez",
            "ID-28990112",
            ["base-entry", "work-at-height"],
            photoStorageKey: null,
            ContractorActor), ct).ConfigureAwait(false);

        var mariaId = Guid.NewGuid();
        await sender.SendAsync(new RegisterWorkerCommand(
            mariaId,
            DefaultTenantId,
            "apex-contractors",
            "Maria Gomez",
            "ID-33114488",
            ["base-entry", "work-at-height"],
            photoStorageKey: null,
            ContractorActor), ct).ConfigureAwait(false);

        var ladderId = Guid.NewGuid();
        await sender.SendAsync(new RegisterEquipmentCommand(
            ladderId,
            DefaultTenantId,
            "apex-contractors",
            "Automated Ladder",
            "SN-LAD-4200",
            "Automated Ladder #L-42",
            ["automated-ladder"],
            ContractorActor), ct).ConfigureAwait(false);

        // 4. Credentials: Company-level GL Insurance (inherited by all Apex workers & equipment)
        await SubmitAndApproveAsync(
            "apex-contractors", RuleSubjectScope.ContractorOrg, "apex-contractors",
            "GEN-LIABILITY-INS", "apex-gl-2026.pdf", "POL-GL-9901",
            now.AddDays(-15), now.AddDays(180), ct).ConfigureAwait(false);

        // Juan Perez: fully cleared (all approved)
        await SubmitAndApproveAsync(
            "apex-contractors", RuleSubjectScope.Worker, juanId.ToString(),
            "GOV-ID-CHECK", "juan-gov-id.pdf", "ID-28990112",
            now.AddDays(-10), expiresAtUtc: null, ct).ConfigureAwait(false);
        await SubmitAndApproveAsync(
            "apex-contractors", RuleSubjectScope.Worker, juanId.ToString(),
            "WORK-AT-HEIGHT-INS", "juan-height-ins.pdf", "POL-WH-4410",
            now.AddDays(-10), now.AddDays(120), ct).ConfigureAwait(false);
        await SubmitAndApproveAsync(
            "apex-contractors", RuleSubjectScope.Worker, juanId.ToString(),
            "HEIGHT-TRAINING-CERT", "juan-height-training.pdf", "CERT-HT-2026",
            now.AddDays(-10), now.AddDays(240), ct).ConfigureAwait(false);

        // Maria Gomez: Gov ID & Training approved, Height Insurance pending Host Compliance review
        await SubmitAndApproveAsync(
            "apex-contractors", RuleSubjectScope.Worker, mariaId.ToString(),
            "GOV-ID-CHECK", "maria-gov-id.pdf", "ID-33114488",
            now.AddDays(-5), expiresAtUtc: null, ct).ConfigureAwait(false);
        await SubmitAndApproveAsync(
            "apex-contractors", RuleSubjectScope.Worker, mariaId.ToString(),
            "HEIGHT-TRAINING-CERT", "maria-height-training.pdf", "CERT-HT-2099",
            now.AddDays(-5), now.AddDays(200), ct).ConfigureAwait(false);
        await sender.SendAsync(new SubmitCredentialCommand(
            Guid.NewGuid(),
            DefaultTenantId,
            "apex-contractors",
            RuleSubjectScope.Worker,
            mariaId.ToString(),
            "WORK-AT-HEIGHT-INS",
            $"tenants/{DefaultTenantId}/evidence/seed/maria-height-ins.pdf",
            "0000000000000000000000000000000000000000000000000000000000000001",
            "maria-height-ins.pdf",
            "application/pdf",
            "POL-WH-5512",
            now.AddDays(-1),
            now.AddDays(90),
            ContractorActor), ct).ConfigureAwait(false);

        // Automated Ladder #L-42: Operational Cert approved (expiring in 18 days -> ExpiringSoon warning!) + Load Test approved
        await SubmitAndApproveAsync(
            "apex-contractors", RuleSubjectScope.Equipment, ladderId.ToString(),
            "LADDER-OPS-CERT", "ladder-l42-ops.pdf", "CERT-LAD-42",
            now.AddDays(-340), now.AddDays(18), ct).ConfigureAwait(false);
        await SubmitAndApproveAsync(
            "apex-contractors", RuleSubjectScope.Equipment, ladderId.ToString(),
            "ANNUAL-LOAD-TEST", "ladder-l42-loadtest.pdf", "LT-2026-042",
            now.AddDays(-60), now.AddDays(305), ct).ConfigureAwait(false);
    }

    private async Task SubmitAndApproveAsync(
        string contractorOrgId,
        RuleSubjectScope scope,
        string subjectId,
        string ruleCode,
        string fileName,
        string policyNumber,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset? expiresAtUtc,
        CancellationToken ct)
    {
        var credId = Guid.NewGuid();
        await sender.SendAsync(new SubmitCredentialCommand(
            credId,
            DefaultTenantId,
            contractorOrgId,
            scope,
            subjectId,
            ruleCode,
            $"tenants/{DefaultTenantId}/evidence/seed/{fileName}",
            "0000000000000000000000000000000000000000000000000000000000000000",
            fileName,
            "application/pdf",
            policyNumber,
            issuedAtUtc,
            expiresAtUtc,
            ContractorActor), ct).ConfigureAwait(false);

        await sender.SendAsync(new ApproveCredentialCommand(
            credId,
            DefaultTenantId,
            expectedVersion: 0,
            expiresAtUtc,
            "Verified during GatePass demo seed",
            ReviewerActor), ct).ConfigureAwait(false);
    }
}
