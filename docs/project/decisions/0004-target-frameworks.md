# 0004. Target frameworks and runtime support policy

- **Status:** Accepted (amended by the owner, 2026-12-20: `net9.0` is kept)
- **Date:** 2026-12-20
- **Roadmap:** R-012, R-020

## Context

All packages target `net8.0` only. Per the .NET release index
(https://github.com/dotnet/core/blob/main/release-notes/releases-index.json, read 2026-12-20), .NET 8 and .NET 9
both reached end of support on 2026-11-10; .NET 10 (LTS) and .NET 11 (STS) are supported until 2028-11-14.
Adopters on .NET 8 still exist and need time to move.

## Decision

- 0.3.0 multi-targets `net8.0;net9.0;net10.0`. `net8.0` and `net9.0` stay only as a migration window and are
  dropped in 0.5.0 or the first release after 1.0, whichever comes first.
- The owner chose to keep `net9.0` despite it being out of support (decision card, 2026-12-20), so .NET 9 apps get
  a build tested on their runtime. Implemented in [#26](https://github.com/kalfonh/BulkSharp/pull/26).
- Add `net11.0` only when a feature needs an API from it.
- Policy from 1.0: support every .NET release in Microsoft support at release time; drop a runtime in the first
  minor release after it leaves support. Move the Aspire AppHost sample off `net9.0`.

## Alternatives

- **`net10.0` only now:** cleanest, but strands users who have not migrated. Rejected for 0.3.
- **Keep `net8.0` only:** consumers on a supported runtime get no tested build, and dependencies pinned to 8.x
  stop receiving fixes. Rejected.
- **`net8.0;net10.0`:** one CI leg fewer, and the `net8.0` asset runs on .NET 9. Proposed first; the owner
  preferred a tested `net9.0` build.

## Consequences

CI tests each TFM in its own matrix leg; per-TFM dependency versions where Microsoft.Extensions/EF Core major versions differ.
