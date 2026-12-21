using BulkSharp.Core.Configuration;
using BulkSharp.Core.Domain.Queries;

namespace BulkSharp.IntegrationTests;

/// <summary>
/// Cancels operations while the Channels scheduler is running them with parallel row execution,
/// and checks that the operation, its row records and the scheduler all end in a sane state.
/// </summary>
[Trait("Category", "Integration")]
public class CancellationUnderLoadTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Cancel_RunningParallelOperation_StopsProcessingAndEndsCancelled()
    {
        await using var host = await TestHost.StartAsync(maxRowConcurrency: 4, workerCount: 2);

        var operationId = await host.CreateAsync(CancelLoadOperation.Name, rows: 400);
        await host.WaitUntilAsync(operationId, op => op.Status == BulkOperationStatus.Running && op.ProcessedRows >= 8);

        await host.Service.CancelBulkOperationAsync(operationId);
        var processedAtCancel = (await host.GetAsync(operationId)).ProcessedRows;

        // Give the in-flight rows time to unwind, then make sure no new rows were started.
        await Task.Delay(1500);
        var operation = await host.GetAsync(operationId);

        operation.Status.Should().Be(BulkOperationStatus.Cancelled);
        operation.CompletedAt.Should().NotBeNull();
        operation.ProcessedRows.Should().BeLessThan(400, "cancellation must stop the remaining rows");

        await Task.Delay(1000);
        (await host.GetAsync(operationId)).ProcessedRows.Should().Be(operation.ProcessedRows,
            "no rows may be processed once the operation has been cancelled");
    }

    [Fact(Skip = "Known bug: cancelling a parallel operation records in-flight and still-buffered rows as failed rows ('A task was canceled.').")]
    public async Task Cancel_RunningParallelOperation_DoesNotRecordCancelledRowsAsFailures()
    {
        await using var host = await TestHost.StartAsync(maxRowConcurrency: 4, workerCount: 1);

        var operationId = await host.CreateAsync(CancelLoadOperation.Name, rows: 400);
        await host.WaitUntilAsync(operationId, op => op.Status == BulkOperationStatus.Running && op.ProcessedRows >= 8);

        await host.Service.CancelBulkOperationAsync(operationId);
        await Task.Delay(2500); // past the 1s periodic flush in ParallelRowExecutionStrategy

        var operation = await host.GetAsync(operationId);
        var failed = await host.Service.QueryBulkRowRecordsAsync(new BulkRowRecordQuery
        {
            OperationId = operationId,
            State = RowRecordState.Failed,
            PageSize = 1000
        });

        // Rows interrupted by the cancel, and rows still buffered in the strategy's channel,
        // must not be reported as row failures: none of the rows actually failed.
        operation.FailedRows.Should().Be(0, "no row failed; the operation was cancelled");
        failed.TotalCount.Should().Be(0, "cancellation is not a row failure");
    }

    [Fact]
    public async Task Cancel_RunningParallelOperation_LeavesNoRowRecordsInRunningState()
    {
        await using var host = await TestHost.StartAsync(maxRowConcurrency: 4, workerCount: 1);

        var operationId = await host.CreateAsync(CancelLoadOperation.Name, rows: 400);
        await host.WaitUntilAsync(operationId, op => op.Status == BulkOperationStatus.Running && op.ProcessedRows >= 8);

        await host.Service.CancelBulkOperationAsync(operationId);
        await Task.Delay(2500); // past the 1s periodic flush in ParallelRowExecutionStrategy

        var running = await host.Service.QueryBulkRowRecordsAsync(new BulkRowRecordQuery
        {
            OperationId = operationId,
            State = RowRecordState.Running,
            PageSize = 1000
        });

        running.TotalCount.Should().Be(0,
            "a cancelled operation must not leave row records that claim to still be running");
    }

    [Fact]
    public async Task Cancel_OneOperation_SchedulerKeepsProcessingOthers()
    {
        await using var host = await TestHost.StartAsync(maxRowConcurrency: 4, workerCount: 1);

        var victim = await host.CreateAsync(CancelLoadOperation.Name, rows: 400);
        var follower = await host.CreateAsync(CancelLoadOperation.Name, rows: 8);

        await host.WaitUntilAsync(victim, op => op.Status == BulkOperationStatus.Running && op.ProcessedRows >= 4);
        await host.Service.CancelBulkOperationAsync(victim);

        // The single worker must be freed by the cancel and pick up the queued operation.
        var followerOp = await host.WaitUntilAsync(follower, op => op.Status == BulkOperationStatus.Completed);
        followerOp.ProcessedRows.Should().Be(8);
        (await host.GetAsync(victim)).Status.Should().Be(BulkOperationStatus.Cancelled);
    }

    [Fact]
    public async Task Cancel_QueuedOperationBehindBusyWorker_IsNeverProcessed()
    {
        await using var host = await TestHost.StartAsync(maxRowConcurrency: 2, workerCount: 1);

        // The blocker is cancelled below, so its size only has to outlast the wait for it to start,
        // even on a loaded CI runner where the 20 ms poll can stall for seconds.
        var blocker = await host.CreateAsync(CancelLoadOperation.Name, rows: 400);
        var queued = await host.CreateAsync(CancelLoadOperation.Name, rows: 40);

        await host.WaitUntilAsync(blocker, op => op.Status is BulkOperationStatus.Validating or BulkOperationStatus.Running);
        (await host.GetAsync(queued)).Status.Should().Be(BulkOperationStatus.Pending);

        await host.Service.CancelBulkOperationAsync(queued);
        await host.Service.CancelBulkOperationAsync(blocker);
        await Task.Delay(1500);

        var queuedOp = await host.GetAsync(queued);
        queuedOp.Status.Should().Be(BulkOperationStatus.Cancelled);
        queuedOp.ProcessedRows.Should().Be(0);
        queuedOp.TotalRows.Should().Be(0, "a cancelled pending operation must not even be validated");
    }

    [Fact]
    public async Task Cancel_HalfOfManyConcurrentOperations_AllReachExpectedTerminalState()
    {
        await using var host = await TestHost.StartAsync(maxRowConcurrency: 4, workerCount: 4);

        var ids = new List<Guid>();
        for (var i = 0; i < 16; i++)
            ids.Add(await host.CreateAsync(CancelLoadOperation.Name, rows: 120));

        // Cancel every other operation at whatever stage it happens to be in (Pending or Running),
        // but avoid the Validating window, which is covered separately. Each operation runs for
        // about 3 s, so none can finish between the status check and the cancel on a loaded runner.
        var cancelled = new List<Guid>();
        for (var i = 0; i < ids.Count; i += 2)
        {
            var op = await host.GetAsync(ids[i]);
            if (op.Status is BulkOperationStatus.Pending or BulkOperationStatus.Running)
            {
                await host.Service.CancelBulkOperationAsync(ids[i]);
                cancelled.Add(ids[i]);
            }
        }

        foreach (var id in ids)
        {
            var op = await host.WaitUntilAsync(id, o => o.Status is BulkOperationStatus.Completed
                or BulkOperationStatus.CompletedWithErrors or BulkOperationStatus.Failed or BulkOperationStatus.Cancelled);

            if (cancelled.Contains(id))
                op.Status.Should().Be(BulkOperationStatus.Cancelled, $"operation {id} was cancelled");
            else
                op.Status.Should().Be(BulkOperationStatus.Completed, $"operation {id} was not cancelled");
        }
    }

    [Fact(Skip = "Known bug: BulkOperationService.CancelBulkOperationAsync ignores operations in Validating, so the operation runs to Completed.")]
    public async Task Cancel_OperationWhileValidating_EndsCancelled()
    {
        await using var host = await TestHost.StartAsync(maxRowConcurrency: 4, workerCount: 1);

        var operationId = await host.CreateAsync(SlowValidationOperation.Name, rows: 100);
        await host.WaitUntilAsync(operationId, op => op.Status == BulkOperationStatus.Validating);

        await host.Service.CancelBulkOperationAsync(operationId);

        var operation = await host.WaitUntilAsync(operationId, op => op.Status is BulkOperationStatus.Completed
            or BulkOperationStatus.CompletedWithErrors or BulkOperationStatus.Failed or BulkOperationStatus.Cancelled);

        operation.Status.Should().Be(BulkOperationStatus.Cancelled,
            "BulkOperation.MarkCancelled allows Validating, so a cancel request during validation must take effect");
        operation.ProcessedRows.Should().Be(0);
    }

    private sealed class TestHost : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly List<IHostedService> _hostedServices;

        private TestHost(ServiceProvider provider, List<IHostedService> hostedServices)
        {
            _provider = provider;
            _hostedServices = hostedServices;
            Service = provider.GetRequiredService<IBulkOperationService>();
        }

        public IBulkOperationService Service { get; }

        public static async Task<TestHost> StartAsync(int maxRowConcurrency, int workerCount)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddBulkSharp(builder => builder
                .UseFileStorage(fs => fs.UseInMemory())
                .UseMetadataStorage(ms => ms.UseInMemory())
                .UseScheduler(s => s.UseChannels(o =>
                {
                    o.WorkerCount = workerCount;
                    o.ShutdownTimeout = TimeSpan.FromSeconds(2);
                })));
            services.Configure<BulkSharpOptions>(o => o.MaxRowConcurrency = maxRowConcurrency);
            services.AddScoped<CancelLoadOperation>();
            services.AddScoped<SlowValidationOperation>();

            var provider = services.BuildServiceProvider();
            var hosted = provider.GetServices<IHostedService>().ToList();
            foreach (var service in hosted)
                await service.StartAsync(CancellationToken.None);

            return new TestHost(provider, hosted);
        }

        public Task<Guid> CreateAsync(string operationName, int rows)
        {
            var csv = new StringBuilder("Name\n");
            for (var i = 1; i <= rows; i++)
                csv.Append("row").Append(i).Append('\n');

            return Service.CreateBulkOperationAsync(
                operationName,
                new MemoryStream(Encoding.UTF8.GetBytes(csv.ToString())),
                "load.csv",
                new CancelLoadMetadata(),
                "load-test");
        }

        public async Task<BulkOperation> GetAsync(Guid id) =>
            (await Service.GetBulkOperationAsync(id))!;

        public async Task<BulkOperation> WaitUntilAsync(Guid id, Func<BulkOperation, bool> condition)
        {
            var deadline = DateTime.UtcNow + WaitTimeout;
            while (true)
            {
                var op = await GetAsync(id);
                if (condition(op))
                    return op;
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException($"Operation {id} did not reach the expected state; last status {op.Status}, processed {op.ProcessedRows}");
                await Task.Delay(20);
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var service in Enumerable.Reverse(_hostedServices))
                await service.StopAsync(CancellationToken.None);
            await _provider.DisposeAsync();
        }
    }
}

