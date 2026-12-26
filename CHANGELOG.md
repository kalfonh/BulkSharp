# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- `net9.0` and `net10.0` targets for every package, alongside `net8.0`. Each target depends on
  the matching major release of `Microsoft.Extensions.*` and EF Core
- CI builds and tests each target framework in its own job
- EF Core migrations for the built-in `BulkSharpDbContext`: `InitialCreate` (the 0.1.0
  schema) and `AddOperationEvents` (the 0.2.0 `BulkOperationEvents` table and
  `BulkOperations.NotificationOptionsJson` column)
- `MigrateBulkSharpDatabaseAsync()` on `IServiceProvider` and `BulkSharpDbContext`, which
  applies pending migrations and adopts databases created by `EnsureCreated`, so a 0.1.0
  database is upgraded in place
- SQL scripts in the package's `sql/` folder: an idempotent full schema script and
  `upgrade-0.1.0-to-0.2.0.sql`
- Database Setup guide section on upgrading from 0.1.0 to 0.2.0
- Issue templates for bug reports and feature requests, a pull request template with
  roadmap and STATUS fields, and Dependabot version updates for NuGet packages and GitHub
  Actions (R-004)
- `BulkSharpLimits` (`BulkSharp.Core.Constants`): the maximum length of every persisted text
  field. The Entity Framework model, the HTTP API and the operation service all read it
  (R-005)
- `BulkRowRecordQuery.SignalKeyPrefix` and `BulkRowRecordQuery.MaxPageSize`
- `IBulkRowRecordRepository.QueryDistinctRowNumbersAsync(BulkRowRecordQuery)` to page the rows that match a filter,
  and `IBulkRowRecordRepository.CountRowsByLatestStepStateAsync(Guid)` to count rows by their latest step state. Both
  have default implementations, so existing custom repositories keep compiling; the in-memory and Entity Framework
  repositories override them, and the EF versions run in SQL

- `IBulkOperationRepository.TryClaimAsync(id, expectedStatus, newStatus)`, with a default
  implementation so existing custom repositories keep compiling. The default reads then writes
  and is not atomic across processes; override it if several workers share your store
- `BulkOperation.CanTransition(from, to)`, the state machine's allowed transitions
- `BulkOperationConflictException`
- `BulkRowRecord.MarkPending()`, used for rows interrupted by a cancel
### Changed
- Building the repository requires the .NET 10 SDK (`global.json`)
- `BulkSharp.Data.EntityFramework` on `net8.0` now depends on EF Core 8.0.34 (was 8.0.0),
  which drops the High-severity `Microsoft.Data.SqlClient` 5.1.1 and
  `Microsoft.Extensions.Caching.Memory` 8.0.0 advisories that the .NET 10 SDK's transitive
  NuGet audit reports
- The Production sample applies migrations at startup instead of dropping and recreating its
  database
- `dotnet build` and `dotnet test` at the repository root build every project, including the
  Aspire AppHost sample, which now targets `net10.0`; CI builds it on every framework leg (R-004)
- CI restores, builds and tests `BulkSharp.sln` instead of a hand-kept project list, and
  grants `packages: write` only to the tag-only publish job; pull request builds get read-only
  repository access (R-004)
- Gateway: out-of-range resilience options throw `ArgumentOutOfRangeException` from
  `AddBulkSharpGateway`: `HttpTimeout` outside 10 ms to 12 hours (including
  `Timeout.InfiniteTimeSpan`), negative `HttpRetryCount`, `CircuitBreakerFailureThreshold`
  below 2, `CircuitBreakerBreakDuration` outside 0.5 s to 1 day. These values were ignored
  before (R-006)
- `IBulkOperationService.CreateBulkOperationAsync` throws `ArgumentException` when the
  operation name, `createdBy` or file name is longer than its column, before anything is
  written. With SQL Server these values already failed; with in-memory storage they used to be
  accepted
- `BulkSharpOptions.ServiceName` longer than 200 characters (the `Source` column) now fails
  options validation at startup
- Every package version is pinned in `Directory.Packages.props` (Central Package Management);
  `Directory.Build.targets` is gone and project files reference packages without versions. The
  floating `AWSSDK.S3 3.*`, `Microsoft.Extensions.Http.Resilience` and
  `Microsoft.Extensions.ServiceDiscovery` versions are now exact (3.7.511.8; 8.10.0, 9.10.0 and
  10.11.1; 8.2.2, 9.5.2 and 10.11.1), so the packages' minimum dependency versions no longer
  change from build to build (R-003)
- Restore audits transitive packages on every target framework (`NuGetAuditMode=all`), and any
  advisory fails the build. The samples' net8.0 `Microsoft.Extensions.Hosting`,
  `Logging.Console` and `DependencyInjection` move to 8.0.1 to drop `System.Text.Json` 8.0.0, and
  their OpenTelemetry packages are pinned to the 1.20 line, the last with a net8.0 dependency
  group (R-003)
