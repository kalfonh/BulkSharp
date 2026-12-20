using BulkSharp.Core.Abstractions.Events;
using BulkSharp.Core.Contracts;
using BulkSharp.Data.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace BulkSharp.IntegrationTests;

/// <summary>
/// Runs only when <c>BULKSHARP_TEST_SQLSERVER</c> holds a SQL Server connection string whose
/// login may create databases. Each test creates and drops its own database.
/// </summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public const string ConnectionStringVariable = "BULKSHARP_TEST_SQLSERVER";

    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionStringVariable)))
            Skip = $"Set {ConnectionStringVariable} to a SQL Server connection string to run migration tests.";
    }
}

/// <summary>
/// Applies the shipped migrations and upgrade script to a real SQL Server, covering the paths
/// a 0.1.0 host takes to reach 0.2.0.
/// </summary>
[Trait("Category", "SqlServer")]
public sealed class SqlServerMigrationTests : IAsyncLifetime
{
    private readonly string _connectionString;
    private ServiceProvider? _provider;

    public SqlServerMigrationTests()
    {
        var server = Environment.GetEnvironmentVariable(SqlServerFactAttribute.ConnectionStringVariable) ?? string.Empty;
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(server)
        {
            InitialCatalog = "BulkSharpMigrations_" + Guid.NewGuid().ToString("N")[..12],
        };
        _connectionString = builder.ConnectionString;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_provider != null)
            await _provider.DisposeAsync();

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerFactAttribute.ConnectionStringVariable)))
        {
            await using var context = CreateContext();
            await context.Database.EnsureDeletedAsync();
        }
    }

    [SqlServerFact]
    public async Task Migrate_CreatesTheCurrentSchemaOnAnEmptyServer()
    {
        var services = Services();

        await services.MigrateBulkSharpDatabaseAsync();
        await services.MigrateBulkSharpDatabaseAsync(); // second run is a no-op

        await AssertCurrentSchemaAsync();
        await AssertDurableEventStoreWorksAsync(services);
    }

    [SqlServerFact]
    public async Task Migrate_UpgradesA010DatabaseCreatedByEnsureCreated()
    {
        await CreateEnsureCreated010DatabaseAsync();
        var operationId = await InsertOperationWith010ColumnsAsync();

        var services = Services();
        await services.MigrateBulkSharpDatabaseAsync();

        await AssertCurrentSchemaAsync();
        var existing = await services.GetRequiredService<IBulkOperationRepository>().GetByIdAsync(operationId);
        existing.Should().NotBeNull("upgrading must keep 0.1.0 operations readable by 0.2.0");
        existing!.OperationName.Should().Be("legacy-import");
        await AssertDurableEventStoreWorksAsync(services);
    }

    [SqlServerFact]
    public async Task Migrate_AdoptsA020DatabaseCreatedByEnsureCreated()
    {
        await using (var context = CreateContext())
            await context.Database.EnsureCreatedAsync();

        await Services().MigrateBulkSharpDatabaseAsync();

        await AssertCurrentSchemaAsync();
    }

    [SqlServerFact]
    public async Task UpgradeScript_UpgradesA010DatabaseAndIsRepeatable()
    {
        await CreateEnsureCreated010DatabaseAsync();
        var operationId = await InsertOperationWith010ColumnsAsync();
        var script = await File.ReadAllTextAsync(Path.Combine(
            FindRepositoryRoot(), "src", "BulkSharp.Data.EntityFramework", "Sql", "upgrade-0.1.0-to-0.2.0.sql"));

        await ExecuteBatchesAsync(script);
        await ExecuteBatchesAsync(script);

        await AssertCurrentSchemaAsync();

        // Migrations take over cleanly from the script.
        var services = Services();
        await services.MigrateBulkSharpDatabaseAsync();
        (await services.GetRequiredService<IBulkOperationRepository>().GetByIdAsync(operationId)).Should().NotBeNull();
        await AssertDurableEventStoreWorksAsync(services);
    }

    [SqlServerFact]
    public async Task SchemaScript_CreatesTheCurrentSchemaOnAnEmptyDatabase()
    {
        await CreateEmptyDatabaseAsync();

        var script = await File.ReadAllTextAsync(Path.Combine(
            FindRepositoryRoot(), "src", "BulkSharp.Data.EntityFramework", "Sql", "bulksharp-schema.sql"));
        await ExecuteBatchesAsync(script);

        await AssertCurrentSchemaAsync();
    }

    private IServiceProvider Services()
    {
        _provider ??= new ServiceCollection()
            .AddBulkSharpSqlServer(o => o.ConnectionString = _connectionString)
            .BuildServiceProvider();
        return _provider;
    }

    private BulkSharpDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<BulkSharpDbContext>().UseSqlServer(_connectionString).Options);

    private async Task CreateEmptyDatabaseAsync()
    {
        await using var context = CreateContext();
        var creator = context.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync())
            await creator.CreateAsync();
    }

    /// <summary>
    /// Reproduces what a 0.1.0 host left behind after EnsureCreated: the 0.1.0 tables and no
    /// migration history.
    /// </summary>
    private async Task CreateEnsureCreated010DatabaseAsync()
    {
        await CreateEmptyDatabaseAsync();
        await using var context = CreateContext();
        var script = context.GetService<IMigrator>().GenerateScript(
            fromMigration: Migration.InitialDatabase,
            toMigration: BulkSharpDatabaseMigrationExtensions.InitialCreateMigration);
        await ExecuteBatchesAsync(script);
        await context.Database.ExecuteSqlRawAsync("DROP TABLE [__EFMigrationsHistory]");

        (await ScalarAsync("SELECT [Value] = COUNT(*) FROM sys.tables WHERE name = N'BulkOperationEvents'")).Should().Be(0);
    }

    private async Task<Guid> InsertOperationWith010ColumnsAsync()
    {
        var id = Guid.NewGuid();
        await using var context = CreateContext();
        await context.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO [BulkOperations] ([Id], [OperationName], [FileId], [FileName], [MetadataJson], [CreatedBy], [Source],
                [CreatedAt], [Status], [TotalRows], [ProcessedRows], [SuccessfulRows], [FailedRows], [FileSize])
            VALUES ({id}, {"legacy-import"}, {Guid.NewGuid()}, {"users.csv"}, {"{}"}, {"ops"}, {"local"},
                {DateTime.UtcNow}, {0}, {0}, {0}, {0}, {0}, {0})");
        return id;
    }

    private async Task AssertCurrentSchemaAsync()
    {
        (await ScalarAsync("SELECT [Value] = COUNT(*) FROM sys.tables WHERE name IN (N'BulkOperations', N'BulkFiles', N'BulkRowRecords', N'BulkRowRetryHistory', N'BulkOperationEvents')"))
            .Should().Be(5);
        (await ScalarAsync("SELECT [Value] = CASE WHEN COL_LENGTH(N'BulkOperations', N'NotificationOptionsJson') IS NULL THEN 0 ELSE 1 END"))
            .Should().Be(1);
        (await ScalarAsync("SELECT [Value] = COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID(N'BulkOperationEvents') AND name LIKE N'IX[_]%'"))
            .Should().Be(2);

        await using var context = CreateContext();
        (await context.Database.GetAppliedMigrationsAsync()).Should().Equal(context.Database.GetMigrations());
        (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
    }

    private static async Task AssertDurableEventStoreWorksAsync(IServiceProvider services)
    {
        var store = services.GetRequiredService<IBulkOperationEventStore>();
        var operationId = Guid.NewGuid();
        var first = await store.AppendAsync(new OperationEventDto(0, operationId, "probe", "Created", OperationEventSeverity.Info, "created", DateTime.UtcNow));
        var second = await store.AppendAsync(new OperationEventDto(0, operationId, "probe", "Completed", OperationEventSeverity.Info, "done", DateTime.UtcNow));
        second.Sequence.Should().BeGreaterThan(first.Sequence);
    }

    private async Task<int> ScalarAsync(string sql)
    {
        await using var context = CreateContext();
        var rows = await context.Database.SqlQueryRaw<int>(sql).ToListAsync();
        return rows.Single();
    }

    /// <summary>Runs a script the way sqlcmd does: GO-separated batches on one session.</summary>
    private async Task ExecuteBatchesAsync(string script)
    {
        await using var context = CreateContext();
        await context.Database.OpenConnectionAsync();
        foreach (var batch in Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch))
                await context.Database.ExecuteSqlRawAsync(batch);
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "src", "BulkSharp.Data.EntityFramework")))
            directory = directory.Parent;

        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }
}
