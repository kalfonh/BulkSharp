# FAQ

## General

### Can I pause or cancel a running operation?

You can cancel, but not pause. Cancel a `Pending`, `Validating` or `Running` operation with the REST API:

```http
POST /api/bulks/{id}/cancel
```

or from code:

```csharp
await bulkOperationService.CancelBulkOperationAsync(operationId);
```

The operation is marked `Cancelled`. If it has not started yet, the scheduler skips it. If it is running in the same process, the scheduler cancels its token and processing stops at once. Rows already processed stay processed; rows interrupted by the cancel are left `Pending`, not failed. Cancelling an operation in any other state does nothing.

When the API and the Worker run as separate processes, the request marks the operation `Cancelled` in the database and the Worker sees it at its next flush: every `FlushBatchSize` rows (default 100) when rows run one at a time, within about one second with `MaxRowConcurrency` above 1, and at the next validation batch while `Validating`.

### Can I re-process failed rows?

Yes, for operations marked retryable that track row data (`IsRetryable = true, TrackRowData = true`) and finished as `CompletedWithErrors`. Retry every failed row, or only some of them:

```http
POST /api/bulks/{id}/retry
POST /api/bulks/{id}/retry/rows      { "rowNumbers": [3, 17] }
GET  /api/bulks/{id}/retry/eligibility
GET  /api/bulks/{id}/retry/history
```

From code, use `IBulkOperationService.RetryFailedRowsAsync`, `RetryRowAsync` and `CanRetryAsync`. Successful rows are not processed again, and the file is not re-read. Rows that failed validation cannot be retried; fix the source data and submit a new operation for those. See the [Retry Guide](retry.md) for the full rules, including per-step opt-out with `AllowOperationRetry`.

### What happens if the host shuts down or crashes mid-operation?

On a graceful shutdown, the scheduler waits up to `ShutdownTimeout` for running operations to finish. Operations still running after that are cancelled and end in `Cancelled`.

On a crash, the operation stays in `Running` status. Any errors flushed before the crash are persisted. Unflushed errors (within the current `FlushBatchSize` batch) are lost.

To recover crashed operations automatically, set `StuckOperationTimeout` on the `ChannelsScheduler`:

```csharp
s.UseChannels(opts =>
{
    opts.StuckOperationTimeout = TimeSpan.FromMinutes(10);
});
```

On startup and each poll cycle, operations stuck in `Running` beyond the timeout are marked `Failed`. They are not re-run automatically; investigate the errors and submit a new operation.

### Does BulkSharp support transactions?

No. Each row is processed independently. If row 50 fails, rows 1-49 are already processed. Use step-based operations with idempotent steps, and [operation retry](retry.md) to re-run failed rows.

## File Handling

### What file formats are supported?

CSV and JSON. The format is detected by file extension (`.csv` or `.json`). You can add custom formats by implementing `IDataFormatProcessor<T>`.

### How large can uploaded files be?

Default limit is 100 MB, configurable via `BulkSharpOptions.MaxFileSizeBytes`. Set to `0` to disable the limit. Files are streamed, so memory usage stays constant regardless of file size.

### Where are uploaded files stored?

Depends on your file storage provider:
- **FileSystem** (default): Local disk at `bulksharp-storage/`
- **InMemory**: In-process memory (testing only)
- **S3**: Amazon S3 bucket
- **Custom**: Your implementation of `IFileStorageProvider`

## Operations

### What's the difference between Failed and CompletedWithErrors?

- **Failed**: The operation itself failed (unhandled exception, metadata validation failure). No rows were processed, or processing was aborted.
- **CompletedWithErrors**: All rows were attempted. Some succeeded, some failed validation or processing. The operation completed normally.

### How do I query operation errors?

```csharp
var errors = await rowRecordRepo.QueryAsync(new BulkRowRecordQuery
{
    OperationId = operationId,
    ErrorsOnly = true,
    Page = 1,
    PageSize = 50
});
```

Or via the Dashboard REST API: `GET /api/bulks/{id}/errors`

