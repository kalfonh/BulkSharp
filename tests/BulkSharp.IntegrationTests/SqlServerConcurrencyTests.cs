using System.Collections.Concurrent;
using BulkSharp.Core.Configuration;
using BulkSharp.Data.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace BulkSharp.IntegrationTests;

/// <summary>
/// Several BulkSharp instances (separate service providers) sharing one SQL Server database and one file folder,
/// as in a scaled-out deployment. Runs only when <c>BULKSHARP_TEST_SQLSERVER</c> is set; each test class instance
/// creates and drops its own database.
/// </summary>
[Trait("Category", "SqlServer")]
[Collection(SerialLoadCollection.Name)]
public sealed class SqlServerConcurrencyTests : IAsyncLifetime
{
    private readonly string _connectionString;
    private readonly string _fileRoot = Path.Combine(Path.GetTempPath(), "bulksharp-sql-" + Guid.NewGuid().ToString("N")[..12]);
    private readonly List<ServiceProvider> _instances = [];

    public SqlServerConcurrencyTests()
    {
        var server = Environment.GetEnvironmentVariable(SqlServerFactAttribute.ConnectionStringVariable) ?? string.Empty;
        _connectionString = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(server)
        {
            InitialCatalog = "BulkSharpConcurrency_" + Guid.NewGuid().ToString("N")[..12],
        }.ConnectionString;
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerFactAttribute.ConnectionStringVariable)))
            return;

        await NewInstance().MigrateBulkSharpDatabaseAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var instance in _instances)
            await instance.DisposeAsync();

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerFactAttribute.ConnectionStringVariable)))
        {
            await using var context = new BulkSharpDbContext(new DbContextOptionsBuilder<BulkSharpDbContext>().UseSqlServer(_connectionString).Options);
            await context.Database.EnsureDeletedAsync();
        }

        if (Directory.Exists(_fileRoot))
            Directory.Delete(_fileRoot, recursive: true);
    }

    [SqlServerFact]
    public async Task TryClaim_ExactlyOneInstanceWinsEachOperation()
    {
        var instances = Enumerable.Range(0, 3).Select(_ => NewInstance()).ToList();
        var service = instances[0].GetRequiredService<IBulkOperationService>();

        for (var i = 0; i < 20; i++)
        {
            var id = await CreateAsync(service, rows: 1, prefix: $"c{i}");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var claims = instances.Select(instance => Task.Run(async () =>
            {
                await start.Task;
                return await instance.GetRequiredService<IBulkOperationRepository>()
                    .TryClaimAsync(id, BulkOperationStatus.Pending, BulkOperationStatus.Validating);
            })).ToArray();
            start.SetResult();

            (await Task.WhenAll(claims)).Count(won => won).Should().Be(1, $"operation {i} must have exactly one owner");
            var stored = await service.GetBulkOperationAsync(id);
            stored!.Status.Should().Be(BulkOperationStatus.Validating);
            stored.StartedAt.Should().NotBeNull();
        }
    }

    [SqlServerFact]
    public async Task ThreeInstancesRaceForEachOperation_EveryOperationCompletesAndEachRowRunsOnce()
    {
        // Phase 2 repro R1: before R-008, 29 of 30 raced operations ended stuck in Validating or Failed.
        const int operations = 20, rows = 20;
        var instances = Enumerable.Range(0, 3).Select(_ => NewInstance()).ToList();
        var service = instances[0].GetRequiredService<IBulkOperationService>();
        var calls = new ConcurrentDictionary<string, int>();
        SqlRaceOperation.Calls = calls;

        for (var op = 0; op < operations; op++)
        {
            var id = await CreateAsync(service, rows, prefix: $"op{op}-");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runs = instances.Select(instance => Task.Run(async () =>
            {
                await start.Task;
                using var scope = instance.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(id);
            })).ToArray();
            start.SetResult();
            await Task.WhenAll(runs);

            var final = await service.GetBulkOperationAsync(id);
            final!.Status.Should().Be(BulkOperationStatus.Completed, $"operation {op} was raced by 3 instances");
            final.ProcessedRows.Should().Be(rows);
        }

        calls.Should().HaveCount(operations * rows);
        calls.Values.Should().OnlyContain(count => count == 1, "each row must run exactly once");
    }

    [SqlServerFact]
    public async Task Update_AfterAnotherInstanceCancelled_ThrowsConflictAndKeepsCancelled()
    {
        var worker = NewInstance();
        var api = NewInstance();
        var id = await CreateAsync(api.GetRequiredService<IBulkOperationService>(), rows: 1, prefix: "u");
        var workerRepository = worker.GetRequiredService<IBulkOperationRepository>();

        (await workerRepository.TryClaimAsync(id, BulkOperationStatus.Pending, BulkOperationStatus.Validating)).Should().BeTrue();
        var workerCopy = (await workerRepository.GetByIdAsync(id))!;
        workerCopy.MarkRunning();
        await workerRepository.UpdateAsync(workerCopy);

        await api.GetRequiredService<IBulkOperationService>().CancelBulkOperationAsync(id);

        workerCopy.RecordRowResult(success: true); // a progress write with the worker's stale row version
        var act = () => workerRepository.UpdateAsync(workerCopy);

        (await act.Should().ThrowAsync<BulkOperationConflictException>())
            .Which.CurrentStatus.Should().Be(BulkOperationStatus.Cancelled);
        (await workerRepository.GetByIdAsync(id))!.Status.Should().Be(BulkOperationStatus.Cancelled);
    }

    private ServiceProvider NewInstance()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBulkSharp(builder => builder
            .UseFileStorage(fs => fs.UseFileSystem(o => o.BasePath = _fileRoot))
            .UseMetadataStorage(ms => ms.UseSqlServer(o => o.ConnectionString = _connectionString)));
        services.AddSingleton<IBulkScheduler, NoopScheduler>();
        services.AddScoped<SqlRaceOperation>();
        var provider = services.BuildServiceProvider();
        _instances.Add(provider);
        return provider;
    }

    private static Task<Guid> CreateAsync(IBulkOperationService service, int rows, string prefix)
    {
        var csv = new StringBuilder("Name\n");
        for (var r = 0; r < rows; r++)
            csv.Append(prefix).Append("row").Append(r).Append('\n');
        return service.CreateBulkOperationAsync(SqlRaceOperation.Name, new MemoryStream(Encoding.UTF8.GetBytes(csv.ToString())), "race.csv", new SqlRaceMetadata(), "test");
    }

    private sealed class NoopScheduler : IBulkScheduler
    {
        public Task ScheduleBulkOperationAsync(Guid bulkOperationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CancelBulkOperationAsync(Guid bulkOperationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

public class SqlRaceMetadata : IBulkMetadata
{
}

[CsvSchema("1.0")]
public class SqlRaceRow : IBulkRow
{
    [CsvColumn("Name")]
    public string Name { get; set; } = string.Empty;
    public string? RowId { get; set; }
}

[BulkOperation(Name)]
public class SqlRaceOperation : IBulkRowOperation<SqlRaceMetadata, SqlRaceRow>
{
    public const string Name = "sql-race";

    internal static ConcurrentDictionary<string, int> Calls { get; set; } = new();

    public Task ValidateMetadataAsync(SqlRaceMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ValidateRowAsync(SqlRaceRow row, SqlRaceMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task ProcessRowAsync(SqlRaceRow row, SqlRaceMetadata metadata, CancellationToken cancellationToken = default)
    {
        Calls.AddOrUpdate(row.Name, 1, (_, count) => count + 1);
        await Task.Delay(2, cancellationToken);
    }
}