- Dependency updates: `CsvHelper` 30.1.0 (from 30.0.1), `Swashbuckle.AspNetCore` 6.9.0 (from
  6.6.2), and on net8.0 `Microsoft.Extensions.DependencyInjection.Abstractions` 8.0.2,
  `Hosting.Abstractions` 8.0.1, `Logging.Abstractions` 8.0.3 and `Options` 8.0.2 (from 8.0.0).
  These raise the packages' minimum dependency versions. Test tooling moves to xunit 2.9.3,
  `xunit.runner.visualstudio` 2.8.2, Moq 4.21.0, FluentAssertions 6.12.2 and
  `Microsoft.NET.Test.Sdk` 17.14.2

- Tests that mock `IBulkOperationRepository` with Moq need a setup for `TryClaimAsync`: Moq
  does not run default interface members, so an unset claim returns `false` and the processor
  skips the operation
### Fixed
- Several instances picking up the same `Pending` operation no longer leave it stuck in
  `Validating` or wrongly `Failed`: the processor claims it with one conditional update and
  only the winner processes it (R-008, #13)
- With the in-memory store, a worker racing for a `Pending` operation could skip the claim
  and process the operation a second time (rows counted twice, or the operation ending
  `Failed` with "Cannot transition from Running to Running"). Every worker shares the same
  live operation there, and the processor read its status once per check, so another
  worker's claim could land between two checks. The processor now decides from a single
  read. The Entity Framework store was not affected
- A retry is now claimed like a first run: the processor moves the operation from `Retrying` to
  `Running` with `TryClaimAsync`, and only the worker whose claim succeeds runs it. Before, every
  worker that received the same retry (a re-queue, or several instances) ran the retried rows,
  and the operation could end `Failed` with "Cannot transition from Running to Running"
- The Entity Framework repository no longer adopts another writer's status on a concurrency
  conflict and reports success. A status that cannot follow the stored one raises
  `BulkOperationConflictException`; the processor then stops and keeps the other writer's
  status, saving only its row counters. A worker writing to an operation that another process
  cancelled now stops at its next progress write instead of running every row
- A cancel saved by another process now stops the worker: it re-reads the status at each flush
  (every `FlushBatchSize` rows sequentially, about every second in parallel mode, and at each
  validation batch) and stops when it sees `Cancelled` (R-010, #15)
- `CancelBulkOperationAsync` now cancels operations that are still `Validating`
- Rows interrupted by a cancel are no longer recorded as failed ("A task was canceled.") or
  counted in `FailedRows`; their row records go back to `Pending`. Steps are no longer retried
  after the operation is cancelled
- In parallel mode, a row record written by a periodic flush while its row was still running
  could stay `Running` after the row finished; it is now written again with its final state
- Gateway: write requests (`POST`, `PUT`, `PATCH`, `DELETE`) to a backend are no longer
  retried. Before, one `POST /api/bulks` could reach a backend three times after transient
  failures and create duplicate operations. Safe methods are still retried (R-006)
- Gateway: `HttpRetryCount`, `CircuitBreakerFailureThreshold` and
  `CircuitBreakerBreakDuration` now take effect; they were ignored and library defaults
  applied. `HttpRetryCount = 0` turns retries off (R-006)
- Gateway: `HttpTimeout` now sets the resilience pipeline's attempt and total timeouts.
  Before, a fixed 10-second attempt timeout cut off slower backend calls, such as large
  uploads, whatever `HttpTimeout` said (R-006)
- Gateway: a resilience handler added to every `HttpClient` with `ConfigureHttpClientDefaults`
  (Aspire service defaults do this) is removed from the gateway's backend clients, which
  would otherwise still retry writes with library defaults. Other default handlers stay (R-006)
- `POST /api/bulks` accepted 200-character `operationName` and `createdBy` values for
  100-character columns, so the request passed validation and then failed in SQL Server with
  a 500. It now returns 400 above 100 characters, and also rejects file names longer than the
  200-character `FileName` column (R-005, #10)
- A failure with a message longer than 2000 characters made the final status write fail and
  left the operation stuck in `Validating` or `Running`. Error messages on operations and row
  records, and event feed messages, are now truncated to their column length and end with `…`
  (R-005, #10)
- Signal endpoints (`POST /api/bulks/{id}/signal/{key}` and `.../fail`) found the waiting row only among the first
  1000 waiting rows of an operation and returned 404 for later rows. They now look the row up by its indexed signal
  key, and the key must match exactly: signalling `a` no longer completes a row waiting on `a:5`
- `GET /api/bulks/{id}/rows` with a `state`, `stepName` or `rowId` filter stopped at 1000 matching records, so later
  rows were missing and `totalCount` was too low. The filtered rows are now paged in the store
- `GET /api/bulks/{id}/rows` dropped steps when a page of rows held more than 1000 records (for example 200 rows with
  five or more steps each)
- Retry recounted successful and failed rows by loading every row record of the operation into memory; it now uses
  a grouped aggregate query
- Retrying all failed rows (`POST /api/bulks/{id}/retry`, `IBulkRetryService.RetryFailedRowsAsync`) read only the
  first 1000 error records, so at most 1000 failed records were retried. Every failed row is now submitted. The
  eligibility check (`CanRetryAsync`) had the same limit and could report "no retryable failed rows" when the first
  1000 errors were validation failures

### Security
- The Aspire AppHost sample moves from Aspire 13.1.2 to 13.6.5, past the High
  `Aspire.Hosting.AppHost` advisory (GHSA-f7vh-h5g3-7jrh) and the Critical
  `Aspire.Dashboard.Sdk` advisory (GHSA-4g86-54fm-h9h8), and pins `Microsoft.Bcl.Cryptography`
  10.0.16 over the vulnerable 10.0.14 that Aspire.Hosting.SqlServer brings in
- The Aspire AppHost sample pins `YamlDotNet` 18.1.2 over the 18.1.0 that Aspire.Hosting.AppHost
  brings in, which has a High advisory (GHSA-r5w3-c3gf-w53h) and stopped the solution restoring
  (GHSA-jhxf-6qff-p2jg). The sample is not shipped; the packages are unaffected (R-004)

## [0.2.0] - 2026-08-09

Makes BulkSharp frontend-agnostic: an HTTP API product with an optional Blazor UI, rather
than a Blazor product with an API attached.

### Added
- `BulkSharp.Api` package containing the HTTP endpoints with no UI dependency. A host that
  references it without `BulkSharp.Dashboard` publishes no Razor or Blazor assemblies
- OpenAPI document at `/openapi/v1.json` with stable operation IDs, for generating clients
  in any technology stack
- Typed response contracts in `BulkSharp.Core.Contracts` for discovery, status, row errors,
  row progress, create, validate and signal responses
- `BulkSharpRoutes`, the single declaration of the HTTP route table, mapped by both the API
  and the gateway and enforced by a conformance test
- `AddBulkSharpCors()` for browser clients, exposing `Content-Disposition` so downloads
  retain their filenames
- Separate read and operate authorization policies via `BulkSharpAuthorizationOptions`
- `IBulkUserResolver` for deriving operation attribution from the authenticated principal
- Operation event feed at `/api/events` and `/api/bulks/{id}/events`, so a user interface in
  any process can render notifications
- `IBulkOperationEventStore` with in-memory and Entity Framework implementations; the EF
  store sequences events from a database identity column so horizontally scaled instances
  share one ordering
- `AddBackendHandler<T>()` on the gateway builder for supplying backend credentials
- Backend reachability health check, tagged `ready`
- `UseBulkSharpDashboardUi()` for mounting the UI when the API is served elsewhere
- Guide: Building a custom dashboard

### Changed
- **Breaking.** Enums serialize as strings rather than integers. .NET clients deserializing
  with default options must pass `BulkSharpJsonSerialization.Options`; clients in other
  languages are unaffected
- **Breaking.** Route constraints are uniform (`{id:guid}`), so a malformed identifier
  returns 404 rather than a model-binding failure
- `ToastService` is scoped rather than singleton, so notifications are per browser session
  instead of shared between all connected users
- `/api/operations` reports metadata requiredness that matches what the operation actually
  enforces

### Fixed
- Operation attribution came from the request body, allowing any caller to attribute an
  operation to another user
- Read endpoints were unauthenticated; only mutating endpoints honoured a policy
- The gateway called backends with no credential, so backends could not authorize the
  original caller
- The gateway routed by a backend's self-reported service name. Where that differed from
  the configured backend name, every request for an operation the gateway had not itself
  created failed — which included all pre-existing operations after a restart
- Fan-out paging returned incorrect pages across two or more backends
- `FanOutTimeoutPerBackend` was configurable but never applied
- Removed `GET /api/bulks/{id}/row-items`, exposed by the gateway but implemented by no
  backend

## [0.1.0] - 2026-03-18

First public release.

### Added
- Core bulk operation framework with `IBulkRowOperation` and `IBulkPipelineOperation` interfaces
- CSV and JSON data format processors with stream-based `IAsyncEnumerable<T>` parsing
- Step-based operations with per-step retry, exponential backoff, and async completion (polling + signal modes)
- Pluggable file storage (FileSystem, InMemory, Amazon S3 via `BulkSharp.Files.S3`)
- Pluggable metadata persistence (InMemory, SQL Server via `BulkSharp.Data.EntityFramework`)
- Channels-based background scheduler with configurable worker count and backpressure
- Blazor Server dashboard with operation monitoring, progress tracking, error drill-down, and REST API
- Multi-service gateway for routing and aggregating across BulkSharp backends
- Per-row validation pipeline with composable validators
- Per-row error tracking with step-level granularity
- Event system with lifecycle hooks (Created, StatusChanged, Completed, Failed, RowFailed)
- Builder API with `AddBulkSharp()`, `AddBulkSharpInMemory()`, `AddBulkSharpApi()` convenience methods
- Orphaned step recovery service for signal-based async operations
- Comprehensive test suite (220 tests: unit, integration, architecture, dashboard, gateway)
- DocFX documentation site with 22 guide pages and full API reference

## [0.0.1] - 2026-03-16

Initial internal release.
