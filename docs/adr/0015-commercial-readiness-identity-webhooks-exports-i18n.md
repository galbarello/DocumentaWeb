# ADR-0015: Commercial Readiness — Persistent Identity/OIDC, HMAC Webhooks/SMTP, Signed Audit Bundles & Bilingual Localization

- **Status:** Accepted
- **Date:** 2026-12-13
- **Deciders:** DocumentaWeb Engineering

## Context

Following Phases 1–5 and OpenTelemetry/LGTM observability ([ADR-0009](0009-multitenant-auth-jwt-and-s3-storage.md) through [ADR-0014](0014-opentelemetry-and-grafana-lgtm-observability.md)), a 2026 market evaluation identified four remaining commercial blockers preventing immediate paid Host Company pilots:

1. Users were configured statically in `AuthOptions` with no self-service contractor invitation flow or active OpenID Connect middleware.
2. Expiry alerts and compliance/gate denials were visible only inside the web UI with no outbound webhook or SMTP email delivery.
3. Safety officers and external inspectors needed signed, verifiable offline audit packages (`.zip` with SHA-256 manifest + evidence PDFs) and formula-safe CSV reports.
4. Field gate controllers and contractors across LATAM and bilingual US crews require English (`EN`) and Spanish (`ES`) UI support.

## Decision

1. **Persistent Multi-Tenant Directory, Invitations & OIDC SSO (`Documenta.Web/Auth/TenantDirectory.cs`, `IdentityEndpoints.cs`):**
   - Persist users (`gp_users`) and single-use invitations (`gp_invitations`, storing only SHA-256 hashes of 32-byte random tokens) via `ITenantDirectory` (`MongoTenantDirectory` + `InMemoryTenantDirectory`), seamlessly integrated into `UserDirectory` with immediate `IsActive` deactivation enforcement.
   - Add `/host/users` admin management, `/invite/{Token}` self-service activation, and `Microsoft.AspNetCore.Authentication.OpenIdConnect` (`10.0.16`) wired conditionally when `Auth:Oidc:Enabled == true`.

2. **HMAC-SHA256 Signed Webhooks & Optional SMTP Channel (`Documenta.Domain/GatePass/Notifications.cs`, `Documenta.Web/Notifications/CompositeNotificationDispatcher.cs`):**
   - Persist per-tenant webhook subscriptions (`gp_webhooks`) and delivery audit logs (`gp_webhook_deliveries`) via `IWebhookStore` (`MongoWebhookStore` + `InMemoryWebhookStore`).
   - Sign outbound JSON payloads with `X-Documenta-Signature: sha256=<hmac-sha256-hex>`, retry transient failures (up to 3 attempts), reject non-HTTP(S) and disallowed loopback URLs (SSRF defense), and support optional built-in `SmtpClient` email delivery.
   - Dispatch notifications on new expiry alerts, credential approvals/rejections/revocations, emergency waivers, and online gate denials.

3. **Signed Auditor Export Bundles & Formula-Safe CSV Reports (`Documenta.Web/Exports/AuditExportService.cs`, `CommercialEndpoints.cs`):**
   - Provide `GET /api/v1/tenants/{tid}/exports/audit-bundle.zip` bundling `summary.json`, `events.json`, `gate-logs.json`, `chain-verification.json`, original S3/MinIO `evidence/*` files, and a `sha256sum`-compatible `manifest.sha256`.
   - Provide CSV endpoints (`gate-logs.csv`, `muster.csv`, `compliance-matrix.csv`) using RFC-4180 escaping with spreadsheet formula-injection neutralization (prefixing leading `=`, `+`, `-`, `@` with `'`), linked directly from `/host/gate-logs`.

4. **Self-Hosted Bilingual Localization (`Documenta.Web/Localization/UiLocalizer.cs`):**
   - Add a lightweight zero-CDN `IUiLocalizer` (`EN` / `ES`) with a sidebar switcher in `MainLayout.razor` and live reactive re-rendering across navigation and core GatePass labels.

## Alternatives Considered

- **Third-party identity SaaS (Auth0 / Clerk):** Rejected as a hard requirement so Documenta GatePass stays 100% self-hostable and air-gap compatible while still supporting enterprise OIDC (Entra ID, Okta, Keycloak) when desired.
- **Third-party email/webhook libraries (MailKit / MassTransit):** Rejected to keep transitive NuGet dependency count and NuGet Audit surface minimal in chiseled containers.

## Consequences

- Host Admins can onboard external contractors and staff via single-use links or corporate OIDC without redeploying configuration.
- Customers can integrate GatePass directly with Slack, Teams, WhatsApp gateways, n8n, or physical turnstiles via HMAC-verified webhooks.
- Compliance officers can hand regulators a single `.zip` file whose contents are independently verifiable with standard `sha256sum -c manifest.sha256`.
