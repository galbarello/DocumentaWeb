# ADR-0030: Dynamic Feature Packaging & Entitlement Engine

- **Status:** Accepted
- **Date:** 2026-12-23
- **Deciders:** DocumentaWeb Engineering & Product Strategy (MiroFish v2 Step 1)
- **Related:** [ADR-0009](0009-multitenant-auth-jwt-and-s3-storage.md), [ADR-0021](0021-ai-and-factory-token-expenditure-optimization.md), [ADR-0029](0029-whatsapp-emergency-waiver-escalation.md), [MiroFish Market Analysis](../strategy/mirofish-market-analysis.md)

---

## Context

Documenta GatePass operates across 4 commercial tiers (`ShadowPilot` 30-day gated trial, `Starter` `\$199/mo`, `Growth` `\$499/mo`, `Enterprise` `\$1,500+/mo`) plus optional add-on packs (Managed OCR, WhatsApp + 72h Waiver, ERP Payment Clearance, Sensitive PII Link-Only). Hardcoding plan names (`if (plan == Growth)`) into endpoints or Razor pages couples commercial packaging to code deployments and risks privilege escalation or OpEx blowup if pilot caps (`<= 25` contractors, `200` WhatsApp conv/mo) are not enforced in runtime code.

## Decision

We decouple **commercial packaging** from **application capability checks** via a 4-layer dynamic entitlement engine (`Documenta.Domain/GatePass/TenantEntitlements.cs`, `Documenta.Web/EntitlementEndpoints.cs`):

1. **Code Checks Capabilities & Quotas Only (`IEntitlementEvaluator`):**
   - Endpoints and services check atomic `EntitlementFeature` flags (`CoreGatePassQr`, `TierZeroStatutoryOcr`, `ByoaiCustomKey`, `ManagedOcr`, `WhatsAppIntakeAndWaiver`, `SensitivePiiLinkOnly`, `MonthlyComplianceAndErpClearance`, `WebhooksAndLegalAuditPack`, `MultiCountryPacks`, `SsoOidc`, `EnterpriseInfraAndEscrow`) and `QuotaLimits` (`MaxSites`, `MaxActiveSubjects`, `MaxMonthlyOcrDocs`, `MaxMonthlyWhatsAppConvs`, `PilotExpiresAtUtc`).
2. **Dynamic Package Catalog (`IPackageCatalogStore` / `gp_package_catalog`):**
   - Seeded with `shadow-pilot`, `starter`, `growth`, `enterprise`, and add-on SKUs (`addon-managed-ocr-500`, `addon-whatsapp-500`, `addon-erp-clearance`, `addon-pii-link-only`).
   - `PlatformAdmin` can update package definitions at runtime via `PUT /api/v1/admin/packages/{sku}` (with immediate cache invalidation) to rebundle features or launch regional promos with zero code redeploy.
3. **4-Layer Resolution & Metering (`gp_entitlements`, `gp_usage_monthly`):**
   - Resolves `Base Plan SKU + Active Add-On SKUs + Time-Bounded Pilot/Promo + Per-Tenant Overrides` with a 30-second cache.
   - `PUT /api/v1/tenants/{tenantId}/entitlements` is strictly restricted to `PlatformAdmin` (`HostAdmin` and `ContractorAdmin` have read-only access via `GET`), preventing self-upgrade privilege escalation.
4. **Graceful Degradation & Non-Blocking Audit:**
   - Reaching `MaxMonthlyOcrDocs` degrades cleanly to deterministic `Tier-0` (`StatutoryClauseAnalyzer`, `OptimizationApplied = "entitlement-ocr-cap-tier0"`) rather than failing credential submission.
   - Reaching `MaxMonthlyWhatsAppConvs` or `PilotExpiresAtUtc` blocks *new* WhatsApp/onboarding intake with localized `DomainError` messages while never blocking gate-exit scans or SHA-256 audit exports.

## Alternatives Considered

- **Hardcoded `PlanTier` enum switches across endpoints:** Rejected — requires a code release for every pricing/packaging experiment and cannot represent `Starter + Add-On` bundles.
- **External SaaS feature-flag vendor (LaunchDarkly/Stripe Entitlements):** Rejected — breaks 100% air-gapped Docker/K8s enterprise deployments and adds recurring vendor OpEx.

## Consequences

- **Positive:** Enables zero-redeploy packaging agility, hard-caps Shadow-Mode Pilot COGS (`<= \$7.75/pilot`), and cleanly gates the upcoming **Wave 1 Deal-Closer Pack** (Managed Gemini Flash OCR, Tango/Softland CSV AP exports, and `/legal-audit-pack`).
- **Neutral:** Adds 3 MongoDB collections (`gp_package_catalog`, `gp_entitlements`, `gp_usage_monthly`).
