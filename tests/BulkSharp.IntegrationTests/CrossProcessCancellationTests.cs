using System.Collections.Concurrent;
using BulkSharp.Core.Configuration;
using BulkSharp.Core.Domain.Queries;

namespace BulkSharp.IntegrationTests;

/// <summary>
/// A cancel saved by another process (Phase 2 repro R3): the worker's cancellation token never fires, so the
/// worker has to notice the stored status at a flush and stop. The operation store here hands out copies, like a
/// database, and the scheduler is a no-op, so nothing in-process links the cancel to the worker.
/// </summary>
[Trait("Category", "Integration")]
[Collection(SerialLoadCollection.Name)]
public class CrossProcessCancellationTests
{
    private const int Rows = 1000;

    [Theory]
    [InlineData(1)] // sequential: noticed at the next FlushBatchSize boundary
    [InlineData(4)] // parallel: noticed at the next periodic flush (1 s)
    public async Task CancelSavedByAnotherProcess_StopsTheWorker(int maxRowConcurrency)
    {
        await using var provider = BuildProvider(maxRowConcurrency, flushBatchSize: 10);
        var service = provider.GetRequiredService<IBulkOperationService>();
        var id = await CreateAsync(service, Rows);

        using var workerScope = provider.CreateScope();
        var worker = Task.Run(() => workerScope.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(id));

        await WaitUntilAsync(() => SlowRowOperation.Processed >= 20);
        await service.CancelBulkOperationAsync(id); // saved to the store only; the worker's token is untouched
        var processedAtCancel = SlowRowOperation.Processed;

        await worker.WaitAsync(TimeSpan.FromSeconds(20));

        var operation = await service.GetBulkOperationAsync(id);
        operation!.Status.Should().Be(BulkOperationStatus.Cancelled);
        SlowRowOperation.Processed.Should().BeLessThan(Rows, "the worker must stop instead of running every row");
        (SlowRowOperation.Processed - processedAtCancel).Should().BeLessThan(Rows / 2, "the worker must stop within about one flush (1 s of rows in parallel mode)");
        operation.FailedRows.Should().Be(0, "rows interrupted by a cancel are not failures");

        var failed = await service.QueryBulkRowRecordsAsync(new BulkRowRecordQuery { OperationId = id, State = RowRecordState.Failed, PageSize = 2000 });
        var running = await service.QueryBulkRowRecordsAsync(new BulkRowRecordQuery { OperationId = id, State = RowRecordState.Running, PageSize = 2000 });
        failed.TotalCount.Should().Be(0);
        running.TotalCount.Should().Be(0, "interrupted rows go back to Pending");
    }

    [Fact]
    public async Task CancelSavedByAnotherProcess_DuringValidation_StopsBeforeAnyRowRuns()
    {
        await using var provider = BuildProvider(maxRowConcurrency: 1, flushBatchSize: 10);
        var service = provider.GetRequiredService<IBulkOperationService>();
        var id = await CreateAsync(service, Rows);
        SlowRowOperation.ValidationDelayMs = 5;

        using var workerScope = provider.CreateScope();
        var worker = Task.Run(() => workerScope.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(id));

        await WaitUntilAsync(async () => (await service.GetBulkOperationAsync(id))!.Status == BulkOperationStatus.Validating);
        await service.CancelBulkOperationAsync(id);

        await worker.WaitAsync(TimeSpan.FromSeconds(20));

        (await service.GetBulkOperationAsync(id))!.Status.Should().Be(BulkOperationStatus.Cancelled);
        SlowRowOperation.Processed.Should().Be(0);
    }

    private static ServiceProvider BuildProvider(int maxRowConcurrency, int flushBatchSize)
    {
        SlowRowOperation.Reset();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBulkSharp(builder => builder
            .UseFileStorage(fs => fs.UseInMemory())
            .UseMetadataStorage(ms => ms.UseInMemory()));
        services.Configure<BulkSharpOptions>(o =>
        {
            o.MaxRowConcurrency = maxRowConcurrency;
            o.FlushBatchSize = flushBatchSize;
        });
        services.AddSingleton<IBulkOperationRepository, CopyingOperationRepository>();
        services.AddSingleton<IBulkScheduler, NoopScheduler>();
        services.AddScoped<SlowRowOperation>();
        return services.BuildServiceProvider();
    }

