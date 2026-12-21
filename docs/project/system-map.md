# BulkSharp system map

> **Last checked:** 2026-12-20 against `main` at `801d84c` (`chore: release 0.2.0`).
> **Scope:** Phase 1 of the production-readiness review. This file describes the system *as it is*,
> with evidence. Ratings and proposals live in `docs/project/STATUS.md` and `ROADMAP.md` (later phases).
>
> Evidence conventions: `path:line` refers to the commit above. Statements marked **(guess)** come from
> reading code and have not been proven by a test or a run.

## 1. Packages and boundaries

```mermaid
flowchart LR
    Core["BulkSharp.Core<br/>abstractions, domain, contracts, routes"]
    Processing["BulkSharp.Processing<br/>processors, scheduler, CSV/JSON, in-memory stores"]
    Meta["BulkSharp<br/>meta package + DI builders"]
    Api["BulkSharp.Api<br/>minimal-API endpoints + OpenAPI"]
    Dash["BulkSharp.Dashboard<br/>Blazor UI over the HTTP API"]
    EF["BulkSharp.Data.EntityFramework<br/>SQL Server repositories + event store"]
    S3["BulkSharp.Files.S3<br/>S3 file storage"]
    GW["BulkSharp.Gateway<br/>routes / fans out across backends"]

    Processing --> Core
    Meta --> Core
    Meta --> Processing
    Api --> Core
    Api --> Processing
    Dash --> Api
    Dash --> Core
    Dash --> Processing
    EF --> Core
    S3 --> Core
    GW --> Core
```

| Package | Responsibility | Key public surface | External dependencies |
|---|---|---|---|
| `BulkSharp.Core` | Abstractions, domain model, HTTP contracts, route table | 99 public types: `IBulkRowOperation`, `IBulkPipelineOperation`, `IBulkStep`, `IAsyncBulkStep`, `IBulkRowValidator`, `IBulkScheduler`, `IBulkOperationRepository`, `IBulkRowRecordRepository`, `IFileStorageProvider`, `IBulkOperationEventStore`, `BulkSharpBuilder`, `BulkSharpOptions`, `BulkSharpRoutes`, `[BulkOperation]`, `[BulkStep]`, `[CsvColumn]` | `Microsoft.Extensions.*.Abstractions` 8.0.0 |
| `BulkSharp.Processing` | Runtime: processors, row strategies, scheduler, CSV/JSON parsing, in-memory stores, file-system storage, retry, export, signals, events | 3 public types (`ChannelsSchedulerOptions`, `FileSystemStorageOptions`, …); everything else `internal` | `CsvHelper` 30.0.1 |
| `BulkSharp` | Meta package and DI wiring | `AddBulkSharp`, `AddBulkSharpDefaults`, `AddBulkSharpInMemory`, `AddBulkSharpApi`, `UseChannels`, `UseImmediate`, `UseFileSystem`, `UseInMemory` | — |
| `BulkSharp.Api` | HTTP endpoints, OpenAPI, CORS, user resolution | `AddBulkSharpEndpoints`, `MapBulkSharpEndpoints`, `MapBulkSharpOpenApi`, `AddBulkSharpCors`, `IBulkUserResolver` | `Swashbuckle.AspNetCore` 6.6.2 |
| `BulkSharp.Dashboard` | Blazor Server UI that consumes the HTTP API via a typed client | `AddBulkSharpDashboard`, `UseBulkSharpDashboard`, `UseBulkSharpDashboardUi` | ASP.NET Core |
| `BulkSharp.Data.EntityFramework` | SQL Server persistence: operations, files, row records, retry history, events | `BulkSharpDbContext`, `AddBulkSharpEntityFramework`, `AddBulkSharpSqlServer`, `UseEntityFramework`, `UseSqlServer`, `SqlServerStorageOptions` | EF Core + SqlServer **8.0.0** |
| `BulkSharp.Files.S3` | S3 file storage | `AddBulkSharpS3Storage`, `UseS3`, `S3StorageOptions` | `AWSSDK.S3` **3.\*** (floating) |
| `BulkSharp.Gateway` | Routes requests to the backend that owns an operation; fans out list/discovery/events | `AddBulkSharpGateway`, `UseBulkSharpGateway`, `BulkSharpGatewayOptions`, `BackendHealthCheck` | `Microsoft.Extensions.Http.Resilience` **8.\***, `ServiceDiscovery` **8.\*** (floating) |

