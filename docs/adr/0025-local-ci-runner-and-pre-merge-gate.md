# ADR-0025: Pre-Merge CI Pipeline, Containerized Local Self-Hosted Runner & Merge Gate Enforcement

- **Status:** Accepted
- **Date:** 2026-12-14

## Context

Through PR #25, DocumentaWeb relied on developers and Antigravity agents invoking `./scripts/checks.sh` manually before opening Pull Requests:

1. **No Automated Pre-Merge Gate on `master`:** `.github/workflows/` was not present (git HTTPS tokens without the `workflow` OAuth scope cannot push `.github/workflows/*.yml`), and `master` had no required status check blocking unverified merges.
2. **Skipped `[Explicit]` MongoDB 8.0 Integration Tests:** Eight `[Category("Integration")]` tests carried NUnit's `[Explicit]` attribute, causing `dotnet test --filter "Category=Integration"` to skip all 8 tests unless `NUnit.Explicit=true` was supplied against a live MongoDB 8.0 instance.
3. **Unverified Chiseled Container Runtime on PRs:** `scripts/checks.sh` validated `docker compose config` syntax, but did not build `Documenta.Web/Dockerfile` or `Documenta.Console/Dockerfile`, verify non-root chiseled execution (`UID 1654`, `read_only: true` rootfs), probe `/_framework/blazor.web.js`, or verify MongoDB 8.0 + ES256 JWKS persistence across container restarts.
4. **Solopreneur FinOps Constraint:** Cloud-hosted CI runners executing full Docker builds, MongoDB 8.0 containers, and k6 benchmarks on every PR commit quickly consume paid GitHub Actions minutes, whereas an Apple Silicon developer workstation runs the entire pipeline faster and at \$0 marginal cost.

## Decision

1. **Single-Source-of-Truth Pipeline Scripts (`compose.ci.yaml` + `scripts/ci-*.sh`):**
   - **Stage 1 (`./scripts/checks.sh`):** NuGet vulnerability audit, Release build (`AnalysisLevel=latest`, `TreatWarningsAsErrors=true`), 179+ unit/bUnit tests with Coverlet coverage, Code Health Gate (`>= 0.95`), and validation of all 8 Compose files (`dev`, `prod`, `observability`, `ai`, `perf`, `scale`, `ci`, `runner`).
   - **Stage 2 (`./scripts/ci-integration.sh`):** Ephemeral `mongo:8.0` container on dynamic loopback ports (or sibling bridge network inside DooD containers), executing `--filter "Category=Integration" -- NUnit.Explicit=true` with a hard `>= 8` passed-test guard against silent skips.
   - **Stage 3 (`./scripts/ci-container-smoke.sh`):** Builds chiseled `.NET 10` `web` and `console` images, asserts non-root container user, boots `mongo:8.0` + `minio` + `web` on dynamic loopback ports, verifies `--healthcheck`, `/health/live`, `/health/ready`, `/_framework/blazor.web.js`, `console` CLI execution, and state rehydration (`/api/documents` + `/.well-known/gate-jwks/acme-industrial`) across `docker compose restart web`.
   - **Stage 4 (`--with-perf` / `perf-check` label):** Executes `./perf/scripts/run-perf-suite.sh --quick` + `scripts/perf-gate.py --mode regression`.

2. **Dual Local Runner Execution (`scripts/ci-local.sh` + `compose.runner.yaml`):**
   - **Immediate On-Demand Runner (`./scripts/ci-local.sh --report-github`):** Runs Stages 1–3 locally, stamps `.git/ci-passed/<HEAD_SHA>`, and reports the `ci/pre-merge-gate` Commit Status directly to GitHub via `POST /repos/{owner}/{repo}/statuses/{sha}` (which works with standard `repo` token scope, without needing `workflow` OAuth scope).
   - **Containerized Ephemeral GitHub Actions Runner (`compose.runner.yaml` + `deploy/runner/*`):** Runs `actions-runner` in `--ephemeral` single-job loops inside an Ubuntu 24.04 + `.NET 10 SDK` container (`[self-hosted, documenta-local]`), minting short-lived registration tokens from a single-repo Fine-Grained PAT (`GH_RUNNER_PAT`) and deregistering cleanly on `SIGTERM`.
   - **Staged Workflows & Failover Escape Hatch (`docs/workflows/{ci,docker-publish}.yml`):** Hardened against external fork PR execution (`github.event.pull_request.head.repo.full_name == github.repository`), least-privilege `contents: read`, and `runs-on: ${{ fromJSON(vars.CI_RUNNER_LABELS || '["self-hosted", "documenta-local"]') }}` for zero-edit failover to `["ubuntu-latest"]`. `scripts/activate-github-workflows.sh` promotes them into `.github/workflows/` once `workflow` OAuth scope is refreshed.

3. **Two-Layer Merge Gate Enforcement:**
   - **GitHub Branch Protection (`./scripts/setup-branch-protection.sh`):** Protects `master` with strict required status check `ci/pre-merge-gate`, `enforce_admins: true`, `required_conversation_resolution: true`, and force-push/deletion blocks while keeping `required_pull_request_reviews: null` so a solopreneur repository is never deadlocked by GitHub's self-approval restriction.
   - **Workspace Agent Hook (`.agents/hooks/guard-protected-branch.sh`):** Blocks `gh pr merge --admin` and denies any `gh pr merge` call unless `.git/ci-passed/<headRefOid>` or GitHub's `ci/pre-merge-gate` check is `SUCCESS`.

## Alternatives Considered

- **GitHub-Hosted `ubuntu-latest` Only:** Rejected as default due to recurring multi-container Docker build minute costs and slower x86 emulation/cold caches compared to local Apple Silicon execution, though preserved via `vars.CI_RUNNER_LABELS`.
- **Host-Installed (Non-Containerized) `actions-runner` Service:** Rejected because persistent host runners accumulate stale workspace state across jobs and expose the host filesystem directly rather than running inside an `--ephemeral` container.
- **`nektos/act` Only Without Commit Status Reporting:** Rejected because local-only runs that do not report `ci/pre-merge-gate` to GitHub cannot enforce server-side GitHub Branch Protection on `master`.

## Consequences

### Positive
- Every merge into `master` is gated on deterministic unit/bUnit coverage (`>= 0.95` Code Health), real MongoDB 8.0 integration persistence (8 tests), and real chiseled container + Blazor static asset verification at \$0 cloud CI cost.
- Works immediately today via `./scripts/ci-local.sh --report-github` even without `workflow` OAuth scope, and seamlessly transitions to automatic push-triggered local runs via `compose.runner.yaml` + `scripts/activate-github-workflows.sh`.

### Trade-offs & Follow-ups
- `compose.runner.yaml` mounts `/var/run/docker.sock` to build and test sibling containers; external fork PR execution is therefore strictly blocked in `docs/workflows/ci.yml` (`head.repo.full_name == github.repository`).
