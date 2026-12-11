# ADR-0008: P0 Compliance Features — Actor Attribution, RBAC, Version Diff/Restore, and Four-Eyes Approval

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

Following completion of F2 (SHA-256 event hash chaining, [ADR-0007](0007-cryptographic-event-hash-chaining.md)), three P0 requirements remained in [docs/PRD.md](../PRD.md) to deliver the **v0.2 Audit-Ready Multi-User Control** milestone:
- **F1:** Attributing every event to an authenticated actor with role-based access control (RBAC).
- **F3:** Comparing any two historical versions (`vA ↔ vB`) and restoring an earlier version without mutating the append-only event stream.
- **F4:** Formal ISO 27001 Clause 7.5 review and approval workflow (`Draft → InReview → Published → Archived`) with four-eyes enforcement and review cycle due dates.

## Decision

1. **Actor Attribution & Cookie Auth + RBAC (`F1`):**
   - Add `DocumentRole` (`Viewer`, `Editor`, `Approver`, `Auditor`, `Admin`) and `ActorContext` (`ActorId`, `DisplayName`, `Role`) in `Documenta.Domain`.
   - Extend `DocumentEvent` with `ActorId`, `ActorDisplayName`, and optional `ChangeReason` (defaulting to `System` for backwards compatibility with legacy events and existing tests). Because `MongoStore` hashes the serialized event JSON payload, actor identity and change reason are automatically covered by the SHA-256 event hash chain.
   - Enforce role checks inside `DocumentCommandHandlers` via `DocumentAuthorization` (`Editor`/`Admin` for authoring, submitting, restoring; `Approver`/`Admin` for approving, requesting changes, publishing, archiving).
   - Enable ASP.NET Core Cookie Authentication (`/login`, `/auth/login`, `/auth/demo-login`, `/auth/logout`) with constant-time password verification (`CryptographicOperations.FixedTimeEquals`), antiforgery protection, and configurable `Auth:Users` / `Auth:Oidc` options in `appsettings.json`.
2. **Version Diff & Non-Destructive Restore (`F3`):**
   - Implement a zero-dependency LCS line diff engine (`DocumentDiffService`) on top of `DocumentTimeTravelService`, comparing title, status, tags, and line-by-line Markdown content.
   - Add `RestoreDocumentVersionCommand` → `DocumentRestoredEvent` (append-only, preserving 100% of intermediate events and SHA-256 chain continuity) resetting status to `Draft` so restored content can re-enter review.
3. **Formal Review & Four-Eyes Approval (`F4`):**
   - Extend `DocumentStatus` with `InReview` and add `SubmitForReviewCommand`, `ApproveAndPublishCommand`, and `RequestChangesCommand`.
   - Lock documents against edits while `InReview` (`document-in-review`), enforce the four-eyes rule (`four-eyes-violation` if the submitter attempts self-approval), and record `ReviewCycleDays` and `NextReviewDueUtc` on publication with overdue detection in the Workspace UI.

## Alternatives Considered

- **ASP.NET Core Identity with EF Core / SQL database:** Introduces a second relational database alongside MongoDB 8.0 and heavyweight schema migrations. Cookie auth backed by configurable users + OIDC config keeps the single-container + MongoDB deployment footprint lean.
- **Third-party diff NuGet package (`DiffPlex`):** Unnecessary dependency for clean Markdown line diffing; a deterministic LCS implementation in `DocumentDiffService` keeps dependencies minimal and AOT/trimming friendly.

## Consequences

### Positive
- Every domain mutation is now attributed (`who`, `when`, `why`, `what`) inside the SHA-256 hash chain.
- Four-eyes approval and non-destructive version restore satisfy core SOC 2 / ISO 27001 Clause 7.5 audit controls out of the box.
- Local demo personas (`Alice · Editor`, `Bob · Approver`, `Carol · Auditor`, `Dan · Viewer`, `Admin`) make testing RBAC and four-eyes enforcement immediate.

### Trade-offs & Follow-ups
- Production deployments should disable `Auth:EnableDemoSignIn`, configure strong credentials or wire `Auth:Oidc` to an external identity provider (Keycloak, Entra ID, Okta), and persist DataProtection keys externally for multi-replica cookie sharing (see [ADR-0004](0004-docker-chiseled-deployment-strategy.md)).