All eight are `net8.0` only (every `src/*/*.csproj`). Every package sets `PackageReadmeFile`, SourceLink and `snupkg` symbols (`Directory.Build.props`).

### What the architecture tests enforce

`tests/BulkSharp.ArchitectureTests` (31 tests, NetArchTest) enforces:

- Core must not depend on Processing, EF Core, `BulkSharp.Data.EntityFramework`, Dashboard, Api, or CsvHelper (`LayerDependencyTests.cs:19-113`).
- Api must not depend on Dashboard or `Microsoft.AspNetCore.Components` (`:85-101`).
- Processing must not depend on EF storage or Dashboard (`:121-137`).
- Gateway must not depend on Processing or Dashboard (`:145-163`).
- Conventions: processing classes and EF repositories sealed, leaf exceptions sealed, Core interfaces public, domain models free of infrastructure (`ConventionTests.cs`), plus DI registration checks (`DiRegistrationTests.cs`).

**Not enforced** (the layering above holds today, but nothing stops a regression): Processing → Api, EF → Processing, S3 → Processing, Gateway → Api.

## 2. Runtime flow (one operation, end to end)

```mermaid
sequenceDiagram
    participant C as Client
    participant API as Api endpoint (POST /api/bulks)
    participant S as BulkOperationService
    participant R as IBulkOperationRepository
    participant FS as IManagedStorageProvider
    participant Q as ChannelsScheduler
    participant P as BulkOperationProcessor
    participant T as TypedBulkOperationProcessor
    participant X as Row strategy
    participant F as RowRecordFlushService
    participant E as Event dispatcher
    C->>API: multipart file + operationName + metadata
    API->>S: CreateBulkOperationAsync
    S->>R: Create (Pending, FileId = empty)
    S->>FS: StoreFileAsync (size-limited)
    S->>R: Update (FileId)
    S->>Q: ScheduleBulkOperationAsync (in-memory channel)
    Q->>P: worker dequeues → ProcessOperationAsync
    P->>R: Pending → Validating
    P->>T: ProcessOperationAsync (reflection dispatch)
    T->>FS: stream file #1, validate each row, write validation records in batches
    T->>R: Validating → Running
    T->>FS: stream file #2
    T->>X: ExecuteAsync (sequential or parallel)
    X->>F: track step records, flush periodically
    P->>R: terminal status (CancellationToken.None)
    P->>E: terminal event
```

