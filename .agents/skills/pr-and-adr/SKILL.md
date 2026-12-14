---
name: pr-and-adr
description: >-
  Record architectural decisions in docs/adr/, run local verification checks, push a
  feature branch, and open a GitHub Pull Request targeting master.
  Use when finishing any feature, fix, or architectural change in DocumentaWeb.
---

# PR & ADR Completion Runbook

## Steps

1. **Check Branch Safety**
   - Verify `git rev-parse --abbrev-ref HEAD` is **not** `master` or `main`.
2. **Record an ADR (When Architectural)**
   - If the change introduces a new dependency, persistence pattern, security model, or structural boundary, copy `docs/adr/0000-template.md` to the next sequential `docs/adr/NNNN-<slug>.md` and register it in `docs/adr/README.md`.
3. **Run Deterministic Gate**
   - Execute `./scripts/checks.sh --quiet` and confirm 0 warnings, 0 errors, Code Health Score `>= 0.95`, and all tests passing.
4. **Commit & Push Feature Branch**
   - Stage changes, write a concise conventional commit message, and run `git push -u origin <branch-name>`.
5. **Open Pull Request**
   - Run `gh pr create --base master --head <branch-name> --title "..." --body "..."` including a Summary and Verification section.
   - Return the PR URL to the user.
