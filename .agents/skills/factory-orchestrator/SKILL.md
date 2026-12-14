---
name: factory-orchestrator
description: >-
  Orchestrate multi-agent feature delivery in DocumentaWeb from PRD item or GitHub issue
  through spec, parallel vertical slices, deterministic checks, specialist review, and PR.
  Use when breaking down and implementing multi-part features with multiple agents.
---

# DocumentaWeb Factory Orchestrator

Use this runbook to coordinate multiple specialist agents safely on a single feature or milestone.

## Pipeline Stages

1. **Intake & Branching**
   - Read `AGENTS.md` and run `python3 scripts/context-digest.py` (read only specific ADRs relevant to the slice rather than all `docs/adr/*`).
   - Create a fresh feature branch off `origin/master` (`git fetch origin && git checkout -b feat/<slug> origin/master`). Never work on `master`.
2. **Slice Planning (Architect Role)**
   - Consult `.agents/agents/architect.md` to partition the request into 2–5 independent vertical slices with clear file ownership so parallel workers do not collide:
     - Slice A (Domain/Infrastructure): `Documenta.Infrastructure/` & `Documenta.Domain/`
     - Slice B (UI): `Documenta.Web/`
     - Slice C (Tests): `Documenta.Tests/`
     - Slice D (Ops/Docs): `Dockerfile`, `compose*.yaml`, `docs/adr/`, `DEPLOYMENT.md`
3. **Parallel Execution (Model-Tiered)**
   - Delegate independent slices to specialist subagents using `Model: "flash"` for mechanical/UI/test slices and `Model: "inherit"` for complex CQRS invariants, embedding the relevant `context-digest.py` signature block in each brief so workers do not re-read large files.
   - Give every worker explicit file boundaries, acceptance criteria, and `./scripts/checks.sh --fast <TestFilter>` for inner-loop verification.
4. **Deterministic Quality Gate**
   - Run `./scripts/checks.sh --quiet` from the repository root (`< 250 bytes` on pass, full diagnostics only on failure).
   - If UI or Dockerfile files changed, also activate the `docker-release-check` skill and run live browser verification.
5. **Parallel Specialist Review**
   - Spawn a read-only `qa-security` reviewer (`.agents/agents/qa-security.md`) and `architect` reviewer (`.agents/agents/architect.md`) against `git diff origin/master...HEAD`.
   - Fix all P0/P1 findings and re-run `./scripts/checks.sh`.
6. **ADR & Pull Request**
   - Activate the `pr-and-adr` skill to record any architectural decisions in `docs/adr/`, push the feature branch, and open a PR targeting `master`.