| Step | Class and location | Notes |
|---|---|---|
| Create | `BulkOperationService.CreateBulkOperationCoreAsync` (`src/BulkSharp.Processing/Services/BulkOperationService.cs:36-92`) | Record first, then file, then schedule. Failures after record creation mark the op `Failed`. The operation name is **not** checked against discovery at create time; an unknown name fails later in the processor (`BulkOperationProcessor.cs:52-56`). |
| Store file | `ManagedStorageProvider.StoreFileAsync` (`src/BulkSharp.Processing/Storage/ManagedStorageProvider.cs:14-40`) | Enforces `MaxFileSizeBytes` (default 100 MB, `BulkSharpOptions.cs:12`), seekable check up front, `MaxLengthStream` otherwise. |
| Schedule | `ChannelsScheduler.ScheduleBulkOperationAsync` (`src/BulkSharp.Processing/Scheduling/ChannelsScheduler.cs:51-77`) | Bounded in-memory `Channel`, default 4 workers, capacity 1000 (`ChannelsSchedulerOptions.cs`). The queue is not durable; durability comes from re-reading `Pending` rows at startup and (optionally) on a poll. |
| Dispatch | `BulkOperationProcessor.ProcessOperationAsync` (`src/BulkSharp.Processing/Processors/BulkOperationProcessor.cs:24-136`) | Read status → guard → `MarkValidating` → reflection into the typed processor. Terminal state persisted in `finally` with `CancellationToken.None`. |
| Validate | `TypedBulkOperationProcessor.ValidateAndPrepareRowsAsync` (`TypedBulkOperationProcessor.cs:163-214`) | Streams the file once; one validation record (`StepIndex = -1`) per row, written every `FlushBatchSize` (default 100). Failed row indexes kept in a `HashSet<int>` in memory. |
| Process | `TypedBulkOperationProcessor.ProcessOperationAsync` (`:32-92`) → `SequentialRowExecutionStrategy` / `ParallelRowExecutionStrategy` | Streams the file a second time. Parallel: bounded channel of `2 × MaxRowConcurrency`, flush every 1 s (`ParallelRowExecutionStrategy.cs:20-24, 91-104`). Pipeline operations create one record per step per row via `IBulkStepRecordManager`; row operations use `RowRecordFlushService` directly. |
| Steps | `BulkStepExecutorService`, `PollingCompletionHandler`, `SignalCompletionHandler`, `BulkStepSignalService` | Per-step retry with backoff; async steps wait for polling or an in-process `TaskCompletionSource` signal; cross-process signals are written to the DB by the API and picked up by the worker's 2 s DB poll. |
| Persist rows | `RowRecordFlushService.FlushAsync` (`src/BulkSharp.Processing/Processors/RowRecordFlushService.cs:16-61`) | Batched create + update. **Flush failures are logged and swallowed** (`:39-42`, `:51-54`). |
| Events | `BulkOperationEventDispatcher` → `EventStoreEventHandler`, `NotificationEventHandler`, user handlers | In-process, after the state write, exceptions caught. No outbox: an event can be lost if the process dies between the state write and the dispatch. |
| Status/export | `GET /api/bulks/{id}/status`, `BulkExportService` | Export streams row records in pages of 500 (`BulkExportService.cs:30-45`). |
| Retry | `BulkRetryService` → `MarkRetrying` → re-schedule → `TypedBulkOperationProcessor.ProcessRetryAsync` (`:216-371`) | Requires `TrackRowData` (`BulkRetryService.cs:32-33`). After retrying, **loads every row record of the operation into memory** to recount (`:345-370`). |

## 3. State machine and durability

### Operation states as coded

Transitions are guarded in `src/BulkSharp.Core/Domain/Operations/BulkOperation.cs:50-139`:

| From → To | Method | Allowed from |
|---|---|---|
| → Validating | `MarkValidating` | Pending |
| → Running | `MarkRunning` | Pending, Validating, Retrying |
| → Completed / CompletedWithErrors | `MarkCompleted` | Running |
| → Failed | `MarkFailed` | any non-terminal (no-op if terminal) |
| → Cancelled | `MarkCancelled` | Pending, Validating, Running |
| → Retrying | `MarkRetrying` | CompletedWithErrors |

`docs/guides/state-machine.md` is accurate for the happy path but omits Pending → Failed (file or schedule failure), Pending/Validating → Cancelled, Retrying → Failed, and the fact that **host shutdown is recorded as `Cancelled`** (see below).

### What survives a crash

| Data | Durable? | Where |
|---|---|---|
| Operation record, status, counters | Yes (with EF) | `BulkOperations`, `RowVersion` optimistic concurrency (`BulkSharpDbContext.cs:36`) |
| Uploaded file | Yes (S3 / file system) | `IFileStorageProvider` |
| Scheduler queue | **No** | In-memory `Channel`; rebuilt from `Pending` rows at startup |
| Validation records | Yes, up to the last full batch | written every `FlushBatchSize` |
| Step / row records | Yes, up to the last flush (≤ 1 s in parallel mode) | `RowRecordFlushService` |
| Events | Yes with EF store; in-memory store keeps 1000 and is lost on restart | `EntityFrameworkBulkOperationEventStore`, `InMemoryBulkOperationEventStore.cs:20` |
| Signal waiters | **No** | `BulkStepSignalService._waiters` (in-memory) |

### Recovery mechanisms

