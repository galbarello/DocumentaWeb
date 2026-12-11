# ADR-0006: Native Antigravity Multi-Agent Factory Setup

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

With DocumentaWeb's `.NET 10` foundation, Blazor UI, Docker Compose stack, and P0–P2 PRD roadmap (`docs/PRD.md`) in place, multiple specialist agents will collaborate concurrently on features (auth/RBAC, cryptographic hash-chaining, visual diff/restore, approval workflows, persistent MongoDB read models, and CI/CD). Without repository-level guardrails, shared workflows, and deterministic quality gates, parallel agents risk violating branch policies, drifting from CQRS/ES invariants, or colliding on shared files.

## Decision

Configure a native **Antigravity Multi-Agent Factory** directly inside the repository using Antigravity's built-in customization discovery system:

1. **Always-on repository rules (`AGENTS.md`):** Documents repository ownership boundaries, `.NET 10` / CQRS / Blazor / Docker engineering invariants, and the non-negotiable Pull Request workflow (never commit or push directly to `master`/`main`).
2. **Automated branch-protection hook (`.agents/hooks.json` + `.agents/hooks/guard-protected-branch.sh`):** Enforces the PR-only policy at the `PreToolUse` layer (`run_command`), automatically denying direct commits or pushes to `master`/`main` across all agents.
3. **Progressive-disclosure specialist skills (`.agents/skills/`):**
   - `factory-orchestrator` (intake → vertical slice planning → parallel execution → deterministic gate → parallel specialist review → PR)
   - `cqrs-feature`
   - `blazor-ui-feature`
   - `docker-release-check`
   - `pr-and-adr`
4. **Specialist role prompts (`.agents/agents/`):** `architect.md`, `backend-cqrs.md`, `frontend-blazor.md`, `qa-security.md`, and `devops-docker.md` for clean subagent and `/teamwork` / `run_workflow` delegation.
5. **Deterministic quality gate (`scripts/checks.sh`):** Single command running `dotnet restore`, `dotnet build -c Release`, `dotnet test -c Release`, and dev/prod `docker compose config` validation.

## Alternatives Considered

- **External autonomous runner (`melcutz/software-factory-agy`):** Powerful for unattended multi-machine issue-to-PR fleets, but requires installing the external `agy` CLI + Python package outside the repository. Our native `.agents/` + `scripts/checks.sh` setup works immediately with zero extra installation and stays 100% compatible if an external runner is added later.

## Consequences

### Positive
- Every agent session in this repo automatically inherits the exact engineering standards, specialist runbooks, and protected-branch enforcement.
- Multi-agent parallel workflows (e.g., `/teamwork`, `invoke_subagent`, `run_workflow`) can safely partition slices by project/directory ownership.

### Trade-offs & Follow-ups
- Keep `AGENTS.md` concise (< 24 KB limit) and push detailed procedural steps into `.agents/skills/*/SKILL.md` so context budgets stay lean.