    private static Task<Guid> CreateAsync(IBulkOperationService service, int rows)
    {
        var csv = new StringBuilder("Name\n");
        for (var i = 1; i <= rows; i++)
            csv.Append("row").Append(i).Append('\n');
        return service.CreateBulkOperationAsync(SlowRowOperation.Name, new MemoryStream(Encoding.UTF8.GetBytes(csv.ToString())), "rows.csv", new SlowRowMetadata(), "test");
    }

    private static Task WaitUntilAsync(Func<bool> condition) => WaitUntilAsync(() => Task.FromResult(condition()));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition not reached");
            await Task.Delay(10);
        }
    }

    private sealed class NoopScheduler : IBulkScheduler
    {
        public Task ScheduleBulkOperationAsync(Guid bulkOperationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CancelBulkOperationAsync(Guid bulkOperationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>Stores and returns copies, so each caller holds its own instance, as with a database.</summary>
    private sealed class CopyingOperationRepository : IBulkOperationRepository
    {
        private readonly ConcurrentDictionary<Guid, BulkOperation> _store = new();
        private readonly object _lock = new();

        public Task<BulkOperation> CreateAsync(BulkOperation bulkOperation, CancellationToken cancellationToken = default)
        {
            _store[bulkOperation.Id] = Copy(bulkOperation);
            return Task.FromResult(bulkOperation);
        }

        public Task<BulkOperation?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_store.TryGetValue(id, out var op) ? Copy(op) : null);

        public Task<BulkOperation> UpdateAsync(BulkOperation bulkOperation, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                // Same rule as the EF repository: a status that cannot follow the stored one is a conflict.
                var stored = _store[bulkOperation.Id];
                if (stored.Status != bulkOperation.Status && !BulkOperation.CanTransition(stored.Status, bulkOperation.Status))
                    throw new BulkOperationConflictException(bulkOperation.Id, bulkOperation.Status, stored.Status);
                _store[bulkOperation.Id] = Copy(bulkOperation);
            }
            return Task.FromResult(bulkOperation);
        }

        public Task<bool> TryClaimAsync(Guid id, BulkOperationStatus expectedStatus, BulkOperationStatus newStatus, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                if (!_store.TryGetValue(id, out var stored) || stored.Status != expectedStatus)
                    return Task.FromResult(false);
                stored.Status = newStatus;
                stored.StartedAt ??= DateTime.UtcNow;
                return Task.FromResult(true);
            }
        }

        public Task<PagedResult<BulkOperation>> QueryAsync(BulkOperationQuery query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        private static BulkOperation Copy(BulkOperation o) => new()
        {
            Id = o.Id,
            OperationName = o.OperationName,
            FileId = o.FileId,
            FileName = o.FileName,
            MetadataJson = o.MetadataJson,
            CreatedBy = o.CreatedBy,
            Source = o.Source,
            NotificationOptionsJson = o.NotificationOptionsJson,
            CreatedAt = o.CreatedAt,
            StartedAt = o.StartedAt,
            CompletedAt = o.CompletedAt,
            Status = o.Status,
            TotalRows = o.TotalRows,
            ProcessedRows = o.ProcessedRows,
            SuccessfulRows = o.SuccessfulRows,
            FailedRows = o.FailedRows,
            RetryCount = o.RetryCount,
            ErrorMessage = o.ErrorMessage,
            FileSize = o.FileSize
        };
    }
}

public class SlowRowMetadata : IBulkMetadata
{
}

[CsvSchema("1.0")]
public class SlowRow : IBulkRow
{
    [CsvColumn("Name")]
    public string Name { get; set; } = string.Empty;
    public string? RowId { get; set; }
}

[BulkOperation(Name)]
public class SlowRowOperation : IBulkRowOperation<SlowRowMetadata, SlowRow>
{
    public const string Name = "slow-row";

    private static int _processed;
    internal static int Processed => Volatile.Read(ref _processed);
    internal static int ValidationDelayMs { get; set; }

    internal static void Reset()
    {
        Interlocked.Exchange(ref _processed, 0);
        ValidationDelayMs = 0;
    }

    public Task ValidateMetadataAsync(SlowRowMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ValidateRowAsync(SlowRow row, SlowRowMetadata metadata, CancellationToken cancellationToken = default) =>
        ValidationDelayMs > 0 ? Task.Delay(ValidationDelayMs, cancellationToken) : Task.CompletedTask;

    public async Task ProcessRowAsync(SlowRow row, SlowRowMetadata metadata, CancellationToken cancellationToken = default)
    {
        await Task.Delay(20, cancellationToken);
        Interlocked.Increment(ref _processed);
    }
}