| Mechanism | Default | What it does | Gap |
|---|---|---|---|
| Startup `Pending` recovery | On | Re-enqueues all `Pending` ops (`ChannelsScheduler.cs:226-273`) | — |
| `PendingPollInterval` | Off | Re-runs both recoveries on a timer (`:334-354`) | — |
| `StuckOperationTimeout` | Off | Marks `Running` ops older than the timeout (by `StartedAt`) `Failed` (`:279-332`) | Docstrings say it also **re-enqueues** them (`:275-278`, `ChannelsSchedulerOptions.cs:415-420`); the code only marks them Failed. Uses `StartedAt`, not a heartbeat, so a long healthy run on another instance is killed. |
| `OrphanedStepRecoveryService` | Off (`EnableOrphanedStepRecovery`, `BulkSharpOptions.cs:39`) | At startup, fails ops with `WaitingForCompletion` rows, then fails **every** `Running` op older than a hard-coded 5 minutes (`OrphanedStepRecoveryService.cs:21, 72-115`) | Not instance-aware; see Surprises. |
| Ops stuck in `Validating` | — | **Nothing recovers them.** Both recoveries query only `Pending` and `Running`. | A crash during validation leaves the op in `Validating` forever. |

## 4. HTTP surface and gateway

All routes are declared once in `src/BulkSharp.Core/Contracts/BulkSharpRoutes.cs` and mapped by both the API (`src/BulkSharp.Api/WebApplicationExtensions.cs`) and the gateway (`src/BulkSharp.Gateway/WebApplicationExtensions.cs`); `tests/BulkSharp.Gateway.IntegrationTests/ContractConformanceTests.cs` enforces parity.

| Route | Method | Policy | Gateway behaviour |
|---|---|---|---|
| `/api/operations` | GET | read | fan out, merge discovery |
| `/api/operations/{name}/template` | GET | read | route by operation name (registry) |
| `/api/bulks` | GET | read | fan out, merge, over-fetch up to 1000 then page (`GatewayAggregator.cs:25, 93-172`) |
| `/api/bulks` | POST | operate | route by operation name |
| `/api/bulks/validate` | POST | operate | route by operation name |
| `/api/bulks/{id}` | GET | read | route by owning backend (cache, else fan out `GET /api/bulks/{id}`, `GatewayRouter.cs:38-76`) |
| `/api/bulks/{id}/status` | GET | read | by owner |
| `/api/bulks/{id}/errors` | GET | read | by owner |
| `/api/bulks/{id}/rows` | GET | read | by owner |
| `/api/bulks/{id}/file` | GET | read | by owner |
| `/api/bulks/{id}/export` | GET | read | by owner |
| `/api/bulks/{id}/cancel` | POST | operate | by owner |
| `/api/bulks/{id}/signal/{key}` | POST | operate | by owner |
| `/api/bulks/{id}/signal/{key}/fail` | POST | operate | by owner |
| `/api/bulks/{id}/retry` | POST | operate | by owner |
| `/api/bulks/{id}/retry/rows` | POST | operate | by owner |
| `/api/bulks/{id}/retry/eligibility` | GET | read | by owner |
| `/api/bulks/{id}/retry/history` | GET | read | by owner |
| `/api/events` | GET | read | fan out, merge |
| `/api/bulks/{id}/events` | GET | read | by owner |

Authorization model (`WebApplicationExtensions.cs:54-84`, `BulkSharpAuthorizationOptions.cs:38`): two route groups; operate falls back to the read policy. **If no policy is passed, every endpoint is anonymous.** There is no per-operation ownership check: any caller who passes the read policy can read any operation's rows, file and export.

Gateway resilience: each backend `HttpClient` gets `AddStandardResilienceHandler()` with default settings (`src/BulkSharp.Gateway/ServiceCollectionExtensions.cs:62`); bearer token forwarding is on by default; backend reachability is a `ready`-tagged health check.

## 5. Build, test, CI and release

**Local run (2026-12-20, Ubuntu 24.04, .NET SDK 8.0.134, 4 cores):**

| Step | Result |
|---|---|
| `dotnet build BulkSharp.sln` | **Failed** with NETSDK1045: `samples/BulkSharp.Sample.Production.AppHost` targets `net9.0` (Aspire 13.1.2) while `global.json` pins 8.0.100. Fixed by R-004: the solution leaves the AppHost out of its build configuration, and the root build and test pass on SDK 8.0.134 |
| CI's per-project restore + build (Release) | Succeeds, 0 errors, 2m50s; 15 warnings in each of `Sample.Gateway` and `Sample.Production`: floating `OpenTelemetry.* 1.*` now resolves 1.22.0, which pulls `Microsoft.Extensions.* 11.0.0` (unsupported on net8.0) |
| Tests, 3 consecutive runs | 446 passed, 0 failed, 0 skipped, every run (~40 s wall clock) |

