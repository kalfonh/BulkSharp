# BulkSharp roadmap

> **Last updated:** 2026-12-20. **Status source of truth:** this file. Now items, and Next items once approved, are
> mirrored as GitHub issues labelled `roadmap` with the `R-` ID in the title; if an issue and this file disagree, this file wins.
> **Why these items:** [docs/project/STATUS.md](docs/project/STATUS.md) (readiness scorecard) and
> [docs/project/system-map.md](docs/project/system-map.md). Design choices: [docs/project/decisions/](docs/project/decisions/).

**How to keep this file true:** a PR that starts, finishes or drops an item updates its status here in the same PR
(and `STATUS.md` if a readiness rating changes). A dropped item gets an ADR. Statuses: `proposed`, `approved`,
`in progress`, `done`, `dropped`.

**Claiming an item (people and AI tools alike):** every AI tool works as the owner's GitHub account, so the
assignee doesn't show who has an item. An item is taken when its issue has the `in progress` label or a linked open
PR; start only one that has neither. To claim it, add the `in progress` label, comment `Claimed by <tool name>`, then
push a branch named `r-<nnn>-<short-name>` (for example `r-005-field-lengths`) and open a draft PR that references
the issue right away. To release it, remove the label, comment `Released by <tool name>` and close the draft PR.

Four items were started by the owner on 2026-12-20, before the rest of this roadmap was reviewed: R-002 (README
install path and FAQ only), R-007 (cancel and crash-recovery tests), R-009 and R-012. Their PRs will be linked
here when opened.

## Summary

Ranked by value to a production adopter divided by effort. Sizes: **S** ≤ 1 day, **M** 2–5 days, **L** > 1 week.
"Moves" names the scorecard rows the item improves.

### Now (0.3.0: safe to install, safe to run on one instance, honest docs)

