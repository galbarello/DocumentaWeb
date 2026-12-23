# Dynamic Feature Packaging & Entitlements Guide

> **Implementation:** [`Documenta.Domain/GatePass/TenantEntitlements.cs`](../../Documenta.Domain/GatePass/TenantEntitlements.cs) · [`Documenta.Web/EntitlementEndpoints.cs`](../../Documenta.Web/EntitlementEndpoints.cs) · [ADR-0030](../adr/0030-dynamic-feature-packaging-and-entitlements.md)

Documenta GatePass separates **commercial packaging** (plans, add-on SKUs, pilot expiries, and promotional overrides) from **application code and security enforcement**. Application endpoints and services only check atomic `EntitlementFeature` flags and numeric `QuotaLimits` via `IEntitlementEvaluator` — never hardcoded plan names.

---

## 1. How Entitlements Resolve at Runtime (4-Layer Model)

```
1. Base Plan SKU (from gp_package_catalog: shadow-pilot | starter | growth | enterprise)
   + 2. Active Add-On SKUs (additive numeric quotas + unioned EntitlementFeature flags)
   + 3. FeatureOverrides (EnabledFeatureOverrides / DisabledFeatureOverrides)
   + 4. QuotaOverrides + Time-Bounded PilotExpiresAtUtc
   ─────────────────────────────────────────────────────────────────────────────────────
   = EffectiveTenantEntitlements (cached 30s in memory, invalidated immediately on write)
```

- **Storage Collections (MongoDB 8.0 + InMemory equivalents):**
  - `gp_package_catalog` (`IPackageCatalogStore`): Seeded on startup from `DefaultPackageCatalog.All` and hot-editable by `PlatformAdmin`.
  - `gp_entitlements` (`ITenantEntitlementStore`): Per-tenant plan assignment, attached add-ons, overrides, and `PilotExpiresAtUtc`. Tenants without an explicit assignment fall back to `Entitlements:DefaultPlanSku` (defaults to `growth` for dev/demo parity).
  - `gp_usage_monthly` (`ITenantUsageMeter`): Atomic monthly counters `(TenantId, Period "yyyy-MM")` for `WhatsAppConvs` and `ManagedOcrDocs`.

---

## 2. Default Commercial Tiers & Add-On SKUs

### Base Plans (`PackageKind.Plan`)

| SKU | Display Name | Monthly (USD) | Sites | Active Subjects | Managed OCR Docs/mo | WhatsApp Convs/mo | Pilot TTL |
|---|---|---:|---:|---:|---:|---:|---:|
| `shadow-pilot` | 30-Day Shadow-Mode Pilot | `\$0` | `1` | `25` | `100` | `200` | `30d` |
| `starter` | Starter | `\$199` | `1` | `150` | `0` *(Tier-0 / BYOAI)* | `0` | — |
| `growth` | Growth | `\$499` | `5` | `750` | `2,500` | `1,500` | — |
| `enterprise` | Enterprise / Self-Hosted | `\$1,500+` | `-1` *(Unlimited)* | `-1` *(Unlimited)* | `-1` *(Unlimited)* | `5,000` | — |

### Attachable Add-On SKUs (`PackageKind.AddOn`)

| SKU | Display Name | Monthly (USD) | Unlocked Capabilities | Additive Quotas |
|---|---|---:|---|---|
| `addon-managed-ocr-500` | Managed Gemini Flash OCR (+500 docs/mo) | `\$99` | `ManagedOcr` | `+500` OCR docs/mo |
| `addon-whatsapp-500` | WhatsApp Intake + 72h Waiver (+500 convs/mo) | `\$49` | `WhatsAppIntakeAndWaiver` | `+500` WhatsApp convs/mo |
| `addon-erp-clearance` | ERP Payment Clearance & Legal Audit Pack | `\$79` | `MonthlyComplianceAndErpClearance`, `WebhooksAndLegalAuditPack` | `—` |
| `addon-pii-link-only` | Sensitive PII Link-Only Compliance Mode | `\$49` | `SensitivePiiLinkOnly` | `—` |

---

## 3. Atomic Capabilities & Enforcement Points

| `EntitlementFeature` | What It Controls | Where Enforced in Code | Behavior When Disabled / Exceeded |
|---|---|---|---|
| `CoreGatePassQr` | Offline ES256 QR, Live Muster, Checklists, 1 Country Pack | Always enabled on all plans | — |
| `TierZeroStatutoryOcr` | Deterministic local `PdfPig` + `StatutoryClauseAnalyzer` (`\$0` tokens) | Always enabled on all plans | — |
| `ByoaiCustomKey` | Tenant-supplied Gemini / OpenAI / Anthropic / Ollama | `CredentialPreVerificationCoordinator` | Uses `Tier-0` or `ManagedOcr` if enabled |
| `ManagedOcr` | Platform-funded Gemini Flash OCR fallback | `TenantAiConfigService` + `CredentialPreVerificationCoordinator` | **Graceful degradation:** overflows cleanly to `Tier-0` (`entitlement-ocr-cap-tier0`) |
| `WhatsAppIntakeAndWaiver` | Conversational WhatsApp media intake + 1-tap `<= 72h` waiver | `WhatsAppIngestService` (`TryConsumeWhatsAppConvAsync`) | Replies in `es`/`pt`/`en` with encrypted portal upload link (`rejected-entitlement-quota`) |
| `SensitivePiiLinkOnly` | `EMO` / `F.931` / `F30-1` Link-Only & Air-Gap WhatsApp rules | `PrivacyPolicyEndpoints` (`PUT /privacy-policy`) | Localized `400` (`error.entitlement-feature-disabled`) |
| `MonthlyComplianceAndErpClearance` | Monthly rolling clearance, `/payment-clearance`, Tango/Softland CSVs | `LatamEndpoints` | Localized `400` (`error.entitlement-feature-disabled`) |
| `WebhooksAndLegalAuditPack` | HMAC webhooks + 1-click `/exports/legal-audit-pack.zip` | `CommercialEndpoints` | Localized `400` (`error.entitlement-feature-disabled`) |
| `MultiCountryPacks` | Provisioning `> 1` LATAM Country Pack on the same tenant | `LatamEndpoints` (`POST /country-packs/{cc}/provision`) | Localized `400` (`error.entitlement-feature-disabled`) |
| `SsoOidc` | Entra ID / Okta / Keycloak OpenID Connect SSO | Enterprise tier | `Enterprise` only |
| `EnterpriseInfraAndEscrow` | Air-gap Docker/K8s, Turnstile relays, Source-Code Escrow | Enterprise tier | `Enterprise` only |

