# ADR-0034: LATAM Phase L3 — Wave 2 Expansion (Mexico, Colombia & Peru)

- **Status:** Accepted
- **Date:** 2026-12-23
- **Deciders:** DocumentaWeb Engineering & Architecture
- **Related:** [ADR-0020](0020-latam-country-packs-monthly-compliance-and-trilingual-i18n.md), [ADR-0022](0022-latam-phase-l2-southern-cone-clause-registry-whatsapp.md), [ADR-0031](0031-gtm-wave1-deal-closer-pack.md)

---

## Context

Following Wave 1 beachhead delivery in Argentina (`AR`) and Chile (`CL`), Wave 2 expansion targets industrial nearshoring and Andean markets (**Mexico `MX`**, **Colombia `CO`**, and **Peru `PE`**), plus enterprise Accounts Payable (AP) ERP integrations (`SAP S/4HANA / ECC` and `TOTVS Protheus`) alongside `Tango Gestión` and `Softland`.

## Decision

1. **Wave 2 Statutory Clause Analyzers (`StatutoryClauseAnalyzer` & `WhatsAppPrompts`):**
   - **Mexico (`MX`):** Extracts and validates `RFC` tax IDs, detects `REPSE` (`STPS`), `SAT-32D` (`sentido positivo`), `IMSS-SUA`, and `DC-3` (`NOM-009-STPS`), and flags missing `REPSE` folios or non-positive `32-D` opinions.
   - **Colombia (`CO`):** Extracts and validates `NIT` tax IDs, detects `ARL`, `PILA`, and `ALTURAS-4272` (`Res. 4272`), and flags unpaid/draft `PILA` filings.
   - **Peru (`PE`):** Extracts and validates `RUC` tax IDs, detects `SCTR`, `PLAME` / `T-Registro`, and `EMO`, and flags missing `APTO` fitness verdicts on `EMO` certificates.
2. **Government Registry Connectors (`LatamL2ServiceExtensions`):**
   - Expands `IGovernmentRegistryValidator` registration to `["AR", "CL", "MX", "CO", "PE"]`, wiring `SAT` (`MX`), `DIAN` (`CO`), and `SUNAT` (`PE`) to configurable `Registry:{CC}:Endpoint` HTTP adapters with deterministic `OfflineRegistryValidator` checksum fallback.
3. **SAP & TOTVS AP Payment-Clearance Exports (`ApErpExportBuilder` & `LatamEndpoints`):**
   - Adds `sap` (`ZLSPR` payment block `"A"`) and `totvs` (`BLOQUEIO` `"S"`/`"N"`) templates to `GET /api/v1/tenants/{tenantId}/exports/ap-clearance.csv`.
   - Adds `GET /api/v1/tenants/{tenantId}/exports/ap-clearance.json` for direct REST AP integration across `sap`, `totvs`, `tango`, and `softland`.
4. **Verification:**
   - Covered by `Documenta.Tests/LatamPhaseL3Tests.cs` and auto-discovered E2E suite `e2e/phases/phase_12_latam_l3_mx_co_pe.py`.

## Consequences

- **Positive:** Unlocks zero-token pre-verification and turnkey ERP payment-hold integrations for nearshoring plants in Mexico and mining/energy operators in Colombia and Peru.
- **Neutral:** Reuses existing `IGovernmentRegistryValidator`, `StatutoryClauseAnalyzer`, and `PaymentClearanceEvaluator` seams with zero breaking API changes.
