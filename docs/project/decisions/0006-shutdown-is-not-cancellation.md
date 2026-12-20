# 0006. Host shutdown interrupts operations; it does not cancel them

- **Status:** Proposed
- **Date:** 2026-12-20
- **Roadmap:** R-014

## Context

After `ShutdownTimeout`, `ChannelsScheduler` cancels its workers (`ChannelsScheduler.cs:146-151`) and the processor
maps any `OperationCanceledException` to `MarkCancelled` (`BulkOperationProcessor.cs:100-104`). A deploy therefore
records a terminal, user-looking `Cancelled` status and the import cannot be resumed (Phase 2, R4).

## Decision

Separate the two causes. A user's cancel stays `Cancelled`. Host shutdown releases the operation's lease and
returns it to `Pending`, with its existing row records kept; on the next claim the processor skips rows that have a
terminal step record and continues. No new public status is added for now.

## Alternatives

- **New `Interrupted` status:** clearer to observers, but every client and the dashboard must handle it. Can be
  added later if users ask; deferred.
- **Mark `Failed` and let users retry:** loses progress, and retry only covers failed rows. Rejected.

## Consequences

Depends on the row contract in R-015: rows that ran but were not recorded run again, so at-least-once semantics
must be documented. Event consumers will see `Validating`/`Running` events more than once for a resumed operation.
