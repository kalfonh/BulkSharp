# 0002. Claim operations with conditional updates and leases

- **Status:** Proposed
- **Date:** 2026-12-20
- **Roadmap:** R-008, R-013 (and R-021 later)

## Context

An operation is claimed by reading it, checking `Status == Pending`, then saving `Validating`
(`BulkOperationProcessor.cs:29-72`). On a `rowversion` conflict, `EntityFrameworkBulkOperationRepository.UpdateAsync`
reloads, adopts the database status, saves again and reports success (`:34-61`), so the losing writer carries on.
With two instances racing, 29 of 30 operations ended stuck in `Validating` or wrongly `Failed` (Phase 2, R1).
Recovery has no notion of ownership: a starting instance fails a peer's running operation (R5).

## Decision

1. **Claim:** add `TryClaimAsync(id, expected, next, instanceId, leaseUntil)` to `IBulkOperationRepository`,
   implemented in EF as one `ExecuteUpdateAsync` with `WHERE Id = @id AND Status = @expected`. Only the caller
   that changed one row processes the operation. Ships with a default interface implementation so custom
   repositories keep compiling.
2. **Status transitions are never merged:** on a concurrency conflict, counters may still be merged, but a
   status transition is retried against the fresh state through the domain guard, and an illegal transition
   surfaces as a failure instead of a silent no-op.
3. **Lease (R-013):** the owner records `OwnerInstanceId` and `LeaseExpiresAt`, renewed on each flush.
   Recovery acts only on expired leases, in any non-terminal state including `Validating`.

## Alternatives

- **Distributed lock (Redis, etc.):** new infrastructure for every adopter. Rejected.
- **`sp_getapplock`:** SQL Server-specific and holds a connection for the whole operation. Rejected.
- **External queue for ownership:** queues deliver at least once, so a DB guard is still needed. Kept as an
  optional transport (R-025), not as the correctness mechanism.

## Consequences

- One extra conditional `UPDATE` per claim and per flush (lease renewal); negligible next to row writes.
- Requires a schema change for the lease columns (R-009 must land first).
- Makes a DB-backed scheduler (R-021) a small step: workers can poll by claiming.