### Can I track individual row status?

Yes. Every row gets one or more `BulkRowRecord` entries (one for validation at StepIndex=-1, one per execution step at StepIndex>=0). Query via `IBulkRowRecordRepository`:

```csharp
var rows = await rowRecordRepo.QueryAsync(new BulkRowRecordQuery
{
    OperationId = operationId,
    ErrorsOnly = true,
    ErrorType = BulkErrorType.Validation
});
```

To also store the raw row data (JSON), set `TrackRowData = true` on the `[BulkOperation]` attribute.

### What is the difference between simple and step-based operations?

- **Simple** (`IBulkRowOperation`): Each row is processed in a single `ProcessRowAsync` call.
- **Step-based** (`IBulkPipelineOperation`): Each row passes through an ordered sequence of steps. Each step can have its own retry count, and async steps can wait for external signals.

Use step-based operations when processing involves multiple stages, external system calls, or approval workflows.

## Scheduling

### How many operations run concurrently?

Controlled by `ChannelsSchedulerOptions.WorkerCount` (default depends on configuration). Each worker processes one operation at a time. Within each operation, `MaxRowConcurrency` controls row-level parallelism.

### Can I run the API and Worker as separate processes?

Yes. Use `AddBulkSharpApi()` in the API process and `AddBulkSharp()` with `PendingPollInterval` in the Worker. The API stores operations as `Pending`; the Worker polls the database and processes them. See [API + Worker Architecture](../getting-started/api-worker.md).

### Can I use a message queue instead of the built-in scheduler?

Yes. Implement `IBulkScheduler` and register it via `UseCustom<T>()`. Your implementation can read from SQS, RabbitMQ, or any other queue.

## Notifications

### Can I get notified when an operation completes?

Yes. Implement `IBulkOperationEventHandler` — it's auto-discovered from scanned assemblies, no registration needed:

```csharp
public class MyHandler : IBulkOperationEventHandler
{
    public async Task OnOperationCompletedAsync(BulkOperationCompletedEvent e, CancellationToken ct)
    {
        // Your logic here
    }
}
```

Available events: Created, StatusChanged, Completed, Failed, RowFailed. Handlers run fire-and-forget — a failing handler never blocks processing.

## Dashboard

### Does the dashboard require authentication?

No. BulkSharp does not include authentication. Add authentication middleware in your ASP.NET Core pipeline before mapping the dashboard.

### Can I embed the dashboard in an existing Blazor app?

Yes. The dashboard is a Razor Class Library. Call `AddBulkSharpDashboard()` and `UseBulkSharpDashboard()` in your existing app. The dashboard mounts at `/bulksharp` by default.

### Can I add custom endpoints to the dashboard?

Yes. Use the `configureAdditionalEndpoints` parameter:

```csharp
app.UseBulkSharpDashboard(configureAdditionalEndpoints: endpoints =>
{
    endpoints.MapGet("/api/custom", () => "Hello");
});
```

## Entity Framework

### Do I need to run migrations?

Yes, but BulkSharp ships them. With the built-in `BulkSharpDbContext`, call `await app.Services.MigrateBulkSharpDatabaseAsync()` at startup or in a deployment step, or run the SQL scripts included in the package. With your own context derived from `BulkSharpDbContext`, generate migrations with `dotnet ef migrations add`. `EnsureCreatedAsync()` cannot upgrade an existing database, so use it only for tests. See [Database Setup](database-setup.md), including the 0.1.0 to 0.2.0 upgrade.

### Can I use my own DbContext?

Yes. Create a DbContext that inherits from `BulkSharpDbContext` and register it:

```csharp
services.AddBulkSharpEntityFramework<MyAppDbContext>();
```

### Does BulkSharp support databases other than SQL Server?

The EF provider uses `UseSqlServer()` by default, but `BulkSharpDbContext` is a standard EF Core `DbContext`. You can configure it with any EF Core provider (PostgreSQL, SQLite, etc.) by using `AddBulkSharpEntityFramework<T>()` with custom options.
