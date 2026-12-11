# ADR-0007: Cryptographic Event Hash Chaining & Integrity Verification

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

DocumentaWeb persists domain state exclusively as an append-only stream of `StoredEventDocument` records in MongoDB (`MongoStore`) or memory (`InMemoryEventStore`). While optimistic concurrency (`ux_aggregate_version`) prevents unintended concurrent overwrites, an append-only store without cryptographic linkage cannot detect direct out-of-band tampering in MongoDB (e.g., modifying `Payload`, `EventType`, `TimestampUtc`, `Version`, or deleting/reordering stored events).

To satisfy PRD **F2** (Tamper-Evident Audit Log), the event store must chain persisted events with SHA-256 hashes (`PreviousHash` and `EventHash`), expose `VerifyIntegrityAsync()` on `IEventStore`, and surface audit verification in both the `/status` UI and `Documenta.Console`. At the same time, the design must preserve compatibility with standalone single-node MongoDB `8.0` deployments (which do not support multi-document ACID transactions) and provide a safe upgrade path for pre-F2 databases containing unhashed legacy events.

## Decision

1. **Per-Aggregate Linear Hash Chaining:**
   - Each `AggregateId` forms an independent linear hash chain starting at `Version = 0`.
   - When appending events in `SaveEventsAsync`, the store resolves the latest `StoredEventDocument` for that `AggregateId` (already fetched for expected-version concurrency checks), seeds `PreviousHash` from `latest.EventHash` (or `GenesisHash` if no hashed prior event exists), and links every event in the batch sequentially (`v(n).PreviousHash = v(n-1).EventHash`).
   - Database-layer atomicity is already guaranteed per aggregate by the unique compound index `ux_aggregate_version` on `(AggregateId, Version)` (ADR-0003), preventing concurrent writers from forking an aggregate's chain even on standalone MongoDB without replica-set transactions.
   - Per-aggregate scoping also isolates tamper blast radius: altering an event in Aggregate A flags Aggregate A without invalidating unrelated Aggregate B.

2. **Genesis Hash, Canonical Preimage & Timestamp Normalization:**
   - **Genesis `PreviousHash`:** `EventHashCalculator.GenesisHash` is `64` `'0'` hex characters (`"0000000000000000000000000000000000000000000000000000000000000000"`), unambiguously distinguishing a hashed genesis event from legacy unhashed records whose `PreviousHash` is empty/missing.
   - **Canonical Preimage:**
     ```text
     PreviousHash|AggregateId|Version|EventType|Payload|TimestampUtc
     ```
     using `|` field delimiters, hyphenated GUID format (`"D"`), invariant integer `Version`, UTF-8 byte encoding, and lowercase 64-character SHA-256 hex output (`Convert.ToHexStringLower`).
   - **UTC Millisecond Normalization:** `DateTimeOffset.UtcNow` carries 100-nanosecond (7-digit) ticks, whereas MongoDB BSON `DateTime` truncates to millisecond (3-digit) precision. Both `MongoStore` and `InMemoryEventStore` normalize write timestamps via `EventHashCalculator.NormalizeTimestampUtc` before persisting and hashing, and `EventHashCalculator.FormatTimestampUtc` formats `TimestampUtc` as `yyyy-MM-ddTHH:mm:ss.fffZ` (invariant UTC). This eliminates false-positive verification mismatches after BSON round-tripping.

3. **Secure-by-Default Unhashed-Event Policy & Legacy Opt-In:**
   - `IEventStore.VerifyIntegrityAsync(CancellationToken)` defaults to `allowLegacyUnhashed: false`: any unhashed event (`PreviousHash` or `EventHash` null/empty) is flagged as compromised (`Missing cryptographic hash (unhashed or stripped event).`) so an attacker cannot bypass detection by stripping hash fields from stored documents.
   - Callers migrating databases created prior to F2 can explicitly invoke `VerifyIntegrityAsync(allowLegacyUnhashed: true)` (or pass `--allow-legacy` in the CLI). Even with `allowLegacyUnhashed: true`, unhashed events are only tolerated as a contiguous version-continuous prefix before the first hashed event; unhashed events appearing *after* a hashed event, or documents with only one of `PreviousHash`/`EventHash` populated, are always rejected as compromised.

4. **Audit Verification Surfaces & Compose Operations:**
   - **Web UI (`/status`):** `Status.razor` exposes a **"Verify Audit Chain"** action backed by `IEventStore.VerifyIntegrityAsync()`, rendering verification metrics (`TotalEventsChecked`, `VerifiedEvents`, `UnhashedEvents`, `AggregatesChecked`, `VerifiedAtUtc`) and a detailed table of any `CompromisedEvents` (`AggregateId`, `Version`, `EventType`, `Reason`, `ExpectedHash`, `ActualHash`).
   - **CLI (`Documenta.Console`):** `documenta verify-chain` (supporting `--connection` / `-c`, `--database` / `-d`, `--collection`, `--allow-legacy`, and `--json`) verifies the MongoDB event store directly and exits with deterministic codes (`0` = valid, `1` = compromised/tampered, `2` = configuration, usage, or connectivity error).
   - **Compose Ops (`compose.yaml`):** The `console` service (`profiles: [tools]`) inherits the same `ConnectionStrings__MongoDb` and `MongoDb__DatabaseName` environment variables as `web` so `docker compose --profile tools run --rm console verify-chain` resolves the Compose MongoDB instance automatically.

## Alternatives Considered

- **Global Single Hash Chain Across All Aggregates:** Would serialize all writes across unrelated aggregates or produce hash forks under concurrent writes on standalone MongoDB `8.0` (where multi-document transactions are unsupported without a replica set). Also creates a single global failure domain where tampering with one document invalidates every subsequent event across all documents.
- **Hashing Unnormalized `DateTimeOffset` Ticks (`"O"` format):** Sub-millisecond ticks are lost when persisted as MongoDB BSON `DateTime` values, causing every event written by `MongoStore` to fail `VerifyIntegrityAsync()` upon read-back.
- **Tolerating Unhashed Events by Default:** Would silently allow hash-stripping downgrade attacks where an attacker modifies a document and deletes its `PreviousHash`/`EventHash` fields.

## Consequences

### Positive
- Direct database tampering (modifying `Payload`, `EventType`, `TimestampUtc`, `AggregateId`, `Version`, `PreviousHash`, or `EventHash`, or deleting intermediate events) is detected deterministically with exact `(AggregateId, Version)` attribution.
- Works identically on `MongoStore` (standalone MongoDB `8.0` or replica set) and `InMemoryEventStore` with zero extra database round-trips on writes.
- Operators and auditors have both an interactive UI control (`/status`) and a scriptable CI/cron CLI (`documenta verify-chain`) with machine-readable JSON output and exit codes.

### Trade-offs & Follow-ups
- Per-aggregate chaining does not cryptographically order events *across* different aggregates or prevent truncation of an entire aggregate's tail (the very last event(s) of a stream) without an external anchor. If cross-aggregate or tail-truncation guarantees are required in the future, a periodic external checkpoint (e.g., signing or anchoring aggregate tip hashes / Merkle roots outside the MongoDB database) can layer cleanly onto `EventHash`.
- The `/status` UI calls `VerifyIntegrityAsync()` with strict defaults (`allowLegacyUnhashed: false`); deployments upgrading pre-F2 databases should either run `documenta verify-chain --allow-legacy` during migration or backfill/re-anchor legacy streams.