> [!IMPORTANT]
> **Non-Blocking Safety Invariant:** Expired pilots (`PilotExpiresAtUtc`) and subject/WhatsApp quota caps **only** block *new* onboarding, *new* WhatsApp media intake, or gated commercial features. They **never** block gate-exit scans, emergency muster lists, or SHA-256 audit `.zip` exports of existing records.

---

## 4. How to Package & Repackage Features Dynamically (Zero Redeploy)

### A. Inspect Current Catalog & Tenant Usage
```bash
# List all base plans and add-on SKUs:
curl -H "Authorization: Bearer $PLATFORM_ADMIN_JWT" \
  https://your-host/api/v1/admin/packages

# Inspect a tenant's resolved entitlements + current month usage:
curl -H "Authorization: Bearer $TENANT_TOKEN" \
  https://your-host/api/v1/tenants/acme-plant/entitlements
```

### B. Attach an Add-On Bundle to a Tenant (e.g., `Starter + Managed OCR + ERP`)
```bash
curl -X PUT -H "Authorization: Bearer $PLATFORM_ADMIN_JWT" \
  -H "Content-Type: application/json" \
  -d '{
    "planSku": "starter",
    "addOnSkus": ["addon-managed-ocr-500", "addon-erp-clearance"]
  }' \
  https://your-host/api/v1/tenants/acme-plant/entitlements
```
This gives the tenant `150` active subjects, `500` Managed OCR docs/month, and ERP Payment Clearance (`\$199 + \$99 + \$79 = \$377/mo`) without upgrading them to 5 sites.

### C. Rebundle a Plan Globally in Response to Market Movements
Example: move `SensitivePiiLinkOnly` into `Starter` for all `Starter` customers in Chile/Argentina — **no code change or redeploy required**:
```bash
curl -X PUT -H "Authorization: Bearer $PLATFORM_ADMIN_JWT" \
  -H "Content-Type: application/json" \
  -d '{
    "kind": 0,
    "displayName": "Starter",
    "monthlyPriceUsd": 199,
    "features": [0, 1, 2, 5],
    "quotas": { "maxSites": 1, "maxActiveSubjects": 150, "maxMonthlyOcrDocs": 0, "maxMonthlyWhatsAppConvs": 0 },
    "isActive": true
  }' \
  https://your-host/api/v1/admin/packages/starter
```
`EntitlementEvaluator.InvalidateAll()` runs automatically on write, so every node picks up the updated package within milliseconds.

### D. Custom Broker Pilot or Enterprise Deal Overrides
Grant a Neuquén broker a 45-day pilot with `50` subjects and `300` WhatsApp conversations:
```bash
curl -X PUT -H "Authorization: Bearer $PLATFORM_ADMIN_JWT" \
  -H "Content-Type: application/json" \
  -d '{
    "planSku": "shadow-pilot",
    "addOnSkus": [],
    "quotaOverrides": { "maxSites": 1, "maxActiveSubjects": 50, "maxMonthlyOcrDocs": 150, "maxMonthlyWhatsAppConvs": 300 },
    "pilotExpiresAtUtc": "2027-02-06T00:00:00Z"
  }' \
  https://your-host/api/v1/tenants/neuquen-pilot-01/entitlements
```

---

## 5. Security & Governance Guarantees

1. **Zero Privilege Escalation:** Only `PlatformAdmin` actors can call `PUT /api/v1/admin/packages/{sku}` or `PUT /api/v1/tenants/{tenantId}/entitlements` (non-`PlatformAdmin` callers receive `400/403` `forbidden-entitlement-admin`). `HostAdmin` and `ContractorAdmin` have read-only visibility via `GET /tenants/{tenantId}/entitlements`.
2. **RBAC Remains Independent:** Entitlements *narrow* what a tenant's commercial plan permits; they never grant RBAC roles (`HostAdmin` four-eyes control, `GateController` site isolation, and `TenantAuthorizationGuard` remain enforced unconditionally).
3. **Observability:** Every feature, quota, or pilot-expiry denial increments the `documenta.entitlement.denials` OpenTelemetry counter tagged with `kind`, `feature`, or `quota`.
