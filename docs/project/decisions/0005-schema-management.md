# 0005. Schema management: EF Core migrations plus idempotent SQL scripts

- **Status:** Proposed
- **Date:** 2026-12-20
- **Roadmap:** R-009

## Context

No migrations ship (`docs/guides/database-setup.md:7`). Hosts either fold `BulkSharpDbContext` into their own
migrations or call `EnsureCreated`, which cannot upgrade. 0.2.0 added `BulkOperationEvents` with no upgrade step
from 0.1. Planned work (R-013 leases) needs further schema changes.

## Decision

- Ship EF Core migrations for `BulkSharpDbContext` in `BulkSharp.Data.EntityFramework`, starting from a
  baseline equal to the 0.1.0 schema, then 0.2.0, then each later release.
- Attach `dotnet ef migrations script --idempotent` output for every release (in the repo under `db/` and on the
  GitHub release) for teams whose DBAs apply DDL.
- Keep the documented path for hosts that inherit `BulkSharpDbContext` into their own context and migrations.
- Provide `MigrateBulkSharpDatabaseAsync()` for development and samples; recommend scripts for production.

## Alternatives

- **`EnsureCreated` only:** no upgrades. Rejected.
- **Hand-written SQL with DbUp:** duplicates the EF model and drifts. Rejected.
- **Scripts only, no migrations:** loses `dotnet ef` tooling for adopters who use it. Rejected.

## Consequences

CI checks that the model has no pending changes and that scripts apply cleanly from 0.1 to the current version
against SQL Server (needs R-007). A future PostgreSQL provider (R-022) needs its own migration set.
