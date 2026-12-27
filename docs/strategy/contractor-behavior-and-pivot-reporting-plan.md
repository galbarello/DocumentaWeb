# Implementation Plan: Contractor Behavior KPIs, Owned Pivot Grid & Sandboxed Self-Service Reporting

> **Baseline:** Synchronized through **PR #61 / ADR-0035 / Phase 13 E2E**  
> **Related:** [PRD](../PRD.md) · [Launch Readiness Checklist](launch-readiness-checklist.md) · [ADR-0030 Entitlements](../adr/0030-dynamic-feature-packaging-and-entitlements.md) · [ADR-0033 ETag Caching](../adr/0033-projection-epoch-etag-caching.md) · [ADR-0035 Privacy & Crypto-Shredding](../adr/0035-privacy-consent-crypto-shredding-and-compliance-posture.md)

---

## 1. Customer KPIs Worth Tracking (12 Actionable Metrics)

### A. Compliance & Legal Risk KPIs (HSE / Legal / Procurement)
| KPI | Formula / Definition | Why Customers Care |
|---|---|---|
| **1. Fleet Readiness Rate (%)** | `Active Cleared Workers & Equipment / Total Active Subjects` | Instant answer to *"Can our contractors actually enter the plant tomorrow?"* |
| **2. First-Pass Approval Rate (%)** | `Credentials approved without prior rejection / Total reviewed` | Identifies contractors submitting blurry photos, wrong billing periods, or missing statutory clauses (`No Repetición`, `F.931`, `F30`). |
| **3. Top Failing Rules & Rework Rate (%)** | `Rejected / (Approved + Rejected)` grouped by `RuleCode` & `ContractorOrgId` | Pinpoints whether failures are vendor-specific (sloppy admin) or systemic (unclear rule instructions). |
| **4. Expiring-Soon Exposure (7d / 14d / 30d)** | Approved credentials with `ExpiresAtUtc` inside `[now, +7d/+14d/+30d]` | Prevents Monday-morning gate bottlenecks by flagging renewals before they expire. |
| **5. AP Payment-Hold Rate (%)** | `ContractorOrgs with MonthlyRolling HOLD / Total Active ContractorOrgs` | Connects compliance directly to Finance/AP (*Responsabilidad Solidaria* protection). |

### B. Gate Operations & Safety KPIs (Plant Security / Site Ops)
| KPI | Formula / Definition | Why Customers Care |
|---|---|---|
| **6. Gate Denial Rate (%) & Top Deficiencies** | `Denied Entry scans / Total Entry scans` grouped by `SiteId` & `ContractorOrgId` | Measures real-world gate friction and exposes contractors sending un-cleared workers to the turnstile. |
| **7. Emergency Waiver Dependency (%)** | `Waiver-backed clearances or entries / Total clearances` + repeat-waiver count | Flags contractors abusing `<= 72h` emergency waivers instead of fixing root documentation. |
| **8. Offline Sync Discrepancy Rate (%)** | `GateLogEntryView.HasDiscrepancy == true / Total offline scans` | Detects badges revoked while a garita was offline or clock/QR anomalies. |
| **9. Equipment Pre-Use Compliance (%)** | `Active equipment with passing check in last 24h / Total active equipment` + `MaintenanceHold` count | Tracks daily 30-second safety checklist discipline per contractor. |

### C. Turnaround & Vendor Ranking KPIs (Vendor Management)
| KPI | Formula / Definition | Why Customers Care |
|---|---|---|
| **10. Review Turnaround SLA (Median / P95 hrs)** | `UpdatedAtUtc - IssuedAtUtc` (or submission-to-review delta) for reviewed docs | Separates *contractor slowness* from *internal HSE review bottlenecks*. |
| **11. Daily Entry vs. Denial Trend** | Daily bucketed `Entry` vs `Denied` counts over `7d` / `30d` / `90d` | Shows whether compliance posture is improving or degrading week-over-week. |
| **12. Contractor Composite Risk Score (`0–100`, Grade `A–D`)** | Weighted score: Readiness (`35%`) + First-Pass Approval (`25%`) + `(1 - Gate Denial %)` (`20%`) + `(1 - Waiver Dependency %)` (`10%`) + Equipment Pre-Use (`10%`) | Gives Procurement an objective `A/B/C/D` vendor scorecard at contract renewal. |

