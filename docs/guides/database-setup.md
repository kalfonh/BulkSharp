# Database Setup

BulkSharp stores operation metadata, row records, file metadata and operation events in SQL Server via the optional `BulkSharp.Data.EntityFramework` package. This guide covers creating the schema, keeping it current, and upgrading from 0.1.0 to 0.2.0.

## Schema Creation

`BulkSharp.Data.EntityFramework` ships EF Core migrations (from the first release after 0.2.0) for the built-in `BulkSharpDbContext`, plus SQL scripts for teams that apply schema changes themselves. Pick the approach that matches how you register storage.

| You register storage with | Manage the schema with |
|---|---|
| `UseSqlServer` / `AddBulkSharpSqlServer` (built-in `BulkSharpDbContext`) | [Option 1](#option-1-shipped-migrations-built-in-context): `MigrateBulkSharpDatabaseAsync()` at startup or in a deploy step |
| Any registration, schema applied by a DBA or a pipeline | [Option 2](#option-2-sql-scripts): the scripts in the package's `sql/` folder |
| `UseEntityFramework<AppDbContext>()` with your own context | [Option 3](#option-3-consumer-owned-dbcontext): your own migrations, generated with `dotnet ef` |

### Option 1: Shipped migrations (built-in context)

Register SQL Server storage, then apply the migrations once the host is built:

```csharp
services.AddBulkSharp(builder => builder
    .UseMetadataStorage(ms => ms.UseSqlServer(opts =>
        opts.ConnectionString = connectionString)));

var app = builder.Build();
await app.Services.MigrateBulkSharpDatabaseAsync();
```

`MigrateBulkSharpDatabaseAsync` creates the database if it does not exist and applies only the migrations it is missing, recording them in `__EFMigrationsHistory`. Calling it when the schema is current does nothing.

It also adopts databases created by `EnsureCreated`, which have the tables but no migration history. It records the migrations the existing tables already reflect and applies only the rest, so a 0.1.0 database receives just the 0.2.0 changes. See [Upgrading from 0.1.0 to 0.2.0](#upgrading-from-010-to-020).

**Run it from one place.** EF Core migrations take no lock, so two instances migrating at the same moment can collide. In a scaled-out service, run it from a deployment step (for example, a one-off job that starts the host, migrates and exits) or from a single instance before the others start.

The method throws for a context derived from `BulkSharpDbContext` (that context owns its migrations; use Option 3) and for providers other than SQL Server.

### Option 2: SQL scripts

The package includes two scripts under `sql/` in the `.nupkg` (also in the repository at [`src/BulkSharp.Data.EntityFramework/Sql`](https://github.com/kalfonh/BulkSharp/tree/main/src/BulkSharp.Data.EntityFramework/Sql)):

| Script | Use it for |
|---|---|
| `bulksharp-schema.sql` | A new database, or one already managed by the shipped migrations. Idempotent: generated with `dotnet ef migrations script --idempotent`, so it applies only migrations missing from `__EFMigrationsHistory`. |
| `upgrade-0.1.0-to-0.2.0.sql` | An existing 0.1.0 schema, however it was created. Checks for each object before creating it, so it is safe to run twice, and records the migration history so Option 1 can take over later. |

Run them with `sqlcmd`, Azure Data Studio, SSMS or your migration pipeline against the database that holds the BulkSharp tables:

```bash
sqlcmd -S <server> -d <database> -i upgrade-0.1.0-to-0.2.0.sql
```

The scripts set `QUOTED_IDENTIFIER ON` themselves, which the filtered indexes require. If you copy statements out of them, run them with `sqlcmd -I` or in a tool that defaults to it, such as SSMS.

The scripts do not name a schema, so objects go to the default schema of the login that runs them (normally `dbo`), which is the same place `EnsureCreated` and `MigrateBulkSharpDatabaseAsync` use.

### Option 3: Consumer-owned DbContext

If your application has its own `DbContext`, inherit from `BulkSharpDbContext` and manage migrations in your project:

```csharp
public class AppDbContext : BulkSharpDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    // Your additional DbSets here
    public DbSet<MyEntity> MyEntities { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder); // applies BulkSharp entity configuration
        // Your additional configuration here
    }
}

// Registration
services.AddBulkSharp(builder => builder
    .UseMetadataStorage(ms => ms.UseEntityFramework<AppDbContext>()));
```

Then use standard EF Core migration commands:

```bash
dotnet ef migrations add AddBulkSharpSchema -c AppDbContext
dotnet ef database update -c AppDbContext
```

EF Core ties migrations to one context type, so BulkSharp's shipped migrations never apply to `AppDbContext`. After upgrading the BulkSharp package, run `dotnet ef migrations add` again; EF Core compares your last snapshot with the new model and emits only BulkSharp's changes.

### EnsureCreated (development only)

`EnsureCreated` builds the current schema in an empty database and never changes it afterwards, so it cannot upgrade an existing database. It is fine for tests and throwaway environments. Anywhere data must survive an upgrade, use one of the options above; Option 1 also adopts a database that `EnsureCreated` made earlier.

## Upgrading from 0.1.0 to 0.2.0

### What changed

0.2.0 adds to the schema. It does not modify or remove anything, and no existing data is rewritten.

| Change | Why |
|---|---|
| `BulkOperations.NotificationOptionsJson` (`nvarchar(max) NULL`) | Per-operation notification settings |
| `BulkOperationEvents` table, with indexes `IX_BulkOperationEvents_OperationId_Sequence` and `IX_BulkOperationEvents_Timestamp` | Durable operation event feed. `Sequence` is an identity column, so every instance of a scaled-out service shares one ordering |

0.2.0 code does not run against a 0.1.0 schema. Every operation query reads `NotificationOptionsJson`, and EF storage registers the event store that writes to `BulkOperationEvents`, so both fail with `Invalid column name` or `Invalid object name` errors until the schema is upgraded.

### Order of steps

Because the changes are additive and the new column is nullable, 0.1.0 code keeps working on the upgraded schema. That lets you upgrade without downtime:

1. Back up the database.
2. Upgrade the schema (see below).
3. Deploy 0.2.0 to every instance.

If you call `MigrateBulkSharpDatabaseAsync()` at startup on a single instance, steps 2 and 3 happen together.

### Upgrade the schema

Pick the row that matches your 0.1.0 setup:

| 0.1.0 setup | Upgrade |
|---|---|
| Built-in context, schema from `EnsureCreated` | Add `await app.Services.MigrateBulkSharpDatabaseAsync();` at startup (or in a deploy step). It detects the 0.1.0 tables, records the 0.1.0 migration as applied and adds the 0.2.0 changes. Alternatively run `upgrade-0.1.0-to-0.2.0.sql`. |
| Schema applied by scripts | Run `upgrade-0.1.0-to-0.2.0.sql`. |
| Own context with its own migrations | Upgrade the package, run `dotnet ef migrations add BulkSharp_0_2_0 -c AppDbContext`, check that the migration adds only the column and table above, then apply it as usual. |
| Own context, schema from `EnsureCreated` | Run `upgrade-0.1.0-to-0.2.0.sql`. The history rows it writes belong to BulkSharp's built-in context and are ignored by yours. |

To check the result:

```sql
SELECT COL_LENGTH(N'BulkOperations', N'NotificationOptionsJson') AS NotificationColumn,  -- not NULL
       OBJECT_ID(N'BulkOperationEvents', N'U')                    AS EventsTable;         -- not NULL
SELECT MigrationId FROM [__EFMigrationsHistory];  -- 20260318000000_InitialCreate, 20260809000000_AddOperationEvents
```

### Rolling back

Roll back the application first: 0.1.0 code ignores the new column and table, so you can leave the schema upgraded. To remove the 0.2.0 schema as well (this deletes all stored operation events and notification settings):

```sql
DROP TABLE [BulkOperationEvents];
ALTER TABLE [BulkOperations] DROP COLUMN [NotificationOptionsJson];
DELETE FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20260809000000_AddOperationEvents';
```

## Shipped migrations

| Migration | Release | Contents |
|---|---|---|
| `20260318000000_InitialCreate` | 0.1.0 | `BulkOperations`, `BulkFiles`, `BulkRowRecords`, `BulkRowRetryHistory` |
| `20260809000000_AddOperationEvents` | 0.2.0 | `BulkOperations.NotificationOptionsJson`, `BulkOperationEvents` |

The migration IDs carry the release dates so that they sort in release order.

### For maintainers: changing the schema

Any change to `BulkSharpDbContext` needs a migration and a regenerated script; a unit test (`BulkSharpMigrationsTests`) fails until both exist. From `src/BulkSharp.Data.EntityFramework`:

```bash
dotnet tool install --global dotnet-ef --version 8.0.*
dotnet ef migrations add <Name> -o Migrations
dotnet ef migrations script --idempotent -o /tmp/generated.sql
```

Replace everything after the header batch (the first `GO`) in `Sql/bulksharp-schema.sql` with `/tmp/generated.sql`.

Change the generated migration class from `public` to `internal` so it stays out of the package's public API, add its ID to `BulkSharpDatabaseMigrationExtensions` if the baseline logic needs it, and write an `upgrade-<from>-to-<to>.sql` script for teams that apply SQL by hand. `DesignTimeBulkSharpDbContextFactory` lets `dotnet ef` build the context without a host. The SQL Server tests in `BulkSharp.IntegrationTests` (`SqlServerMigrationTests`) apply the migrations and scripts to a real server when `BULKSHARP_TEST_SQLSERVER` holds a connection string; they are skipped otherwise.

## Schema Overview

BulkSharp creates five tables:

| Table | Purpose |
|---|---|
| `BulkOperations` | Operation records with status, counters, metadata JSON |
| `BulkFiles` | File metadata with soft-delete support |
| `BulkRowRecords` | Per-row processing records (validation, steps, errors) |
| `BulkRowRetryHistory` | Snapshot of each failed row attempt before a retry |
| `BulkOperationEvents` | Operation event feed (0.2.0 and later) |

### Column Lengths

Text column sizes come from `BulkSharpLimits` (`BulkSharp.Core.Constants`), which the API and
the operation service also validate against. For example `OperationName` and `CreatedBy` are
100 characters, `FileName` 200 and `ErrorMessage` 2000. Error and event messages longer than
their column are truncated rather than rejected.

### Key Indexes

- `BulkOperations`: Status, CreatedAt, OperationName, CreatedBy
- `BulkRowRecords`: BulkOperationId, State, ErrorType (filtered), SignalKey (filtered), composite unique (BulkOperationId, RowNumber, StepIndex)
- `BulkFiles`: UploadedAt, IsDeleted, composite (StorageProvider, StorageKey)
- `BulkRowRetryHistory`: BulkOperationId, composite (BulkOperationId, RowNumber), composite unique (BulkOperationId, RowNumber, StepIndex, Attempt)
- `BulkOperationEvents`: composite (OperationId, Sequence), Timestamp

### Concurrency Control

`BulkOperations` uses a `RowVersion` column for optimistic concurrency. The EF repository retries up to 5 times on `DbUpdateConcurrencyException`, merging monotonically-increasing counters via `Math.Max`.

## Retry Configuration

The SQL Server provider configures retry-on-failure by default:

```csharp
services.AddBulkSharp(builder => builder
    .UseMetadataStorage(ms => ms.UseSqlServer(opts =>
    {
        opts.ConnectionString = connectionString;
        opts.MaxRetryCount = 3;        // default
        opts.MaxRetryDelay = TimeSpan.FromSeconds(5); // default
    })));
```

This handles transient SQL Server errors (deadlocks, connection resets, timeouts) automatically.