| Test project | Tests | Duration |
|---|---|---|
| Api.Tests | 58 | 4 s |
| UnitTests | 215 | 11 s |
| IntegrationTests | 38 | 3 s |
| ArchitectureTests | 31 | 0.5 s |
| Dashboard.Tests | 17 | 0.5 s |
| Gateway.Tests | 34 | 0.1 s |
| Gateway.IntegrationTests | 53 | 7 s |

No test touches a real SQL Server: EF tests use the EF Core InMemory provider (`tests/BulkSharp.IntegrationTests/MixedStorageTests.cs:38`). No test runs two processors or two scheduler instances against one store.

**Vulnerability scan** (`dotnet list package --vulnerable --include-transitive`, per project):

- `BulkSharp.Data.EntityFramework` ships transitive vulnerabilities through EF Core 8.0.0: `Microsoft.Data.SqlClient` 5.1.1 (High, GHSA-98g6-xh36-x2p7), `Microsoft.Extensions.Caching.Memory` 8.0.0 (High, GHSA-qj66-m88j-hmgj), `System.Formats.Asn1` 5.0.0 (High, GHSA-447r-wph3-92pm), `Azure.Identity` 1.7.0 (Moderate), `System.IdentityModel.Tokens.Jwt` / `Microsoft.IdentityModel.JsonWebTokens` 6.24.0 (Moderate).
- Every project: `Microsoft.Build.Tasks.Git` 8.0.0 (Moderate, GHSA-23fw-v26w-5fgq) via SourceLink. Build-time only (`PrivateAssets="All"`), not shipped to consumers.
- The build does not fail on these: .NET 8 NuGet audit checks direct references only by default, and `NU1900` is explicitly not an error (`Directory.Build.props`).