---

## 2. Owned Self-Service Pivot Grid (`DocumentaPivotGrid`), Saved Reports & Data Sandboxing

Inspired by the WebDataRocks workflow in `galbarello/bug-free-adventure` (dynamic row/column/measure slicing, saved report configs, and flat/pivot views), DocumentaWeb will ship its **own native Blazor pivot & analytics grid** (`DocumentaPivotGrid.razor`) with zero third-party EULA/CDN dependencies and **strict server-side data sandboxing** for both Host customers and Contractors.

### A. Owned Grid Capabilities (`DocumentaPivotGrid.razor`)
- **Slice Configurator:** Interactive selector for **Dataset** (`credentials`, `gate_logs`, `workers_equipment`, `waivers`), **Rows** (up to 3 dimensions, e.g. `ContractorOrg`, `SiteId`, `RuleCode`, `Month`), **Columns** (up to 2 dimensions, e.g. `Status`, `Outcome`, `RiskGrade`), **Filters** (`DateRange`, `SiteId`, `RuleCode`, `Status`), and **Measures** (`Count`, `Sum`, `Avg`, `Min`, `Max`, `PctOfTotal`).
- **Pivot Matrix & Flat Table Modes:** Expand/collapse row groups, sort by dimension or aggregated measure, and click any cell to drill down into sanitized underlying records.
- **1-Click Export:** Export the active pivot/flat slice as **CSV** (with `=`, `+`, `-`, `@` formula-injection neutralization) or **JSON**.

### B. Pre-Prepared & Custom Saved Reports (`gp_saved_reports`)
- **Pre-Prepared Host Presets (`/host/reports`):**
  1. *Contractor Risk & Reliability Scorecard*
  2. *Monthly Compliance & AP Payment-Hold Matrix*
  3. *Expiring-Soon 30d Renewal Forecast*
  4. *Gate Denials & Emergency Waivers by Site*
- **Pre-Prepared Contractor Presets (`/contractor/reports`):**
  1. *My Expiring Credentials (`7d` / `14d` / `30d`)*
  2. *My Rejection & Rework Breakdown by Rule*
  3. *My Gate Denials & Waiver Usage*
  4. *My Equipment Pre-Use Compliance*
- **Custom Saved Reports:** Host users and Contractors can save, clone, and re-run custom report definitions (`ReportDefinition`: `Name`, `Dataset`, `Rows`, `Columns`, `Filters`, `Measures`, `IsSharedWithinScope`) stored in `gp_saved_reports` / `InMemorySavedReportStore`.

### C. Strict Server-Side Data Sandboxing (`IReportSandboxService`)
- **Never Ship Unfiltered Tenant Data to the Browser:** All filtering, grouping, and pivot aggregation execute **server-side**; only the aggregated cells (or scoped drill-down rows) are returned.
- **Multi-Layer Scope Enforcement:**
  - **Host Roles (`HostAdmin`, `Reviewer`, `Auditor`):** Locked to `TenantId == claims.TenantId` via `TenantAuthorizationGuard.EnsureTenantAccess(...)`.
  - **Contractor Roles (`ContractorAdmin`, `SoloContractor`):** Locked to `TenantId == claims.TenantId` **AND** `ContractorOrgId == claims.ContractorOrgId` before any query, pivot aggregation, drill-down, or saved-report execution (`403 Forbidden` on any cross-contractor `ContractorOrgId` or saved-report access).
