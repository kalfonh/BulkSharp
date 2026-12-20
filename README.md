<p align="center">
  <img src="docs/images/banner.svg" alt="BulkSharp" width="100%" />
</p>

<p align="center">
  <a href="https://github.com/kalfonh/BulkSharp/actions/workflows/ci.yml"><img src="https://github.com/kalfonh/BulkSharp/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-blue.svg" alt="MIT License" /></a>
  <a href="https://github.com/kalfonh/BulkSharp"><img src="https://img.shields.io/badge/.NET-512BD4?logo=dotnet" alt=".NET" /></a>
</p>

---

## Quick Start

BulkSharp packages are published to GitHub Packages; nuget.org support is coming soon. Add the feed once, using a GitHub [personal access token](https://github.com/settings/tokens) with the `read:packages` scope (GitHub Packages requires one even for public packages):

```bash
dotnet nuget add source "https://nuget.pkg.github.com/kalfonh/index.json" \
  --name bulksharp --username YOUR_GITHUB_USERNAME --password YOUR_TOKEN \
  --store-password-in-clear-text
dotnet add package BulkSharp
```

See [Installation](docs/getting-started/installation.md) for a `nuget.config` setup that keeps the token out of source control.

Define an operation and register it:

```csharp
[BulkOperation("import-users")]
public class UserImport : IBulkRowOperation<UserMetadata, UserRow>
{
    public Task ValidateMetadataAsync(UserMetadata meta, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(meta.RequestedBy))
            throw new BulkValidationException("RequestedBy is required.");
        return Task.CompletedTask;
    }
    public Task ValidateRowAsync(UserRow row, UserMetadata meta, CancellationToken ct)
    {
        if (!row.Email.Contains('@'))
            throw new BulkValidationException("Invalid email.");
        return Task.CompletedTask;
    }
    public Task ProcessRowAsync(UserRow row, UserMetadata meta, CancellationToken ct)
    {
        // Your business logic here
        return Task.CompletedTask;
    }
}

// Register
services.AddBulkSharp();

// Run
var service = provider.GetRequiredService<IBulkOperationService>();
var id = await service.CreateBulkOperationAsync("import-users", csvStream, "users.csv", metadata, "admin");
```

> See the full [Getting Started](https://github.com/kalfonh/BulkSharp/blob/main/docs/getting-started/quick-start.md) guide for a complete walkthrough with models, CSV mapping, and error querying.

## How It Works

```
Upload File ──> Validate ──> Store ──> Schedule ──> Stream Rows ──> Process ──> Track
                                                        │
                                          ┌─────────────┼─────────────┐
                                          ▼             ▼             ▼
                                     Validate Row   Process Row   Record Error
                                                    (or Steps)    (per row)
```

1. **Create** -- Upload a CSV/JSON file with metadata. BulkSharp stores the file and creates an operation record.
2. **Schedule** -- The operation is queued for background processing via the configured scheduler.
3. **Process** -- Rows are streamed via `IAsyncEnumerable<T>`. Each row is validated, then processed. Failures are recorded per-row without stopping the operation.
4. **Track** -- Query operation status, progress, and paginated error details at any time.

States: `Pending` -> `Validating` -> `Running` -> `Completed` | `CompletedWithErrors` | `Failed` | `Cancelled`

## Configuration

```csharp
services.AddBulkSharp(builder => builder
    .ConfigureOptions(opts => opts.MaxRowConcurrency = 4)
    .UseFileStorage(fs => fs.UseFileSystem("data/uploads"))
    .UseMetadataStorage(ms => ms.UseSqlServer(opts => opts.ConnectionString = connStr))
    .UseScheduler(s => s.UseChannels(opts => opts.WorkerCount = 4)));
```

| Axis | Options |
|------|---------|
| **File Storage** | `UseFileSystem()`, `UseInMemory()`, `UseS3()`, `UseCustom<T>()` |
| **Metadata** | `UseInMemory()`, `UseSqlServer()`, `UseEntityFramework<T>()`, `UseCustom()` |
| **Scheduler** | `UseChannels()`, `UseImmediate()`, `UseCustom<T>()` |

## Step-Based Operations

For multi-phase workflows, each step gets its own retry policy with exponential backoff:

```csharp
[BulkOperation("onboard-employees")]
public class EmployeeOnboarding : IBulkPipelineOperation<Meta, Row>
{
    // ... validation methods ...
    public IEnumerable<IBulkStep<Meta, Row>> GetSteps()
    {
        yield return new CreateAdAccountStep();   // MaxRetries = 3
        yield return new AssignEquipmentStep();    // MaxRetries = 2
        yield return new SendWelcomeEmailStep();   // MaxRetries = 1
    }
}
```

Async steps support **polling** (periodic completion checks) and **signal** (external REST callback) modes for long-running external work.

## Dashboard

Drop-in Blazor Server UI for monitoring and managing operations:

```csharp
services.AddBulkSharpDashboard();
app.UseBulkSharpDashboard();
```

Operation list with filtering, progress tracking, per-row error drill-down, file upload with real-time validation, and a full REST API.

## Packages

| Package | Description |
|---------|-------------|
| `BulkSharp` | Meta-package with DI registration, builders, and defaults |
| `BulkSharp.Core` | Abstractions, domain models, and attributes |
| `BulkSharp.Processing` | Processing engine, data formats, storage, and scheduling |
| `BulkSharp.Api` | HTTP API endpoints, with no UI dependency |
| `BulkSharp.Dashboard` | Blazor Server monitoring UI, built on `BulkSharp.Api` |
| `BulkSharp.Data.EntityFramework` | SQL Server persistence via EF Core |
| `BulkSharp.Files.S3` | Amazon S3 file storage |
| `BulkSharp.Gateway` | Multi-service API gateway with routing and aggregation |

Most consumers only need `BulkSharp`. Add optional packages as needed.

### Choosing a front end

The HTTP API and the UI are separate packages, so you are not committed to Blazor.

- **Want a UI immediately?** Add `BulkSharp.Dashboard` and call `UseBulkSharpDashboard()`.
  One line gives you a working dashboard in-process.
- **Building your own front end** in React, Angular, Vue or anything else? Add
  `BulkSharp.Api` alone. Nothing Razor or Blazor is published with your application, and
  the OpenAPI document at `/openapi/v1.json` generates a typed client in any language.

See [Building a custom dashboard](docs/guides/building-a-custom-dashboard.md).

## Samples

```bash
dotnet run --project samples/BulkSharp.Sample.UserImport      # Console app
dotnet run --project samples/BulkSharp.Sample.Dashboard        # Web app + dashboard
dotnet run --project samples/BulkSharp.Sample.Production.AppHost  # Aspire + EF + S3
```

## Documentation

- [Getting Started](https://github.com/kalfonh/BulkSharp/blob/main/docs/getting-started/quick-start.md)
- [Architecture](https://github.com/kalfonh/BulkSharp/blob/main/docs/guides/architecture.md)
- [Configuration](https://github.com/kalfonh/BulkSharp/blob/main/docs/guides/configuration.md)
- [Step Operations](https://github.com/kalfonh/BulkSharp/blob/main/docs/guides/step-operations.md)
- [Async Steps](https://github.com/kalfonh/BulkSharp/blob/main/docs/guides/async-steps.md)
- [Dashboard](https://github.com/kalfonh/BulkSharp/blob/main/docs/guides/dashboard.md)
- [Error Handling](https://github.com/kalfonh/BulkSharp/blob/main/docs/guides/error-handling.md)
- [Custom Providers](https://github.com/kalfonh/BulkSharp/blob/main/docs/guides/custom-providers.md)
- [Production Deployment](https://github.com/kalfonh/BulkSharp/blob/main/docs/guides/production.md)

## Project status

BulkSharp is pre-1.0. Where it stands today, the readiness scorecard and known risks are in
[docs/project/STATUS.md](docs/project/STATUS.md); what is planned, in progress and why is in
[ROADMAP.md](ROADMAP.md); how the system fits together is in the [system map](docs/project/system-map.md).

## License

[MIT](LICENSE)