**CI** (`.github/workflows/ci.yml`): .NET 8.0.x on `ubuntu-latest`; restore, build and test `BulkSharp.sln` (the AppHost is outside the solution's build configuration, R-004); workflow permissions are `contents: read`, with `packages: write` only on the tag-only `publish` job; `pack-and-validate` packs 8 packages and builds 3 samples against the packed packages; on `v*` tags, `publish` pushes `*.nupkg` to **GitHub Packages** (`https://nuget.pkg.github.com/kalfonh/index.json`) only. `*.snupkg` symbol packages are built but not pushed.

**Docs** (`.github/workflows/docs.yml`): DocFX build on every push to `main`, deployed to GitHub Pages.

**Distribution check:** `https://api.nuget.org/v3-flatcontainer/bulksharp/index.json` returns 404 (also for `bulksharp.core`, `bulksharp.api`), so `dotnet add package BulkSharp` from the README (`README.md:16`) fails on a clean machine with default sources.

## 6. Docs vs reality

Method: every guide was scanned for API identifiers, and each identifier was checked against `src/`. Guides with no mismatches are marked "accurate (identifiers)"; this is not a line-by-line review. Guides with findings were read in full.

| Guide | Verdict | Evidence |
|---|---|---|
| `faq.md` | **Wrong** | Says cancellation is not supported and failed rows can't be re-processed (`faq.md:5-13`); `POST /cancel`, `/retry`, `/retry/rows` exist (`BulkSharpRoutes.cs`) and `CancelBulkOperationAsync` is implemented. Also refers to a `Processing` status that does not exist. |
| `troubleshooting.md` | **Wrong** in places | `app.MapBulkSharpDashboard()` (`:271`) does not exist (it is `UseBulkSharpDashboard`); `SignalSuccessAsync`/`SignalFailureAsync` (`:13`) do not exist (`TrySignal`/`TrySignalFailure`). |
| `exceptions.md` | **Wrong** in places | `BulkStepSignalService.SignalFailureAsync` (`:110, :117`) does not exist. |
| `signal-service.md` | Stale | Names `BulkRowStepStatus` (`:77`); the type is `BulkRowRecord`. Cross-process flow is otherwise accurate. |
| `production.md` | **Misleading** | Recommends running multiple instances with one database (`:124`); the scheduler and recovery services are not instance-aware (see Surprises 1–3). |
| `state-machine.md` | Stale | Missing transitions listed in §3. |
| `database-setup.md` | Accurate, incomplete | Correctly says no migrations ship; no upgrade path from 0.1 to 0.2 (the `BulkOperationEvents` table is new in 0.2.0). |
| `building-a-custom-dashboard.md` | **Wrong** in one example | Shows `eventStore.PruneAsync(...)` (`:248`), but `PruneAsync` is not on `IBulkOperationEventStore` and the implementing class is `internal` (`EntityFrameworkBulkOperationEventStore.cs:18, 79`); a host cannot call it. |
| `getting-started/api-worker.md` | Wrong in one example | `fileStorage.GetFileAsync` (`:297`) does not exist. |
| `getting-started/quick-start.md`, `aspnet-integration.md`, `README.md` | **Wrong** install step | `dotnet add package` targets nuget.org, where nothing is published. |
| `CONTRIBUTING.md` | Stale | `dotnet build` at the root fails on a .NET 8-only machine (AppHost needs .NET 9); "E2E tests require Docker with SQL Server" refers to tests that are not in the repo; release section says packages go to GitHub Packages, contradicting the README. |
| `custom-providers.md` | Accurate (illustrative) | Azure Blob and SQS types are example code for user-written providers, not shipped APIs. |
| `architecture.md`, `assembly-scanning.md`, `async-steps.md`, `configuration.md`, `csv-operations.md`, `dashboard.md`, `dashboard-extensibility.md`, `ef-storage.md`, `error-handling.md`, `export.md`, `gateway.md`, `glossary.md`, `json-operations.md`, `notifications.md`, `parallel-processing.md`, `retry.md`, `row-tracking.md`, `s3-storage.md`, `step-operations.md`, `validation.md` | Accurate (identifiers) | No unknown API names; not reviewed line by line. |

## 7. Surprises (code, docs and tests disagree)

Ordered roughly by impact on a production adopter. Items 1–4 and 9 were **(guess)** in Phase 1; Phase 2 reproduced 2, 3, 4, 5, 7 and 9 and corrected 1 and 6: read from code, not yet reproduced, because no test runs two instances or a real SQL Server.

1. **Two instances can process the same operation.** *Corrected in Phase 2 (R1 in [evidence](evidence/2026-12-20-phase2-repro.md)): rows ran once, but 29 of 30 racing operations ended stuck in `Validating` or wrongly `Failed`.* The claim is read-then-write: `GetByIdAsync` → `MarkValidating` → `UpdateAsync` (`BulkOperationProcessor.cs:29-72`). On a `RowVersion` conflict, the EF `UpdateAsync` reloads, **adopts the database status**, saves and returns success (`EntityFrameworkBulkOperationRepository.cs:34-61`), so the losing instance carries on processing. With `PendingPollInterval` on two instances, both enqueue the same `Pending` op; dedupe is per process (`ChannelsScheduler.cs:27, 252`).
2. **Starting a second instance can fail the first one's work.** With `EnableOrphanedStepRecovery`, startup fails every `Running` op older than a hard-coded 5 minutes and every op with a `WaitingForCompletion` row, regardless of which instance owns it (`OrphanedStepRecoveryService.cs:21, 39-115`). `StuckOperationTimeout` has the same shape, keyed on `StartedAt` rather than a heartbeat.
3. **Cancel only reaches the local process.** `CancelBulkOperationAsync` writes `Cancelled` and cancels the local CTS (`BulkOperationService.cs:147-156`, `ChannelsScheduler.cs:79-100`). In an API + worker split, the worker never sees the token; it keeps processing rows until its next status write conflicts.
4. **Graceful shutdown records `Cancelled`, a terminal state.** After `ShutdownTimeout` (30 s) the scheduler cancels workers (`ChannelsScheduler.cs:146-151`); the processor maps any `OperationCanceledException` to `MarkCancelled` (`BulkOperationProcessor.cs:100-104`). A deploy during a long import ends it as "cancelled by user" with no resume.
5. **Ops stuck in `Validating` are never recovered** (§3).
6. **Row-record flush failures are swallowed** (`RowRecordFlushService.cs:39-54`). *Corrected in Phase 2 (R6): the failure does fail the operation through another path, but only after the rows' side effects ran, with no success record, so retry repeats them.*
7. *Fixed by R-005: one `BulkSharpLimits` class now drives API validation, service checks and the EF model, and error and event messages are truncated to their columns.* **Field-length mismatch:** the API accepts `operationName`/`createdBy` up to 200 chars (`WebApplicationExtensions.cs:559-563`); the SQL columns are 100 (`BulkSharpDbContext.cs:25-26`). `ErrorMessage` is capped at 2000 in SQL (`:30`), but `MarkFailed(ex.Message)` does not truncate (`BulkOperation.cs:82-90`). **(guess)** A long exception message makes the final state write fail; the failure is logged and swallowed (`BulkOperationProcessor.cs:115-122`), leaving the op `Running`.
8. **Silent caps in API queries:** signal endpoints look for the waiting row only in the first 1000 `WaitingForCompletion` records (`WebApplicationExtensions.cs:407, 445`), so signals for later rows return 404; row filtering caps at 10 000 matches (`:305`). *Fixed by R-011: the filter cap was in fact 1000, because `BulkRowRecordQuery` clamps `PageSize`; the row-detail fetch had the same clamp. Signals now use an indexed `SignalKey` prefix lookup and filtered rows are paged in the store.*
9. **Gateway resilience options are dead:** `HttpRetryCount`, `CircuitBreakerFailureThreshold`, `CircuitBreakerBreakDuration` are declared (`BulkSharpGatewayOptions`) but never read; `AddStandardResilienceHandler()` uses defaults (`ServiceCollectionExtensions.cs:62`). **(guess)** Those defaults retry non-idempotent requests, so a transient 5xx on `POST /api/bulks` could create the operation twice.
10. **Event retention can't be applied:** `PruneAsync` exists only on the `internal` EF class, yet docs tell hosts to call it (Docs table above).
11. **Docstrings promise re-enqueue** of stuck operations that the code does not do (§3).
12. **Retry is O(all rows) in memory** (`TypedBulkOperationProcessor.cs:345-370`). *Recount fixed by R-011 (grouped aggregate query); retry still loads the retry-targeted rows themselves. R-011 also fixed retry submitting only the first 1000 failed records.*
13. **Observability is traces-only and thin:** one `ActivitySource` (`"BulkSharp"`) with a single span in `BulkOperationProcessor`; no `Meter`, no metrics; no health check for the processing host or database (only the gateway's backend check).
14. *Fixed by R-004 and R-003: the root build works, and every version is pinned in `Directory.Packages.props` with transitive audit on.* **Build hygiene:** root `dotnet build` fails on the pinned SDK; floating versions (`AWSSDK.S3 3.*`, `Http.Resilience 8.*`, `ServiceDiscovery 8.*`, OpenTelemetry `1.*` in samples) make builds non-reproducible and already pull .NET 11-era packages into net8 samples.
15. **Packaging:** README and CONTRIBUTING disagree on where packages live; nothing is on nuget.org; symbols are built but not published; no CHANGELOG "Unreleased" section; no issue or PR templates; no Dependabot.

## Starting hypotheses: status after Phase 1

| Hypothesis | Verdict | Evidence |
|---|---|---|
| Packages publish only to GitHub Packages while README says nuget.org | **Confirmed** | `ci.yml` publish job; nuget.org flat container 404; `README.md:16` |
| `faq.md` says no cancel/re-process though endpoints exist | **Confirmed** | `faq.md:5-13`; `BulkSharpRoutes.cs` |
| No EF migrations; 0.2.0 added `BulkOperationEvents` with no upgrade step | **Confirmed** | `database-setup.md:7`; no `Migrations/` folder; `CHANGELOG.md` 0.2.0 |
| Only `net8.0` targeted | **Confirmed** | every `src/*/*.csproj` |
| Retention left to the host, no built-in cleanup | **Confirmed, and worse** | Host cannot even call the EF `PruneAsync` (Surprise 10); row records and files have no retention at all |
