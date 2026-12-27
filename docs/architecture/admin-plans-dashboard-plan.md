# Implementation Plan: PlatformAdmin Plans, Pricing & Entitlements Dashboard (`/admin/plans`)

## Goal
Provide a `PlatformAdmin`-only Blazor Web App dashboard at `/admin/plans` to **CRUD commercial offerings** (base plans & add-on SKUs), **track active tenant subscriptions, monthly quota burn, and estimated MRR**, and **assign/override tenant entitlements** without `curl` or redeployments — reusing the existing 4-layer `ADR-0030` engine (`gp_package_catalog`, `gp_entitlements`, `gp_usage_monthly`).

---

## Architecture & Scope

### 1. Domain Store Completeness (`Documenta.Domain/GatePass/TenantEntitlements.cs`)
- Add `Task<bool> DeleteAsync(string sku, CancellationToken ct = default)` to `IPackageCatalogStore` (`InMemoryPackageCatalogStore` & `MongoPackageCatalogStore`):
  - Prevent deleting a SKU currently referenced as a base plan or add-on by any tenant assignment (`DomainError.Named("package-sku-in-use", ...)`), or allow archiving (`IsActive = false`) safely.
- Add `Task<IReadOnlyList<TenantEntitlementAssignment>> GetAllAsync(CancellationToken ct = default)` to `ITenantEntitlementStore` (`InMemoryTenantEntitlementStore` & `MongoTenantEntitlementStore`) so the dashboard can render a **Tenant Subscriptions & MRR** table.
- Add `DELETE /api/v1/admin/packages/{sku}` and `GET /api/v1/admin/entitlements` (both `PlatformAdmin`-only) to `Documenta.Web/EntitlementEndpoints.cs`.

### 2. Blazor Admin Page (`Documenta.Web/Components/Pages/AdminPlans.razor` + `.razor.cs`)
- **Authorization:** Strictly gated to `ActorService.TenantActor.IsPlatformAdmin` (renders a localized access-denied state for `HostAdmin`, `HostComplianceReviewer`, `ContractorAdmin`, etc., matching existing `Host*.razor` patterns).
- **Nav Link:** Add a `PlatformAdmin`-only link (`nav.adminPlans`) in [NavMenu.razor](file:///Users/galbarello/Projects/documentaweb/Documenta.Web/Components/Layout/NavMenu.razor).
- **Three Focused Tabs / Sections (Single Page, Zero Over-Engineering):**
  1. **Overview & MRR KPI Strip:**
     - Active Base Plans count, Active Add-On SKUs count, Assigned Tenants count, Expiring Pilots (`<= 7d`), and Estimated Monthly Recurring Revenue (sum of active tenant base plan + attached add-ons, excluding expired pilots).
  2. **Offerings Catalog (CRUD):**
     - Table of all `PackageDefinition` items (`Plan` & `AddOn` badges, SKU, Display Name, Monthly USD, Sites/Subjects/OCR/WhatsApp limits, `IsActive` status).
     - Create / Edit form: `Sku`, `Kind` (`Plan` / `AddOn`), `DisplayName`, `MonthlyPriceUsd`, `MaxSites`, `MaxActiveSubjects`, `MonthlyManagedOcrDocs`, `MonthlyWhatsAppConvs` (`-1` = Unlimited), `EntitlementFeature` multi-checkbox grid, `IsActive` toggle, and Save / Archive / Delete actions (calling `IEntitlementEvaluator.InvalidateTenant(...)` or catalog refresh).
  3. **Tenant Subscriptions & Quota Usage:**
     - Table of tenants from `ITenantEntitlementStore.GetAllAsync()` + quick lookup by `tenantId` (e.g. `acme-plant`), showing current `PlanSku`, attached `AddOnSkus`, `PilotExpiresAtUtc`, and live current-month `gp_usage_monthly` bars (`WhatsAppConvs` / `ManagedOcrDocs`).
     - Inline Assignment Editor: change `PlanSku`, toggle `AddOnSkus`, set/clear `PilotExpiresAtUtc`, toggle `EnabledFeatureOverrides` / `DisabledFeatureOverrides`, and override numeric quotas.

### 3. Localization & Styling (`Documenta.Web/Localization/locales/*.json` & `wwwroot/app.css`)
- Add all UI strings to `en.json`, `es.json`, `pt-BR.json` (and regional overrides if needed) using `IUiLocalizer` (`@L.T("adminPlans.*")`) so `scripts/i18n-check.py` stays at `0` hardcoded literals.
- Reuse existing CSS design tokens (`card`, `badge`, `btn-primary`, `btn-danger`, Light + Dark mode) in `wwwroot/app.css`.

### 4. Verification
- **Unit & API Tests (`Documenta.Tests/`):** Extend `EntitlementTests` for `IPackageCatalogStore.DeleteAsync` (including `package-sku-in-use` guard) and `ITenantEntitlementStore.GetAllAsync`.
- **bUnit Component Tests (`Documenta.Tests/AdminPlansPageTests.cs`):**
  - Verify `HostAdmin` / non-`PlatformAdmin` cannot access offerings CRUD.
  - Verify `PlatformAdmin` renders catalog + MRR summary, creates/updates a custom offering SKU, and updates a tenant's plan/add-ons.
- **Full Gate:** Run `./scripts/ci-local.sh --quiet --report-github` on a feature branch (`feat/admin-plans-dashboard`) and open a PR targeting `master`.

---

## Out of Scope (Deferred to Phase L4)
- Self-serve credit-card checkout, automated PDF invoicing, and Stripe / dLocal / Mercado Pago payment webhooks.