| Rank | ID | Title | Size | Moves | Breaking | Status | Issue / PRs |
|---|---|---|---|---|---|---|---|
| 1 | R-001 | Publish packages and symbols to nuget.org | S | Packaging, DX | No | proposed | [#6](https://github.com/kalfonh/BulkSharp/issues/6) |
| 2 | R-002 | Correct wrong and stale docs | S | DX, Project health | No | in progress (README install path and FAQ started 2026-12-20; other guides not yet) | [#7](https://github.com/kalfonh/BulkSharp/issues/7), PR pending |
| 3 | R-003 | Patch vulnerable dependencies, pin versions, audit transitive packages | S | Security, Packaging | No | done (EF Core and SourceLink patched in R-012; central pinning and transitive audit here) | [#8](https://github.com/kalfonh/BulkSharp/issues/8) |
| 4 | R-004 | Repo and CI hygiene (root build, least-privilege CI, templates, Dependabot, changelog) | S | Project health, DX, Security | No | done (root build, least-privilege CI, templates, Dependabot; Aspire 13.6.5, AppHost on net10.0 and built in CI) | [#9](https://github.com/kalfonh/BulkSharp/issues/9), [#31](https://github.com/kalfonh/BulkSharp/pull/31), [#46](https://github.com/kalfonh/BulkSharp/pull/46) |
| 5 | R-005 | Align field lengths and truncate stored error messages | S | Correctness, Durability | No | done | [#10](https://github.com/kalfonh/BulkSharp/issues/10), [#23](https://github.com/kalfonh/BulkSharp/pull/23) |
| 6 | R-006 | Gateway: stop retrying non-idempotent requests, honour its resilience options | S | Security, Correctness | No | done | [#11](https://github.com/kalfonh/BulkSharp/issues/11), [#34](https://github.com/kalfonh/BulkSharp/pull/34) |
| 7 | R-007 | SQL Server and multi-instance integration tests in CI | M | Correctness, Durability | No | in progress (cancel and crash-recovery tests started 2026-12-20) | [#12](https://github.com/kalfonh/BulkSharp/issues/12), PR pending |
| 8 | R-008 | Atomic operation claim and status-preserving updates | M | Correctness, Scalability | No | done | [#13](https://github.com/kalfonh/BulkSharp/issues/13), [#30](https://github.com/kalfonh/BulkSharp/pull/30) |
| 9 | R-009 | Supported schema lifecycle: EF migrations and SQL scripts, 0.1 → 0.2 → 0.3 upgrade | M | Data and schema | No | in progress (started 2026-12-20) | [#14](https://github.com/kalfonh/BulkSharp/issues/14), PR pending |
| 10 | R-010 | Cross-process cancellation | S | Correctness | No | done | [#15](https://github.com/kalfonh/BulkSharp/issues/15), [#33](https://github.com/kalfonh/BulkSharp/pull/33) |
| 11 | R-011 | Remove silent caps in signal lookup, row filtering and retry recount | S | Scalability, Correctness | No | done | [#16](https://github.com/kalfonh/BulkSharp/issues/16), [#24](https://github.com/kalfonh/BulkSharp/pull/24) |
| 12 | R-012 | Target .NET 9 and .NET 10 alongside .NET 8 | M | Packaging, Security | No | done (owner chose net8.0 + net9.0 + net10.0; see ADR 0004) | [#17](https://github.com/kalfonh/BulkSharp/issues/17), [#26](https://github.com/kalfonh/BulkSharp/pull/26) |

### Next (0.4.0: survives deploys and scales out)

| Rank | ID | Title | Size | Moves | Breaking | Status | Issue / PRs |
|---|---|---|---|---|---|---|---|
| 13 | R-013 | Instance-aware leases and recovery (incl. stuck `Validating`) | L | Durability, Scalability | Schema | proposed | — |
| 14 | R-014 | Shutdown interrupts instead of cancelling; resume from last persisted row | M | Durability | Behaviour | proposed | — |
| 15 | R-015 | Row execution contract: at-least-once with an idempotency key | M | Durability, Correctness | No | proposed | — |
| 16 | R-016 | Metrics, richer traces and health checks | M | Operability | No | proposed | — |
| 17 | R-017 | Built-in retention for events, row records and files | M | Operability, Data and schema | No | proposed | — |
| 18 | R-018 | Benchmarks and a repeatable 1M-row load test | M | Performance, Scalability | No | proposed | — |
| 19 | R-019 | Secure-by-default API: explicit anonymous opt-in, upload limits, per-operation access hook | M | Security | **Yes** | proposed | — |

### Later (1.0.0 and beyond)

| Rank | ID | Title | Size | Moves | Breaking | Status | Issue / PRs |
|---|---|---|---|---|---|---|---|
| 20 | R-020 | Public API baseline and 1.0 stability policy | M | API stability | Cleanup | proposed | — |
| 21 | R-021 | Durable database-backed scheduler as the default | L | Durability, Scalability | Behaviour | proposed | — |
| 22 | R-022 | PostgreSQL metadata provider | M | Capability | No | proposed | — |
| 23 | R-023 | Azure Blob Storage provider | M | Capability | No | proposed | — |
| 24 | R-024 | Excel (.xlsx) input format | M | Capability | No | proposed | — |
| 25 | R-025 | Message-queue scheduler adapters (Azure Service Bus, SQS, RabbitMQ) | L | Capability, Scalability | No | proposed | — |
| 26 | R-026 | Dashboard: stuck and interrupted operations, resume and cancel | M | Operability | No | proposed | — |
| 27 | R-027 | Hangfire scheduler adapter | M | Capability | No | proposed | — |
| 28 | R-028 | Parquet input format | M | Capability | No | proposed | — |

### Strategic bets (decide before 1.0; not scheduled)

| ID | Bet | Status |
|---|---|---|
| R-029 | Source generators instead of reflection dispatch (trimming / Native AOT) | proposed |
| R-030 | Narrow the product: keep or retire the Gateway package | proposed |
| R-031 | Transactional outbox for operation events | proposed |
| R-032 | Ship a ready-to-run BulkSharp server container | proposed |

## Release plan

| Release | Theme | Contents | Exit criteria |
|---|---|---|---|
| **0.3.0** | Installable, patched, correct on one instance | R-001 … R-012 | `dotnet add package BulkSharp` works from nuget.org; no High advisories in `--include-transitive` scan; SQL Server test job green; two racing instances leave no operation stuck (R-008 test); docs table in system map §6 all "accurate" |
| **0.4.0** | Survives deploys, scales out | R-013 … R-019 | Restart and rolling-deploy tests pass with no operation left `Running`/`Validating`; 3 instances process 50 operations concurrently with correct final states; OpenTelemetry metrics documented; retention on by default with documented windows |
| **1.0.0** | Stable API | R-020, R-021, decisions on R-029 … R-032 | Every scorecard row **Ready** or **Partly** with an accepted, documented limit; public API baseline committed; support policy published |

**What 1.0 means for API stability** (detailed in R-020):

- SemVer: no breaking change to a public type, member, HTTP route, contract or DB schema without a major version.
- The public C# surface is recorded in `PublicAPI.Shipped.txt` per package; CI fails on unrecorded changes.
- Removals are announced with `[Obsolete]` for at least one minor release first.
- `/openapi/v1.json` is frozen for 1.x; additive changes only. A breaking HTTP change means `/api/v2/...` routes.
- Schema changes ship as migrations and scripts with an upgrade path from every 1.x version.
- Supported runtimes: every .NET release in Microsoft support at the time of a BulkSharp release; a runtime is dropped in the first minor after it leaves support.

## Proposals

Evidence links: "STATUS" = [scorecard](docs/project/STATUS.md#scorecard), "Rn" = [Phase 2 evidence](docs/project/evidence/2026-12-20-phase2-repro.md), "S§n" = [system map](docs/project/system-map.md).

### Quick wins

#### R-001 Publish packages and symbols to nuget.org
- **Problem:** every install instruction points at nuget.org, where nothing exists; GitHub Packages needs a token even for public packages. Moves Packaging, DX.
- **Evidence:** S§5 distribution check (nuget.org 404); `ci.yml` publish job; `README.md:16`.
- **Scope:** `.github/workflows/ci.yml` publish job; `README.md`, `CONTRIBUTING.md` release section. Not breaking. **Owner action needed:** reserve the `BulkSharp` ID prefix and add a `NUGET_API_KEY` secret (nuget.org trusted publishing is an alternative).
- **Approach:** push `*.nupkg` and `*.snupkg` to nuget.org on `v*` tags; keep GitHub Packages as a second feed. Rejected: GitHub Packages only (consumers need auth); a manual push (not repeatable). See [ADR 0003](docs/project/decisions/0003-publish-to-nuget-org.md).
- **Size:** S, 1 PR. **Risk:** low; a mis-tagged release is permanent on nuget.org, so a first `0.3.0-preview.1` validates the pipeline. **Test:** install into a fresh console app from nuget.org only.
- **Value:** new adopters (the README works).

#### R-002 Correct wrong and stale docs
- **Problem:** seven guides name APIs that do not exist or describe behaviour the code does not have. Moves DX, Project health.
- **Evidence:** S§6 table (`faq.md`, `troubleshooting.md`, `exceptions.md`, `signal-service.md`, `production.md`, `state-machine.md`, `building-a-custom-dashboard.md`, `api-worker.md`, `CONTRIBUTING.md`, `SECURITY.md` supported versions; `ChannelsScheduler` docstrings).
- **Scope:** `docs/**`, XML docs in `ChannelsScheduler.cs`/`ChannelsSchedulerOptions.cs`. Not breaking.
- **Approach:** fix each item; add a warning to `production.md` that multiple instances are unsafe until R-008/R-013 ship. Add a CI step that fails when a guide references a type or member missing from `src/` (the identifier check used in Phase 1). Rejected: rewriting the docs site (not needed).
- **Size:** S, 2 PRs (fixes; doc-identifier check). **Risk:** low. **Test:** the new docs check.
- **Value:** new adopters, contributors.

#### R-003 Patch vulnerable dependencies, pin versions, audit transitive packages
- **Problem:** EF Core 8.0.0 brings `Microsoft.Data.SqlClient` 5.1.1 (High), `System.Formats.Asn1` 5.0.0 (High), `Microsoft.Extensions.Caching.Memory` 8.0.0 (High); floating `3.*`/`8.*`/`1.*` versions make builds non-reproducible and already pull .NET 11-era packages into net8 samples. Moves Security, Packaging.
- **Evidence:** S§5 vulnerability scan and build warnings.
- **Scope:** all `*.csproj`, new `Directory.Packages.props` (Central Package Management), `Directory.Build.props` (`NuGetAudit`, `NuGetAuditMode=all`). Not breaking for consumers (minimum dependency versions rise within 8.x).
- **Approach:** move to Central Package Management with exact versions; raise EF Core and friends to the latest 8.0.x patch; turn on transitive audit and make NU1902–NU1904 errors. Rejected: suppressing advisories.
- **Size:** S, 1 PR. **Risk:** low; patch-level updates. **Test:** full suite plus `dotnet list package --vulnerable --include-transitive` clean in CI.
- **Value:** production operators, security reviewers.

#### R-004 Repo and CI hygiene
- **Problem:** root `dotnet build` fails (AppHost needs .NET 9, itself out of support; on SDK 10 the build then fails on NuGet audit because the AppHost's `Aspire.Hosting.AppHost` 13.1.2 is High, GHSA-f7vh-h5g3-7jrh, and `Aspire.Dashboard.Sdk` 13.1.2 is Critical, GHSA-4g86-54fm-h9h8, reported by the R-012 work; CI never builds the AppHost, so this is invisible); CI grants `packages: write` to PR builds; no issue/PR templates, Dependabot, or "Unreleased" changelog section. Moves Project health, DX, Security.
- **Evidence:** S§5; `.github/` contains only `workflows/`.
- **Scope:** `global.json`, AppHost csproj (upgrade Aspire to a patched version, move to net10.0, and build it in CI), `ci.yml` permissions per job, `.github/ISSUE_TEMPLATE`, `.github/pull_request_template.md` (with "Roadmap item / STATUS impact" fields), `.github/dependabot.yml`, `CHANGELOG.md`. Not breaking.
- **Size:** S, 2 PRs. **Risk:** low. **Test:** CI green; `dotnet build BulkSharp.sln` succeeds on the pinned SDK.
- **Value:** contributors.

#### R-005 Align field lengths and truncate stored error messages
- **Problem:** the API accepts 200-char `operationName`/`createdBy`, the columns hold 100 (R7a); a long exception message makes the terminal write fail and the op stays `Validating` (R7b). Moves Correctness, Durability.
- **Evidence:** R7a, R7b; `BulkSharpDbContext.cs:25-30`; `WebApplicationExtensions.cs:559-563`; `BulkOperation.cs:82-90`.
- **Scope:** `BulkSharp.Api`, `BulkSharp.Core` (`BulkOperation`, `BulkRowRecord` setters), shared constants. Not breaking (no schema change; validation tightens to the real limit).
- **Approach:** one `BulkSharpLimits` class used by API validation and EF configuration; truncate error messages to the column length at the domain boundary. Rejected: widening columns now (needs R-009 first; can follow later).
- **Size:** S, 1 PR. **Risk:** low. **Test:** R7a/R7b become permanent SQL Server tests (needs R-007) plus unit tests.
- **Value:** production operators.

#### R-006 Gateway: stop retrying non-idempotent requests, honour its options
- **Problem:** one `POST /api/bulks` through the gateway reached the backend 3 times (R9); `HttpRetryCount` and circuit-breaker options are never read. Moves Security, Correctness.
- **Evidence:** R9; `src/BulkSharp.Gateway/ServiceCollectionExtensions.cs:62`.
- **Scope:** `BulkSharp.Gateway`. Not breaking (behaviour fix; options start working).
- **Approach:** configure the standard resilience handler from `BulkSharpGatewayOptions` and disable retries for unsafe methods (`DisableForUnsafeHttpMethods`). Rejected: an idempotency key on create (useful later, but larger: API + storage change).
- **Size:** S, 1 PR. **Risk:** low. **Test:** R9 as a Gateway unit test expecting 1 POST; option-binding tests.
- **Value:** gateway operators.

### Production hardening

#### R-007 SQL Server and multi-instance integration tests in CI
- **Problem:** no test touches SQL Server or more than one instance; EF tests use the InMemory provider, which does not enforce `rowversion`. Every Phase 2 defect slipped through this gap. Moves Correctness, Durability.
- **Evidence:** S§5; R1–R7 were found only with a real SQL Server.
- **Scope:** new `tests/BulkSharp.SqlServer.Tests` (Testcontainers for .NET, or a GitHub Actions `services:` SQL Server container); `ci.yml` job. Not breaking.
- **Approach:** port the Phase 2 reproductions as tests that assert the *correct* outcome, marked as known failures until R-008/R-010/R-013/R-014 land (xunit `Skip` is not allowed; use a separate "known-defects" category run that is expected to fail and is tracked here). Rejected: SQLite (does not model `rowversion` or SQL Server truncation).
- **Size:** M, 2 PRs. **Risk:** CI time (+2–3 min); flaky container start → use health-checked service container. **Test:** the suite itself.
- **Value:** contributors, everyone downstream.

#### R-008 Atomic operation claim and status-preserving updates
- **Problem:** racing instances leave 29/30 operations stuck or wrongly failed (R1), because the claim is read-then-write and `UpdateAsync` on conflict adopts the DB status and reports success. Moves Correctness, Scalability.
- **Evidence:** R1; `BulkOperationProcessor.cs:29-72`; `EntityFrameworkBulkOperationRepository.cs:34-61`.
- **Scope:** `IBulkOperationRepository` (new `TryClaimAsync(id, fromStatus, toStatus)`), EF and in-memory implementations, `BulkOperationProcessor`. Additive interface member (default implementation for custom repositories). Not breaking.
- **Approach:** claim with a conditional `UPDATE ... WHERE Id = @id AND Status = 'Pending'` (`ExecuteUpdateAsync`) and process only if one row changed; counter updates stay merge-on-conflict but status transitions never silently adopt another writer's state. See [ADR 0002](docs/project/decisions/0002-claim-operations-with-conditional-updates.md). Rejected: distributed lock (new infrastructure); SQL `sp_getapplock` (SQL Server-only, holds a connection).
- **Size:** M, 2 PRs. **Risk:** medium (core path); mitigated by R-007. **Test:** R1 scaled to 3 instances × 50 operations: every op ends `Completed`, each row runs once.
- **Value:** anyone running more than one worker.

#### R-009 Supported schema lifecycle
- **Problem:** no migrations or scripts; no upgrade path from 0.1 to 0.2 (`BulkOperationEvents`). Moves Data and schema.
- **Evidence:** `docs/guides/database-setup.md:7`; sample uses `EnsureCreated`.
- **Scope:** `BulkSharp.Data.EntityFramework` (migrations assembly, `BulkSharpDbContext`), new `db/` folder with idempotent SQL scripts generated from migrations, `database-setup.md`. Not breaking.
- **Approach:** ship EF Core migrations with a baseline matching 0.2.0 and an explicit 0.1 → 0.2 step; also publish `dotnet ef migrations script --idempotent` output per release for teams that run DDL through DBAs; optional `MigrateBulkSharpDatabaseAsync()` helper for dev. See [ADR 0005](docs/project/decisions/0005-schema-management.md). Rejected: `EnsureCreated` (no upgrades); DbUp-only scripts (duplicates the EF model).
- **Size:** M, 2 PRs. **Risk:** medium; must not conflict with hosts that inherit `BulkSharpDbContext` into their own migrations (documented path stays). **Test:** create 0.1 schema → apply scripts → run 0.3 suite; migrations-vs-model check in CI.
- **Value:** production operators, DBAs.

#### R-010 Cross-process cancellation
- **Problem:** cancel from the API process is ignored by the worker, which finished all 100 rows (R3). Also reported by the R-007 test work (2026-12-20, tests not yet merged): cancel is ignored while an operation is `Validating`, and cancelling a parallel operation marks in-flight and never-started rows `Failed` instead of leaving them unprocessed. Moves Correctness.
- **Evidence:** R3; `BulkOperationService.cs:147-156`; `ChannelsScheduler.cs:79-100`.
- **Scope:** `BulkSharp.Processing` row strategies. Not breaking.
- **Approach:** the worker re-reads operation status at each flush (already a DB round-trip) and cancels its own token when it sees `Cancelled`. Rejected: a pub/sub channel (new dependency).
- **Size:** S, 1 PR. **Risk:** low. **Test:** R3 asserts the worker stops within one flush interval.
- **Value:** API + worker deployments.

#### R-011 Remove silent caps
- **Problem:** signals search only the first 1000 waiting rows; row filtering caps at 10 000 matches; retry recount loads every row record into memory. Moves Scalability, Correctness.
- **Evidence:** `WebApplicationExtensions.cs:305, 407, 445`; `TypedBulkOperationProcessor.cs:345-370`.
- **Scope:** `BulkSharp.Api`, `IBulkRowRecordRepository` (aggregate query), EF/in-memory repositories. Additive. Not breaking.
- **Added to scope (owner, 2026-12-20):** retry submission and the eligibility check read only the first 1000 error records (`BulkRetryService.cs`), so "retry all" retried at most 1000 failed records. Fixed in the same PR.
- **Approach:** look up signals by the indexed `SignalKey`; page filters in SQL; recount with a grouped aggregate query.
- **Size:** S, 1–2 PRs. **Risk:** low. **Test:** 1 500 waiting rows, signal the last; 20 000-row filter; retry recount on 100k rows with bounded memory.
- **Value:** large-file users.

#### R-012 Target .NET 9 and .NET 10 alongside .NET 8
- **Problem:** `net8.0` is the only target and left support on 2026-11-10. Moves Packaging, Security.
- **Evidence:** STATUS "At a glance"; every `src/*/*.csproj`.
- **Scope:** all `src` projects (`TargetFrameworks`), tests run on both, CI SDK matrix, `global.json`, dependency versions per TFM. Not breaking.
- **Owner decision (2026-12-20):** target `net8.0;net9.0;net10.0`; pin SDK 10. Under SDK 10 the net8.0 build resolves EF Core 8.0.34, which clears the High SqlClient and Caching.Memory advisories (reported by the R-012 work). Done in [#26](https://github.com/kalfonh/BulkSharp/pull/26).
- **Original approach:** multi-target `net8.0;net10.0` in 0.3 so current users can move at their pace; drop `net8.0` in the first release after 1.0 or by 0.5, whichever is first. See [ADR 0004](docs/project/decisions/0004-target-frameworks.md). Rejected: `net10.0` only now (strands users mid-migration); adding `net11.0` (STS, add when a feature needs it).
- **Size:** M, 2 PRs. **Risk:** medium (dependency matrix). **Test:** full suite on both TFMs.
- **Value:** everyone.

#### R-013 Instance-aware leases and recovery
- **Problem:** recovery pages through results while marking them `Failed`, so it skips every other page (reported by the R-007 test work for scheduler stuck-op recovery and both passes of signal/orphan recovery; tests not yet merged); a starting instance fails peers' running operations; ops stuck in `Validating` are never recovered; "stuck" is judged from `StartedAt`, not liveness; recovery marks ops `Failed` instead of resuming. Moves Durability, Scalability.
- **Evidence:** R5; `OrphanedStepRecoveryService.cs:21, 72-115`; `ChannelsScheduler.cs:279-332`.
- **Scope:** `BulkOperation` (+ `OwnerInstanceId`, `LeaseExpiresAt`), migration (R-009), scheduler, recovery service. Schema change (additive). Behaviour change: recovery re-queues instead of failing.
- **Approach:** the claiming instance holds a lease renewed on each flush; recovery only touches operations whose lease expired, including `Validating`, and returns them to `Pending` with a resume point (R-014). Builds on [ADR 0002](docs/project/decisions/0002-claim-operations-with-conditional-updates.md). Rejected: keeping a hard-coded age threshold.
- **Size:** L, 3 PRs (lease column + renewal; recovery rewrite; remove old options with `[Obsolete]`). **Risk:** high; core recovery. **Test:** kill-a-worker test (process exit mid-run) with 3 instances; R5 inverted.
- **Value:** production operators.

#### R-014 Shutdown interrupts instead of cancelling; resume
- **Problem:** a graceful shutdown records `Cancelled` (terminal) and the import is lost (R4). Moves Durability.
- **Evidence:** R4; `BulkOperationProcessor.cs:100-104`; `ChannelsScheduler.cs:146-151`.
- **Scope:** `BulkSharp.Processing`, `BulkSharp.Core` (state machine), docs. Behaviour change.
- **Approach:** distinguish user cancellation from host shutdown; on shutdown, release the lease and return the op to `Pending`; on resume, skip rows that already have a terminal step record. See [ADR 0006](docs/project/decisions/0006-shutdown-is-not-cancellation.md). Rejected: a new public `Interrupted` status (more states for clients to handle; can be added later if needed).
- **Size:** M, 2 PRs. **Risk:** medium; relies on R-015 semantics for rows mid-flight. **Test:** stop host mid-run, restart, op completes with each row's success recorded once.
- **Value:** anyone who deploys during business hours.

#### R-015 Row execution contract: at-least-once with an idempotency key
- **Problem:** a row's side effect can run without a persisted success record (R6), so retry and resume repeat it; idempotency is only hinted in the FAQ. Moves Durability, Correctness.
- **Evidence:** R6; `RowRecordFlushService.cs`; `faq.md:32`.
- **Scope:** `BulkSharp.Core` (row context exposing a stable idempotency key `{operationId}:{rowNumber}:{stepIndex}`), processing, docs. Additive.
- **Approach:** document at-least-once delivery explicitly; give handlers a stable key so they can deduplicate downstream; persist "Running" before invoking a step when the operation opts in (`StrictRowTracking`), trading throughput for precision. Rejected: exactly-once (impossible across external systems).
- **Size:** M, 2 PRs. **Risk:** medium (API shape). **Test:** crash after side effect, before flush → retry sees the same key.
- **Value:** production operators, integrators.

#### R-016 Metrics, richer traces and health checks
- **Problem:** one trace span, no metrics, no health checks for the processing host. Moves Operability.
- **Evidence:** S§7 Surprise 13; `BulkSharpDiagnostics.cs`.
- **Scope:** `BulkSharp.Processing` (`Meter "BulkSharp"`: rows processed/failed, operation duration, queue depth, flush latency, recovery actions), spans per phase, `AddBulkSharpHealthChecks()` (DB reachable, scheduler running, queue not saturated). Additive.
- **Approach:** `System.Diagnostics.Metrics` and `ActivitySource` only; no OpenTelemetry dependency in libraries. Rejected: depending on OpenTelemetry packages in `src` (consumers choose exporters).
- **Size:** M, 2 PRs. **Risk:** low. **Test:** `MeterListener` assertions; health check tests.
- **Value:** production operators.

#### R-017 Built-in retention
- **Problem:** events can't be pruned by hosts (internal class); row records and stored files have no retention. Moves Operability, Data and schema.
- **Evidence:** S§7 Surprise 10; `EntityFrameworkBulkOperationEventStore.cs:18, 79`.
- **Scope:** `IBulkRetentionStore` (or `PruneAsync` on the public interfaces), a `BulkSharpRetentionService` hosted service with `RetentionOptions` (events, row records, files; off by default in 0.4, documented), EF/in-memory/storage implementations. Additive.
- **Approach:** batched deletes (`ExecuteDeleteAsync` in chunks) for terminal operations older than the window. Rejected: leaving it to the host (proven unusable).
- **Size:** M, 2 PRs. **Risk:** medium (deletes data); dry-run mode and logs. **Test:** retention on SQL Server with 100k rows; never touches non-terminal ops.
- **Value:** production operators.

#### R-018 Benchmarks and a repeatable load test
- **Problem:** no performance numbers exist in the repo; the only baseline is this review's manual run. Moves Performance, Scalability.
- **Evidence:** Phase 2 throughput table.
- **Scope:** `benchmarks/BulkSharp.Benchmarks` (BenchmarkDotNet: CSV/JSON parsing, validation pipeline, flush batching), `tools/loadtest` (1M rows against SQL Server, reports rows/s and peak memory), manual `workflow_dispatch` job. Not breaking.
- **Size:** M, 2 PRs. **Risk:** low. **Test:** results committed to `docs/project/evidence/` per release.
- **Value:** adopters sizing hardware; contributors guarding regressions.

#### R-019 Secure-by-default API
- **Problem:** endpoints are anonymous unless a policy is passed; no per-operation access control; Kestrel's default 30 MB body limit silently conflicts with the 100 MB `MaxFileSizeBytes` (guess, to verify). Moves Security.
- **Evidence:** `WebApplicationExtensions.cs:54-84`; STATUS Security row.
- **Scope:** `BulkSharp.Api`, `BulkSharp.Gateway`, `BulkSharp.Dashboard`, docs. **Breaking:** calling `MapBulkSharpEndpoints()` without a policy will require an explicit `AllowAnonymous()`-style opt-in.
- **Approach:** require a policy or explicit anonymous opt-in; set the create/validate endpoints' request size limit from `MaxFileSizeBytes`; add an optional `IBulkOperationAccessPolicy` consulted on per-operation reads and actions (default allows all, so not breaking). Rejected: built-in ownership rules (hosts' tenancy models differ).
- **Size:** M, 2 PRs. **Risk:** medium (breaking default); `[Obsolete]` warning in 0.3, enforced in 0.4. **Test:** unauthenticated host fails fast at startup; 150 MB upload rejected with 413 and a clear message.
- **Value:** security reviewers, multi-tenant hosts.

### Capability growth

| ID | Proposal | Approach in brief | Size | Depends on |
|---|---|---|---|---|
| R-021 | Durable DB-backed scheduler as default | Workers claim `Pending` rows with leases (R-008, R-013) instead of an in-memory channel; channel stays as a latency optimisation. Strong candidate to become the default in 1.0. | L, 3 PRs | R-008, R-013 |
| R-022 | PostgreSQL metadata provider | `BulkSharp.Data.EntityFramework.PostgreSql` with Npgsql; `xmin` as concurrency token; own migrations. | M | R-009 |
| R-023 | Azure Blob Storage provider | `BulkSharp.Files.AzureBlob`, modelled on the S3 package and the existing guide example. | M | — |
| R-024 | Excel (.xlsx) input | `IDataFormatProcessor<T>` streaming with a forward-only reader; header mapping shared with CSV attributes. | M | — |
| R-025 | Message-queue scheduler adapters | `IBulkScheduler` implementations for Azure Service Bus, SQS, RabbitMQ; DB lease remains the correctness guard. | L | R-008, R-013 |
| R-026 | Dashboard: stuck/interrupted ops | Views for lease-expired and interrupted operations with resume/cancel actions; metrics panel. | M | R-013, R-014, R-016 |
| R-027 | Hangfire scheduler adapter | `UseHangfire()` enqueues a job per operation. | M | R-008 |
| R-028 | Parquet input | `Parquet.Net` row-group streaming processor. | M | — |

Each gets the full proposal format (problem, evidence, scope, approach, risk, value) when it moves to Next.

### Strategic bets

**R-029 Source generators instead of reflection dispatch.** *For:* removes `MakeGenericMethod`/`Invoke` on the hot path (`BulkOperationProcessor.cs:149-178`), enables trimming and Native AOT for workers, and turns discovery errors into compile errors. *Against:* large change to discovery and DI registration; generator maintenance cost; little measured benefit until R-018 shows reflection matters. *Recommendation:* decide after R-018's numbers.

**R-030 Keep or retire the Gateway.** *For keeping:* real multi-service use case, already contract-tested. *Against:* it is a second HTTP surface to secure and keep in parity (R9, dead options), and YARP or an API gateway covers routing. *Recommendation:* keep through 1.0 only if a known adopter uses it; otherwise mark it preview and exclude it from the 1.0 stability promise.

**R-031 Transactional outbox for events.** *For:* events are dispatched after the state write with no outbox, so a crash between them loses the event; an outbox gives at-least-once notifications. *Against:* requires a shared transaction between status updates and event inserts across repositories; only matters for hosts that act on events. *Recommendation:* do it with R-021 if the DB-backed scheduler is adopted, since both need the same transactional unit.

**R-032 Ready-to-run server container.** *For:* lowers adoption cost (API + worker + dashboard image configured by environment). *Against:* BulkSharp's value is user-written operations in the host's code, which a generic image cannot contain; adds release and CVE-patching duties for an image. *Recommendation:* do not build; keep improving the samples instead.
