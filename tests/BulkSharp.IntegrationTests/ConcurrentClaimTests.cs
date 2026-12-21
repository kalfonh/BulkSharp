using System.Collections.Concurrent;
using BulkSharp.Core.Configuration;

namespace BulkSharp.IntegrationTests;

/// <summary>
/// Several workers pick up the same Pending operation at the same moment (Phase 2 repro R1, scaled to the
/// roadmap's 3 workers x 50 operations). Exactly one must claim it, every row must run once, and every
/// operation must end Completed. Runs on the in-memory stores; the same scenario against SQL Server is
/// part of the multi-instance suite.
/// </summary>
[Trait("Category", "Integration")]
[Collection(SerialLoadCollection.Name)]
public class ConcurrentClaimTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task ThreeWorkersRaceForEachOperation_ExactlyOneProcessesIt(int maxRowConcurrency)
    {
        const int workers = 3, operations = 50, rows = 20;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBulkSharp(builder => builder
            .UseFileStorage(fs => fs.UseInMemory())
            .UseMetadataStorage(ms => ms.UseInMemory()));
        services.Configure<BulkSharpOptions>(o => o.MaxRowConcurrency = maxRowConcurrency);
        services.AddSingleton<IBulkScheduler, ManualScheduler>();
        services.AddScoped<ClaimRaceOperation>();
        await using var provider = services.BuildServiceProvider();

        var calls = new ConcurrentDictionary<string, int>();
        ClaimRaceOperation.Calls = calls;
        var service = provider.GetRequiredService<IBulkOperationService>();

        for (var op = 0; op < operations; op++)
        {
            var csv = new StringBuilder("Name\n");
            for (var r = 0; r < rows; r++)
                csv.Append($"op{op}-row{r}\n");

            var id = await service.CreateBulkOperationAsync(
                ClaimRaceOperation.Name, new MemoryStream(Encoding.UTF8.GetBytes(csv.ToString())), "race.csv", new ClaimRaceMetadata(), "test");

            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runs = Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
            {
                await start.Task;
                using var scope = provider.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(id);
            })).ToArray();
            start.SetResult();
            await Task.WhenAll(runs);

            var final = await service.GetBulkOperationAsync(id);
            final!.Status.Should().Be(BulkOperationStatus.Completed, $"operation {op} was raced by {workers} workers");
            final.ProcessedRows.Should().Be(rows);
        }

        calls.Should().HaveCount(operations * rows);
        calls.Values.Should().OnlyContain(count => count == 1, "each row must run exactly once");
    }

    private sealed class ManualScheduler : IBulkScheduler
    {
        public Task ScheduleBulkOperationAsync(Guid bulkOperationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CancelBulkOperationAsync(Guid bulkOperationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

public class ClaimRaceMetadata : IBulkMetadata
{
}

[CsvSchema("1.0")]
public class ClaimRaceRow : IBulkRow
{
    [CsvColumn("Name")]
    public string Name { get; set; } = string.Empty;
    public string? RowId { get; set; }
}

[BulkOperation(Name)]
public class ClaimRaceOperation : IBulkRowOperation<ClaimRaceMetadata, ClaimRaceRow>
{
    public const string Name = "claim-race";

    internal static ConcurrentDictionary<string, int> Calls { get; set; } = new();

    public Task ValidateMetadataAsync(ClaimRaceMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ValidateRowAsync(ClaimRaceRow row, ClaimRaceMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task ProcessRowAsync(ClaimRaceRow row, ClaimRaceMetadata metadata, CancellationToken cancellationToken = default)
    {
        Calls.AddOrUpdate(row.Name, 1, (_, count) => count + 1);
        await Task.Delay(1, cancellationToken);
    }
}
