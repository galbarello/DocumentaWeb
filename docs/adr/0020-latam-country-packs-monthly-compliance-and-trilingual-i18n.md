# ADR-0020: LATAM Country Compliance Packs, Monthly Rolling Engine, Payment-Clearance API & Trilingual i18n

- **Status:** Accepted
- **Date:** 2026-12-13
- **Deciders:** Engineering & Product Architecture

---

## Context

To compete across the Latin American contractor-compliance and site-access market (starting with the **Argentina + Chile** Southern Cone beachhead and expanding to Mexico, Colombia, Peru, and Brazil), DocumentaWeb must handle three structural requirements absent from generic annual-expiry document systems:

1. **Statutory Monthly Rolling Compliance:** Across LATAM, joint-liability labor statutes (*Ley de Contrato de Trabajo Art. 30* in Argentina, *Ley 20.123* in Chile, *REPSE / IMSS SUA* in Mexico, *PILA* in Colombia, *SCTR* in Peru, *FGTS / eSocial* in Brazil) require contractors to prove **monthly social-security and payroll compliance** (`YYYY-MM` billing periods) rather than annual certificates alone, with fixed statutory due dates and configurable grace windows.
2. **Invoice Payment-Clearance Gate:** In Chile (*F30* / *F30-1* under *Ley 20.123*) and Argentina (*ARCA F.931* + *ART No Repetición*), host companies must hold Accounts Payable invoice release if a contractor's monthly statutory filings are incomplete, to avoid joint employer liability.
3. **Regional Identity Validation, Localization & Solopreneur Delivery:** Contractors and host admins across LATAM use national tax/personal IDs with mathematical check digits (`CUIT/CUIL`, `RUT`, `CNPJ/CPF`, `RFC`, `NIT`, `RUC`), operate in Spanish and Brazilian Portuguese (`pt-BR`) in addition to English, and expect 1-click country statutory templates rather than blank rule builders.

---

## Decision

We implement **LATAM Phase L1** across Infrastructure, Domain, Web, and Documentation while preserving 100% backwards compatibility with existing event streams and MongoDB documents:

1. **Mathematical LATAM Tax/Personal ID Validators (`Documenta.Infrastructure/Localization/LatamTaxIdValidator.cs`):**
   - Pure, zero-dependency check-digit validators and canonical formatters for `AR` (`CUIT/CUIL` mod-11), `CL` (`RUT` mod-11 with `K`), `BR` (`CPF` 11-digit & `CNPJ` 14-digit dual mod-11), `MX` (`RFC` Persona Moral/Física + `YYMMDD` date validation), `CO` (`NIT` DIAN prime weights), and `PE` (`RUC` prefix `10/15/17/20` + mod-11).
   - Exposed via `POST /api/v1/latam/validate-tax-id`.

2. **Monthly Rolling Period Compliance Engine (`Documenta.Domain/GatePass/`):**
   - Added `RulePeriodicity` (`FixedOrAnnual = 0`, `OneTime = 1`, `MonthlyRolling = 2`), `DueDayOfMonth` (1–28, default 15), and `GraceDays` (0–31, default 5) to `ComplianceRuleDefinition`, `AddComplianceRuleCommand`, `ComplianceRuleAddedEvent`, and read-model projections (with `[BsonIgnoreExtraElements]` and defaults for existing events/documents).
   - Added optional `BillingPeriod` (`YYYY-MM`, strictly validated via regex in `ComplianceCredentialAggregate.Submit`) to `SubmitCredentialCommand`, `CredentialSubmittedEvent`, and credential views.
   - Added `ClearanceEvaluator.Monthly.cs`: evaluates `MonthlyRolling` rules against `requiredPeriod = asOfUtc.AddMonths(-1)`, transitioning cleanly through `Cleared` (current period approved) → `ExpiringSoon` (prior period approved within due date or grace period) → `Denied` (overdue past cutoff), while honoring active `TemporaryWaiver` overrides.

3. **ERP / AP Invoice Payment-Clearance API (`PaymentClearanceEvaluator` & `LatamEndpoints`):**
   - Added `PaymentClearanceEvaluator.EvaluateAsync(tenantId, contractorOrgId, billingPeriod?, asOfUtc?)` returning `PaymentClearanceDecision` (`Status: "CLEARED" | "HOLD"`, per-rule audit details, and `BlockingReasons`).
   - Exposed via `GET /api/v1/tenants/{tenantId}/contractors/{contractorOrgId}/payment-clearance?period=YYYY-MM` with strict tenant + cross-org isolation.

4. **LATAM Country Compliance Packs (`LatamCountryPackCatalog` & `LatamCountryPackProvisioner`):**
   - Shipped 6 statutory packs (`AR` and `CL` flagged `IsBeachhead = true` for Wave 1, plus `MX`, `CO`, `PE`, `BR`).
   - `LatamCountryPackProvisioner` provisions profiles and rules idempotently via CQRS commands, skipping existing profile codes.
   - Exposed via `GET /api/v1/latam/country-packs`, `POST /api/v1/tenants/{tenantId}/country-packs/{countryCode}/provision`, and 1-click Wave 1 beachhead buttons in `HostProfiles.razor`.

5. **Trilingual UI Localization (`en` / `es` / `pt-BR`):**
   - Extended `UiLocalizer` to cycle `EN → ES → PT` (`pt-BR`) with locale prefix normalization (`es-AR`, `es-CL`, `pt`, etc.) and LATAM domain strings.

6. **Strategy & Solopreneur FinOps Documentation:**
   - Recorded the Pan-LATAM market strategy in `docs/strategy/latam-expansion-plan.md` and the Heavy-AI Solopreneur Operating Plan & OpEx model in `docs/finops/solopreneur-heavy-ai-operating-plan.md`.

---

## Alternatives Considered

- **Separate microservice for LATAM compliance / payment holds:** Rejected. Keeping monthly periodicity and payment clearance inside `Documenta.Domain` reuses the existing CQRS/event-sourced audit trail, four-eyes review workflow, tenant isolation, and high-throughput read-model caches without extra operational overhead (critical for a solopreneur-operated SaaS).
- **External third-party tax-ID validation APIs in Phase L1:** Rejected for Phase L1. Mathematical check-digit validation provides deterministic, sub-millisecond, zero-cost offline validation; live government API lookups (ARCA/AFIP, SII/DT, SAT, Receita Federal) are sequenced into Phase L2+ as optional connectors.
- **Replacing existing annual rules with monthly-only rules:** Rejected. Both annual/fixed expiry documents (e.g., ART policies, medical exams, vehicle inspections) and monthly filings (e.g., F.931, F30/F30-1, PILA, SUA) coexist inside the same compliance profiles.

---

## Consequences

- **Positive:**
  - Host companies in Argentina and Chile can onboard in under 2 minutes using 1-click Wave 1 statutory packs.
  - ERP/AP systems can automate invoice holds (`CLEARED` vs `HOLD`) directly from the same verified event-sourced compliance ledger used at the physical gate.
  - Zero breaking changes to persisted MongoDB documents, event streams, or existing API clients.
- **Trade-offs / Follow-ups:**
  - Statutory rule lists in `LatamCountryPackCatalog` represent baseline defaults and will evolve alongside Phase L2 Spanish/Portuguese AI document extraction prompts and WhatsApp contractor workflows.
  - Phase L2 will add live government registry connectors (ARCA/AFIP, Chile DT/SII, Mexico REPSE) and WhatsApp Business API contractor document upload.
