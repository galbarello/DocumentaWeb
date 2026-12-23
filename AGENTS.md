# DocumentaWeb — Antigravity Multi-Agent Factory Guide

This repository is configured as an **Antigravity Multi-Agent Software Factory** for **DocumentaWeb** (`.NET 10 LTS`, Blazor Web App, CQRS / Event Sourcing, MongoDB 8.0, and chiseled Docker).

Every agent (primary, subagent, or workflow worker) working in this repository MUST follow these rules.

---

## 1. Non-Negotiable Git & PR Policy

- **NEVER commit directly to `master` or `main`.**
- **NEVER push directly to `origin/master` or `origin/main`.**
- Always fetch `origin`, branch off `origin/master` using a descriptive branch name (`feat/<slug>`, `fix/<slug>`, `chore/<slug>`, `docs/<slug>`), run `./scripts/checks.sh` (and `./scripts/ci-local.sh --report-github` before merging so the `ci/pre-merge-gate` status check passes), push the feature branch, and open a Pull Request targeting `master`.
- This policy is also enforced automatically by GitHub Branch Protection on `master` and by the workspace `PreToolUse` hook at `.agents/hooks.json` (which blocks direct commits/pushes to `master` and blocks `gh pr merge` unless `ci/pre-merge-gate` passed for `HEAD`).
- Do **not** modify `.github/workflows/` unless the user confirms their GitHub token has the `workflow` OAuth scope; keep workflow templates under `docs/workflows/` (and activate via `./scripts/activate-github-workflows.sh` once `workflow` scope is granted).

---

## 2. Repository Map

| Path | Ownership & Responsibility |
|---|---|
| `Documenta.Infrastructure/` | Generic CQRS/ES primitives (`IMessage`, `Command`, `Event`, `IBus`, `InMemoryBus`, `AggregateRoot`, `IRepository<T>`, `IEventStore`, `MongoStore`, `InMemoryEventStore`). Zero domain-specific dependencies. |
| `Documenta.Domain/` | `DocumentAggregate`, GatePass compliance & clearance (`ClearanceEvaluator`, `StatutoryClauseAnalyzer`, `LatamCountryPacks`, `TenantEntitlements`, `MongoTenantEntitlementStores`, `TenantGovernanceAuditRecorder`), read-model projectors, and time-travel replay. Depends only on `Documenta.Infrastructure`. |
| `Documenta.Web/` | `.NET 10` Blazor Web App (`InteractiveServer`, incl. `/admin/plans`), REST APIs (`/api/v1/*`), `CachedGatePassReadStore` + `ProjectionETagHelper`, `ApErpExportBuilder` (`tango`/`softland`/`sap`/`totvs`), WhatsApp media ingestor (`WhatsApp/`), BYOAI (`Ai/`), embedded JSON locales (`Localization/locales/*.json`), health probes, `wwwroot/app.css`, and `Dockerfile`. |
| `Documenta.Console/` | Operational CLI container (`profiles: [tools]`) and `Dockerfile`. |
| `Documenta.Tests/` | NUnit 4.6.x + bUnit 2.10.x + **`CsCheck` 5.0.2** property-based suites (`PropertyBased/`, `RFC-0001`), localization, and `[Category("Integration")]` MongoDB tests. |
| `docs/PRD.md` | Product Requirements Document (v3.4), competitive positioning, delivered pillars (incl. P0/P1 countermeasures & Wave 2 `MX`/`CO`/`PE`), and active roadmap. |
| `docs/i18n/` | Automated pluricentric localization specification (`EN`, `PT-BR`, `ES`, `ES-AR`, `ES-CL`), glossary, and bake-off reports. |
| `docs/marketing/` & `site/` | Repeatable Google Vids SOP, 8-video catalog (`video-catalog.json`), `screenshot-manifest.json`, automated Chrome CDP + Drive capture scripts (`scripts/capture-and-upload-marketing.sh`), and zero-build commercial website (`compose.marketing.yaml`). |
| `docs/strategy/` & `docs/finops/` | Pan-LATAM market rollout (`L1`–`L4`), cloud provider benchmarks, and Heavy-AI Solopreneur OpEx model. |
| `docs/adr/` & `docs/rfc/` | Architecture Decision Records (`ADR-0001`–`ADR-0034`) and Engineering RFCs (`RFC-0001`). Record non-trivial architecture changes as ADRs/RFCs. |
| `DEPLOYMENT.md` | Local dev, 4-stage pre-merge CI & self-hosted runner (`compose.runner.yaml`), production Compose, rollback, and backup runbook. |
| `scripts/checks.sh` & `scripts/ci-local.sh` | Deterministic Stage 1 gate (`checks.sh`, incl. `i18n-check.py` & `code-health-gate.py >= 0.95`) and full 4-stage pre-merge CI runner (`ci-local.sh`, incl. `./scripts/e2e-harness.sh` phase-mounted E2E & OCR/AI fidelity gate). |
| `e2e/` | Auto-discovered phase-mounted E2E suites (`e2e/phases/phase_01..12_*.py`), golden PDF/PNG OCR corpus, and deterministic mock Vision/LLM sidecar (`compose.e2e.yaml`). Every newly mounted phase adds a `phase_NN_*.py` suite. |

