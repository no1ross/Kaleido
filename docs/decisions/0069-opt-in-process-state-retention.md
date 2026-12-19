# 0069. Purge terminal Process state only by explicit, bounded service/version scope

- **Status:** Accepted
- **Date:** 2026-12-19
- **Related:** #555, #552, ADR 0010, ADR 0023, ADR 0033, ADR 0036, ADR 0049

## Context

A process context stores only current resumable state; Process events record its history. The
Process context stores have no retention operation, so completed and failed state grows without
bound. Different service versions and hand-off participants can share a database and a process id,
but each keeps a separate `ProcessKey(processor, version, id)` (#552). An origin in `HandOff` can
become active again if its target hands the process back. Deleting it merely because it is old
would lose the continuation.

## Decision

1. A Process host opts in to `AddProcessPurge()`. `AddProcess()` alone never schedules deletion.
   One Process-owned background service runs an immediate bounded sweep and then a daily sweep
   by default, driven by the host's `TimeProvider`. There is no framework admin HTTP endpoint or
   provider-specific hosted service.
2. `Kaleido:Process:Purge` overlays code settings. The default retention is 90 days after the
   **last persisted update**, not after creation. Batch size (500) and maximum batches per run
   (20) are bounded and configurable; a sweep shares that budget across versions. The active
   service's version is included automatically. The host may explicitly allowlist additional
   retired versions **of the same service**; no other service is scanned.
3. `IProcessContextStore.PurgeEndedAsync(scope, cutoff, maxCount, cancellationToken)` is a required
   bounded store operation. The store selects and atomically deletes at most the requested number
   of contexts matching the exact processor/version, `UpdatedUtc <= cutoff`, and state `Complete`
   or `BusinessFailure`. It never deletes `HandOff` (which may return), Active or awaiting state,
   newer state, a different processor/version, Process events, the outbox, or idempotency data.
   Built-in in-memory, SQLite and MongoDB stores implement their own native storage operation;
   **only** the Process runtime owns its scheduler. Adding the method is an intentional pre-1.0
   source break for consumer-authored stores, whether or not a host opts in.
4. SQLite deletes parent Process contexts with cascading removal of their child state rows in a
   single bounded statement. MongoDB writes top-level state and UTC update ticks on new records
   and indexes those fields for a bounded query and version-fenced conditional deletion. No
   pre-feature MongoDB documents are backfilled or scanned: per owner pre-release decision,
   such documents are not eligible for automatic purge until saved in the new format.

## Consequences

A purged Process state read returns 404; a continuation of that missing process fails with
`pro_process_not_found`. Historical events are not purged by this operation. Hand-off origins
remain indefinitely unless a separately designed, provably safe lifecycle handles return paths;
this is deliberate residual growth, not an invitation to delete them blindly. An uninstalled
scheduler makes no changes even though stores implement the method. An operator may configure
older versions to clean, but a retiring version not selected by any running host will keep its
state. SQLite and custom schema upgrades require a deliberate database migration; the framework
never truncates an existing database. Tests delete only their own disposable records, never user
or deployment data.
