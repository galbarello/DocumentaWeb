# ADR-0018: Deterministic Code Health Gate (≥ 0.95), Roslyn Recommended Rules & Modularity Standards

- **Status:** Accepted
- **Date:** 2026-12-13
- **Deciders:** DocumentaWeb Architecture & Engineering Team

## Context

After seven rapid feature phases (Documenta Core → GatePass Compliance → Signed QR/Muster → Mobile PWA → Security Hardening → Observability → Commercial Readiness → AI/Policy Gating → BYOAI), an audit of the 36,768-line solution surfaced classic fast-growth technical debt (baseline composite health score: **0.715 / 1.00**):

- **God Files:** 16 production files exceeded 500 lines (5 exceeded 1,000 lines, led by `qr-scanner.js` at 1,441 lines and `HostContractors.razor` at 1,392 lines).
- **High-Complexity Methods:** Multiple methods exceeded cyclomatic complexity 15–27 and 150–330 lines (`MongoGatePassReadStore.ApplyEventAsync`, `GateCheckService`, `ClearanceEvaluator`, `ConsoleApplication`, `GateQrTokenService`).
- **DRY & Styling Drift:** `ResolveActiveTenant()` duplicated 9 times, `.Trim().ToLowerInvariant()` repeated 146 times, and 288 inline `style="..."` attributes scattered across Razor components.
- **Unmeasured Coverage & Default Analyzers:** No `.editorconfig`, default-only Roslyn analysis mode, 6 bare `catch` blocks, and no Coverlet coverage gate in `scripts/checks.sh`.

## Decision

We enforce a permanent, deterministic **Code Health Gate (≥ 0.95 / 1.00)** in `scripts/checks.sh` alongside structural refactoring across all layers:

1. **Roslyn & Code Style Enforcement:**
   - Add root `.editorconfig` and upgrade `Directory.Build.props` to `<AnalysisLevel>latest-recommended</AnalysisLevel>` + `<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>` with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`.
   - Eliminate all bare `catch` blocks in favor of explicit exception filters (`when (ex is not OperationCanceledException)` / typed catches).
2. **DRY & Design-Token Standards:**
   - Centralize slug normalization in `Documenta.Infrastructure.Normalization.SlugNormalizer`.
   - Centralize Blazor tenant resolution and disposal-safe event refreshes in `GatePassComponentBase` and shared badge/countdown formatters in `GatePassUiHelpers`.
   - Replace static Razor inline `style="..."` attributes with semantic utility classes in `Documenta.Web/wwwroot/app.css` (reducing inline styles from 288 to 4 dynamic expressions).
3. **File & Method Modularity:**
   - Split oversized backend services into focused partial/module files (`MongoGatePassReadStore`, `InMemoryGatePassReadStore`, `GatePassViews`, `GateCheckService`, `ExpiryAlerts`, `AiPreVerification`, `TenantDirectory`, `GatePassEndpoints`, `ServiceCollectionExtensions`, `WebAuthAndEvidenceEndpoints`, reducing `Program.cs` from 543 → 65 lines).
   - Decompose every C# method with cyclomatic complexity > 15 into cohesive single-responsibility helpers.
   - Split `qr-scanner.js` (1,441 lines) into 4 zero-CDN PWA modules (`gp-indexeddb.js`, `gp-crypto.js`, `gp-offline-ui.js`, `qr-scanner.js`) and extract Blazor code-behind partial classes (`.razor.cs`) + `HostContractorsEquipmentPanel.razor` so **zero production files exceed 600 lines**.
4. **Automated Coverage & Health Gate (`scripts/code-health-gate.py`):**
   - Integrate `coverlet.collector 10.1.1` + `coverlet.runsettings` (excluding compiler-generated Regex/OpenAPI generators and external MongoDB/S3 I/O adapters covered by `[Category("Integration")]`).
   - Enforce **overall health ≥ 0.95**, **every dimension ≥ 0.85**, **Domain + Infrastructure line coverage ≥ 85%**, and **Console + Web line coverage ≥ 75%** on every run of `./scripts/checks.sh`.

## Consequences

- **Positive:** Prevents silent architectural erosion, God-file regressions, inline-style sprawl, or test-coverage drops on every future PR.
- **Trade-offs:** Running Coverlet adds ~10–15 seconds to `./scripts/checks.sh`, which is a small price for deterministic quality guarantees.