---

## 3. Engineering Standards

- **Framework & Build:** Target `net10.0` (C# 14) via root `Directory.Build.props`. `<Nullable>enable</Nullable>`, `<AnalysisLevel>latest</AnalysisLevel>`, and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` are mandatory.
- **Package Management:** Manage all NuGet versions centrally in `Directory.Packages.props` with `<CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>`. Pin vulnerable transitive dependencies cleanly whenever NuGet Audit (`NU190x`) triggers.
- **CQRS & Event Sourcing Invariants:**
  - All `IBus`, `IRepository<T>`, and `IEventStore` methods are async (`Task` + `CancellationToken`).
  - Domain rule failures MUST throw `DomainError.Named("<stable-kebab-code>", ...)`.
  - Never mutate or delete persisted events; represent reversals/restores as new append-only events.
  - Keep `AggregateRoot.Version` aligned with persisted history (`-1` on brand-new aggregate, incremented in `LoadsFromHistory` and `MarkChangesAsCommitted()`).
  - **Pragmatic CQRS+ES Boundary (`ADR-0032`):** All legal, compliance, gate, waiver, and PII-governance state changes MUST emit SHA-256 hash-chained events to `IEventStore` (via `AggregateRoot` or `TenantGovernanceAuditRecorder`); direct CRUD stores are reserved for commercial packaging/metering (`gp_package_catalog`, `gp_entitlements`, `gp_usage_monthly`), ephemeral TTL/caches, secrets/keys, and operational configs.
- **Entitlements & Commercial Gating (`ADR-0030`, `ADR-0031`):** Endpoints and services MUST check atomic `EntitlementFeature` flags and `QuotaLimits` via `IEntitlementEvaluator` — never hardcode plan names (`Starter`, `Growth`, `Enterprise`). Expired pilots and quota caps only gate *new* onboarding/WhatsApp intake; never block gate-exit scans, muster lists, or audit `.zip` exports.
- **Read-Projection Caching & Conditional ETag (`ADR-0033`):** `GatePassReadModelProjector` atomically bumps `IProjectionEpochStore` (`gp_tenant_epochs`) on every projected event, invalidating `CachedGatePassReadStore` (`IMemoryCache`). Hot `GET` endpoints wrap responses in `ProjectionETagHelper.ExecuteWithETagAsync(...)` (`Cache-Control: private, no-cache`, `304 Not Modified`) after `TenantAuthorizationGuard.EnsureTenantAccess(...)`.
- **Code Health & Modularity (`ADR-0018`, gate `>= 0.95`):** Keep `.cs` files `<= 650` lines (extract Mongo stores or sub-components early), methods `<= 125` lines with cyclomatic complexity `<= 15`, and use `SlugNormalizer.Normalize(...)` instead of raw `.Trim().ToLowerInvariant()`.
- **Property-Based Testing (`RFC-0001`):** Place universal invariant tests (replay equivalence, four-eyes, hash-chain tamper detection, entitlement monotonicity, validator fuzzing) in `Documenta.Tests/PropertyBased/` using `CsCheck` (`Gen.*.Sample(..., iter: N)` without custom `seed:` strings unless replaying a printed PCG seed).
- **UI, Styling & Localization:** Use the custom CSS token design system in `Documenta.Web/wwwroot/app.css` (Light + Dark mode, zero external CDNs). Use XSS-safe rendering (`MarkdownFormatter.ToSafeHtml`) for user-authored Markdown. Never add hardcoded English UI strings (including `placeholder="..."`) to Razor components — define keys in `Documenta.Web/Localization/locales/en.json` (with non-identical `es` / `pt-BR` translations and `es-AR` / `es-CL` deltas) and verify with `python3 scripts/i18n-check.py`.
- **Docker:** Keep images on `mcr.microsoft.com/dotnet/*:10.0-noble-chiseled` (non-root, read-only root filesystem, built-in `--healthcheck`). Do **not** add `--no-restore` to `dotnet publish` in `Documenta.Web/Dockerfile` (required so `.NET 10` resolves `_framework/blazor.web.js` static web assets).

---

## 4. Multi-Agent Factory Roles & Skills

Specialist prompts live under `.agents/agents/` and reusable runbooks live under `.agents/skills/`:

| Role Prompt | Domain Focus |
|---|---|
| `.agents/agents/architect.md` | PRD triage, slice planning, ADR authoring, boundary enforcement |
| `.agents/agents/backend-cqrs.md` | `Documenta.Infrastructure`, `Documenta.Domain`, MongoDB event store |
| `.agents/agents/frontend-blazor.md` | `Documenta.Web` Blazor pages, custom CSS tokens, accessibility |
| `.agents/agents/qa-security.md` | NUnit, bUnit, integration tests, security & concurrency review |
| `.agents/agents/devops-docker.md` | Chiseled Dockerfiles, Compose overlays, health probes, CI/CD |

### Available Factory Skills
- `factory-orchestrator` — End-to-end multi-agent delivery pipeline (Intake → Slice Plan → Parallel Build → Deterministic Gate → Specialist Review → PR).
- `cqrs-feature` — Adding commands, events, aggregate invariants, projections, and tests.
- `blazor-ui-feature` — Adding/updating Blazor views, CSS tokens, bUnit tests, and browser checks.
- `docker-release-check` — Verifying chiseled Docker builds, Blazor static assets, health probes, and MongoDB restart persistence.
- `pr-and-adr` — Authoring an ADR, running `./scripts/checks.sh`, pushing a feature branch, and opening a PR.

---

## 5. Token Efficiency & Context Discipline (Mandatory)

To maintain **>= 30–50% lower engineering token expenditure** across sessions and subagents:

1. **Session Scope:** Keep **1 PR per fresh conversation** (or run `/compact` between milestones) so rolling input context stays `< 35k` tokens instead of compounding across hundreds of turns.
2. **Digest & Targeted Reads First:** Run `python3 scripts/context-digest.py --section <commands|readstore|endpoints|ai>` or `grep` + `read_file` with `StartLine`/`EndLine` instead of reading full files `> 200` lines.
3. **Batch Edits & Quiet/Fast Gates:** Complete all related source + test edits before compiling. Use `python3 scripts/i18n-check.py` for instant localization checks, `./scripts/checks.sh --fast <TestFilter>` for `< 5s` inner-loop test runs, and `./scripts/ci-local.sh --quiet --report-github` once before opening/updating a PR (use `--body-file - << 'EOF'` with `gh pr create`/`edit` so zsh never expands backticks).
4. **Subagent Model Tiering:** Route file discovery, mechanical edits, and boilerplate checks to `Model: "flash"` (or `"flash_lite"`), passing `context-digest.py` signatures directly in the brief; reserve `inherit`/`pro` for architecture, domain invariants, and security review.
