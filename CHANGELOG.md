# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed
- Several instances picking up the same `Pending` operation no longer leave it stuck in
  `Validating` or wrongly `Failed`: the processor claims it with one conditional update and
  only the winner processes it (R-008, #13)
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

### Added
- `IBulkOperationRepository.TryClaimAsync(id, expectedStatus, newStatus)`, with a default
  implementation so existing custom repositories keep compiling. The default reads then writes
  and is not atomic across processes; override it if several workers share your store
- `BulkOperation.CanTransition(from, to)`, the state machine's allowed transitions
- `BulkOperationConflictException`
- `BulkRowRecord.MarkPending()`, used for rows interrupted by a cancel

### Changed
- Tests that mock `IBulkOperationRepository` with Moq need a setup for `TryClaimAsync`: Moq
  does not run default interface members, so an unset claim returns `false` and the processor
  skips the operation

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