- **Allowlisted Schema & PII Redaction:** Only an explicit allowlist of dimensions/measures per dataset is queryable (no dynamic Mongo/LINQ expression injection). Internal reviewer actor IDs, private review notes, and raw PII (`DNI`/`CPF`/phone) are excluded from contractor-facing datasets and honor `[REDACTED-ERASURE]` (`ADR-0035`).
- **Execution Guardrails:** Cap max dimensions (`<= 3` rows, `<= 2` cols), max pivot cells (`<= 5,000`), and max date window (`<= 365 days`).

---

## 3. Iterative Phased Delivery Plan (`R1` → `R3`)

Each iteration ships a complete, independently testable vertical slice (Domain + API + UI + Tests + E2E) so customers get value immediately in `R1` without waiting for the full pivot builder.

| Iteration | Scope & Deliverables | Key Files | Verification Gate |
|---|---|---|---|
| **R1 — Host Executive KPIs & Risk Scorecard** *(MVP Slice)* | - `ContractorAnalyticsService` computing all 12 KPIs + Composite Risk Score (`0–100`, Grade `A–D`)<br>- `EntitlementFeature.ContractorAnalytics = 11` (`Growth`/`Enterprise` full, `Starter`/`ShadowPilot` summary)<br>- `GET /api/v1/tenants/{tenantId}/reports/contractor-behavior` (+ `.csv`) with `ProjectionETagHelper` (`304 Not Modified`)<br>- `/host/reports` (`HostReports.razor`) with KPI cards, Risk Scorecard, Top Failing Rules, Daily Trend, & CSV export | `Documenta.Domain/GatePass/ContractorAnalyticsService.cs`<br>`Documenta.Domain/GatePass/TenantEntitlements.cs`<br>`Documenta.Web/ContractorAnalyticsEndpoints.cs`<br>`Documenta.Web/Components/Pages/HostReports.razor` | `ContractorAnalyticsTests.cs` (`CsCheck` score bounds, CSV injection, ETag `304`) + bUnit + `i18n-check.py` |
| **R2 — Owned Pivot Grid (`DocumentaPivotGrid`) & Server Sandbox** | - `IReportSandboxService` with allowlisted dataset schemas (`credentials`, `gate_logs`, `workers_equipment`, `waivers`), strict `TenantId` + `ContractorOrgId` pre-filtering, PII/note redaction, and DoS caps (`<= 5,000` cells)<br>- `POST /api/v1/tenants/{tenantId}/reports/pivot` (+ `.csv`/`.json`)<br>- Owned `DocumentaPivotGrid.razor` (Row/Col/Filter/Measure chooser, Pivot Matrix & Flat toggle, drill-down, sorting) embedded in `/host/reports` | `Documenta.Domain/GatePass/ReportSandboxService.cs`<br>`Documenta.Web/ContractorAnalyticsEndpoints.cs`<br>`Documenta.Web/Components/Shared/DocumentaPivotGrid.razor` | `CsCheck` pivot-sum vs flat-sum invariants + sandbox redaction/cap tests + bUnit |
| **R3 — Pre-Prepared Presets, Contractor Self-Service & Saved Reports** | - `ISavedReportStore` (`MongoSavedReportStore` on `gp_saved_reports` + `InMemorySavedReportStore`) with `OwnerScope` & `OwnerContractorOrgId` isolation<br>- 4 Host presets + 4 Contractor presets + Save/Clone/Share custom report CRUD<br>- `/contractor/reports` (`ContractorReports.razor`) for `ContractorAdmin` & `SoloContractor` | `Documenta.Domain/GatePass/SavedReportStore.cs`<br>`Documenta.Web/Components/Pages/ContractorReports.razor`<br>`e2e/phases/phase_14_contractor_analytics.py` | Cross-contractor `403` isolation tests + full 14-phase E2E & `./scripts/ci-local.sh --quiet --report-github` |