public class CancelLoadMetadata : IBulkMetadata
{
}

[CsvSchema("1.0")]
public class CancelLoadRow : IBulkRow
{
    [CsvColumn("Name")]
    public string Name { get; set; } = string.Empty;
    public string? RowId { get; set; }
}

[BulkOperation(Name)]
public class CancelLoadOperation : IBulkPipelineOperation<CancelLoadMetadata, CancelLoadRow>
{
    public const string Name = "cancel-load";

    public Task ValidateMetadataAsync(CancelLoadMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ValidateRowAsync(CancelLoadRow row, CancelLoadMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public IEnumerable<IBulkStep<CancelLoadMetadata, CancelLoadRow>> GetSteps()
    {
        yield return new DelayStep();
    }

    private sealed class DelayStep : IBulkStep<CancelLoadMetadata, CancelLoadRow>
    {
        public string Name => "Delay";
        public int MaxRetries => 0;

        public Task ExecuteAsync(CancelLoadRow row, CancelLoadMetadata metadata, CancellationToken cancellationToken = default) =>
            Task.Delay(100, cancellationToken);
    }
}

[BulkOperation(Name)]
public class SlowValidationOperation : IBulkPipelineOperation<CancelLoadMetadata, CancelLoadRow>
{
    public const string Name = "slow-validation";

    public Task ValidateMetadataAsync(CancelLoadMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ValidateRowAsync(CancelLoadRow row, CancelLoadMetadata metadata, CancellationToken cancellationToken = default) =>
        Task.Delay(50, cancellationToken);

    public IEnumerable<IBulkStep<CancelLoadMetadata, CancelLoadRow>> GetSteps()
    {
        yield return new NoopStep();
    }

    private sealed class NoopStep : IBulkStep<CancelLoadMetadata, CancelLoadRow>
    {
        public string Name => "Noop";
        public int MaxRetries => 0;

        public Task ExecuteAsync(CancelLoadRow row, CancelLoadMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
