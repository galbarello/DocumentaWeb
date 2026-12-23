# ADR-0031: Wave 1 Deal-Closer Pack — Managed Gemini Flash OCR, Tango/Softland AP Exports & Legal Audit Pack

- **Status:** Accepted
- **Date:** 2026-12-23
- **Deciders:** DocumentaWeb Engineering & Product Strategy (MiroFish v2 Step 2)
- **Related:** [ADR-0021](0021-ai-and-factory-token-expenditure-optimization.md), [ADR-0029](0029-whatsapp-emergency-waiver-escalation.md), [ADR-0030](0030-dynamic-feature-packaging-and-entitlements.md), [MiroFish Market Analysis](../strategy/mirofish-market-analysis.md)

---

## Context

Our MiroFish v2 re-simulation identified three remaining product friction points blocking mid-market AR/CL deal closure on `\$499/mo` Growth and 30-day Shadow-Mode Pilots:
1. Non-IT industrial plants reject provisioning their own Google AI / OpenAI API keys on Growth/Pilot tiers.
2. Finance teams want turnkey **Tango Gestión** (`AR`) and **Softland** (`CL`) CSV AP-hold exports rather than building custom REST integrations on Day 1.
3. General Counsel needs a 1-click court-defensible **Legal Audit Pack** countering legacy BPO FUD around *Art. 30 LCT* / *Ley 20.123* and `<= 72h` WhatsApp waivers.

## Decision

1. **Zero-Config Managed Gemini Flash OCR Fallback (`AiPreVerificationOptions`, `TenantAiConfigService`):**
   - Added `PlatformManagedGeminiApiKey` + `PlatformManagedGeminiModel` (`gemini-2.5-flash`).
   - When a tenant has no BYOAI override, `LockToLocalOnly == false`, and the tenant's resolved entitlements include `EntitlementFeature.ManagedOcr` (`Growth`, `ShadowPilot`, or `Starter + addon-managed-ocr-500`), `TenantAiConfigService.ResolveEffectiveAsync` automatically routes OCR to platform-managed Gemini Flash, metered and capped by `ADR-0030` (`TryConsumeManagedOcrDocAsync` → `Tier-0` fallback).
2. **Tango Gestión & Softland CSV AP-Hold Exports (`ApErpExportBuilder.cs`, `LatamEndpoints.cs`):**
   - Added `GET /api/v1/tenants/{tenantId}/exports/ap-clearance.csv?template=tango|softland&period=yyyy-MM` (gated by `EntitlementFeature.MonthlyComplianceAndErpClearance`), with CSV formula-injection neutralization.
3. **1-Click Legal Audit Pack (`AuditExportService.BuildLegalAuditPackZipAsync`, `CommercialEndpoints.cs`):**
   - Added `GET /api/v1/tenants/{tenantId}/exports/legal-audit-pack.zip` (gated by `EntitlementFeature.WebhooksAndLegalAuditPack`), bundling `LEGAL_DEFENSE_COVER.md`, `waiver-escalations.json`, `payment-clearance-history.json`, and all SHA-256 hash-chained `audit-bundle.zip` artifacts under a unified `manifest.sha256`.

## Consequences

- **Positive:** Removes Day-1 BYOAI IT friction on Growth/Pilot, steals the Finance AP sticky layer from legacy BPOs, and arms legal buyers with verifiable SHA-256 Four-Eyes + `<= 72h` waiver proof.
