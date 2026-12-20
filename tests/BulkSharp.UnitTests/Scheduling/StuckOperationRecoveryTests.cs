using System.Collections.Concurrent;
using BulkSharp.Core.Configuration;
using BulkSharp.Core.Domain.Queries;
using BulkSharp.Processing.Scheduling;
using BulkSharp.Processing.Services;
using BulkSharp.Processing.Storage.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BulkSharp.UnitTests;

/// <summary>
/// Crash-recovery behaviour of <see cref="ChannelsScheduler"/> (startup recovery of Pending and stuck
/// Running operations) and <see cref="OrphanedStepRecoveryService"/>, with more stuck work than fits
/// in one page of the recovery queries.
/// </summary>
[Trait("Category", "Unit")]
public class StuckOperationRecoveryTests
{
    private static readonly DateTime LongAgo = DateTime.UtcNow.AddHours(-2);

    // ── ChannelsScheduler: stuck Running operations ─────────────────────

    [Fact]
    public async Task Scheduler_StartupRecovery_FailsStuckRunningOperation()
    {
        var repository = new InMemoryBulkOperationRepository();
        var stuck = await AddOperationAsync(repository, BulkOperationStatus.Running, LongAgo);

        await RunSchedulerStartupAsync(repository);

        stuck.Status.Should().Be(BulkOperationStatus.Failed);
        stuck.ErrorMessage.Should().Contain("stuck");
        stuck.CompletedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Scheduler_StartupRecovery_LeavesRecentRunningOperationsAlone()
    {
        var repository = new InMemoryBulkOperationRepository();
        var recent = await AddOperationAsync(repository, BulkOperationStatus.Running, DateTime.UtcNow.AddSeconds(-5));
        var neverStarted = await AddOperationAsync(repository, BulkOperationStatus.Running, startedAt: null);

        await RunSchedulerStartupAsync(repository);

        recent.Status.Should().Be(BulkOperationStatus.Running);
        neverStarted.Status.Should().Be(BulkOperationStatus.Running);
    }

    [Fact(Skip = "Known bug: ChannelsScheduler stuck-operation recovery pages a status-filtered query while changing that status, so it skips operations (100 of 250 left Running).")]
    public async Task Scheduler_StartupRecovery_FailsEveryStuckRunningOperation_WhenMoreThanOnePage()
    {
        // The scheduler pages Running operations 100 at a time and marks each page Failed before
        // asking for the next page. Because the status filter shrinks as it goes, page 2 skips
        // over operations that moved up into page 1's slot.
        var repository = new InMemoryBulkOperationRepository();
        var stuck = new List<BulkOperation>();
        for (var i = 0; i < 250; i++)
            stuck.Add(await AddOperationAsync(repository, BulkOperationStatus.Running, LongAgo, createdOffset: i));

        await RunSchedulerStartupAsync(repository);

        var stillRunning = stuck.Count(o => o.Status == BulkOperationStatus.Running);
        stillRunning.Should().Be(0, "every operation stuck past the timeout must be recovered, not just some pages of them");
    }

    [Fact(Skip = "Known bug: operations stuck in Validating are never recovered by the scheduler or OrphanedStepRecoveryService.")]
    public async Task Scheduler_StartupRecovery_FailsOperationStuckInValidating()
    {
        // A crash during the validation phase leaves the operation in Validating.
        // The processor refuses to pick up Validating operations, so nothing ever moves it on.
        var repository = new InMemoryBulkOperationRepository();
        var stuck = await AddOperationAsync(repository, BulkOperationStatus.Validating, LongAgo);

        await RunSchedulerStartupAsync(repository);

        stuck.Status.Should().NotBe(BulkOperationStatus.Validating,
            "an operation stuck in Validating past the timeout must be recovered like a stuck Running one");
    }

    // ── ChannelsScheduler: Pending operations ───────────────────────────

    [Fact]
    public async Task Scheduler_StartupRecovery_ReenqueuesEveryPendingOperationExactlyOnce()
    {
        var repository = new InMemoryBulkOperationRepository();
        var pending = new List<Guid>();
        for (var i = 0; i < 250; i++)
            pending.Add((await AddOperationAsync(repository, BulkOperationStatus.Pending, startedAt: null, createdOffset: i)).Id);

        var processed = new ConcurrentDictionary<Guid, int>();
        var allSeen = new TaskCompletionSource();
        var processor = new Mock<IBulkOperationProcessor>();
        processor
            .Setup(p => p.ProcessOperationAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid id, CancellationToken _) =>
            {
                processed.AddOrUpdate(id, 1, (_, n) => n + 1);
                if (processed.Count == pending.Count)
                    allSeen.TrySetResult();
                return Task.CompletedTask;
            });

        await using var scheduler = CreateScheduler(repository, processor.Object, new ChannelsSchedulerOptions
        {
            WorkerCount = 4
        }, out var provider);
        using var _ = provider;

        await scheduler.StartAsync(CancellationToken.None);
        (await Task.WhenAny(allSeen.Task, Task.Delay(10_000))).Should().Be(allSeen.Task, "all pending operations should be recovered");
        await scheduler.StopAsync(CancellationToken.None);

        processed.Keys.Should().BeEquivalentTo(pending);
        processed.Values.Should().OnlyContain(n => n == 1);
    }

    // ── OrphanedStepRecoveryService ─────────────────────────────────────

    [Fact]
    public async Task OrphanRecovery_FailsOldWaitingRowsAndTheirOperation()
    {
        var operations = new InMemoryBulkOperationRepository();
        var rows = new InMemoryBulkRowRecordRepository();
        var operation = await AddOperationAsync(operations, BulkOperationStatus.Running, LongAgo);
        var waiting = await AddWaitingRowsAsync(rows, operation.Id, count: 3, LongAgo);

        await RunOrphanRecoveryAsync(operations, rows);

        operation.Status.Should().Be(BulkOperationStatus.Failed);
        waiting.Should().OnlyContain(r => r.State == RowRecordState.Failed && r.ErrorType == BulkErrorType.SignalFailure);
    }

    [Fact]
    public async Task OrphanRecovery_LeavesRecentWaitingRowsAndOperationAlone()
    {
        var operations = new InMemoryBulkOperationRepository();
        var rows = new InMemoryBulkRowRecordRepository();
        var operation = await AddOperationAsync(operations, BulkOperationStatus.Running, DateTime.UtcNow.AddSeconds(-10));
        var waiting = await AddWaitingRowsAsync(rows, operation.Id, count: 3, DateTime.UtcNow.AddSeconds(-10));

        await RunOrphanRecoveryAsync(operations, rows);

        operation.Status.Should().Be(BulkOperationStatus.Running);
        waiting.Should().OnlyContain(r => r.State == RowRecordState.WaitingForCompletion);
    }

    [Fact]
    public async Task OrphanRecovery_FailsOldRunningOperationWithNoWaitingRows()
    {
        var operations = new InMemoryBulkOperationRepository();
        var rows = new InMemoryBulkRowRecordRepository();
        var operation = await AddOperationAsync(operations, BulkOperationStatus.Running, LongAgo);

        await RunOrphanRecoveryAsync(operations, rows);

        operation.Status.Should().Be(BulkOperationStatus.Failed);
    }

    [Fact(Skip = "Known bug: OrphanedStepRecoveryService pages WaitingForCompletion rows while failing them, so it skips rows (500 of 1500 left waiting).")]
    public async Task OrphanRecovery_FailsEveryOldWaitingRow_WhenMoreThanOnePage()
    {
        // Rows are paged 1000 at a time with a WaitingForCompletion filter and updated to Failed
        // between pages, so the second page skips rows the same way as the operation paging.
        var operations = new InMemoryBulkOperationRepository();
        var rows = new InMemoryBulkRowRecordRepository();
        var operation = await AddOperationAsync(operations, BulkOperationStatus.Running, LongAgo);
        var waiting = await AddWaitingRowsAsync(rows, operation.Id, count: 1500, LongAgo);

        await RunOrphanRecoveryAsync(operations, rows);

        waiting.Count(r => r.State == RowRecordState.WaitingForCompletion)
            .Should().Be(0, "every orphaned row must be failed, not just the first page");
    }

    [Fact(Skip = "Known bug: OrphanedStepRecoveryService pages Running operations while failing them, so it skips operations (200 of 1200 left Running).")]
    public async Task OrphanRecovery_FailsEveryOldRunningOperation_WhenMoreThanOnePage()
    {
        var operations = new InMemoryBulkOperationRepository();
        var rows = new InMemoryBulkRowRecordRepository();
        var stuck = new List<BulkOperation>();
        for (var i = 0; i < 1200; i++)
            stuck.Add(await AddOperationAsync(operations, BulkOperationStatus.Running, LongAgo, createdOffset: i));

        await RunOrphanRecoveryAsync(operations, rows);

        stuck.Count(o => o.Status == BulkOperationStatus.Running)
            .Should().Be(0, "every stuck operation must be failed, not just the first page");
    }

    // ── helpers ─────────────────────────────────────────────────────────

    private static async Task<BulkOperation> AddOperationAsync(
        InMemoryBulkOperationRepository repository,
        BulkOperationStatus status,
        DateTime? startedAt,
        int createdOffset = 0)
    {
        var operation = new BulkOperation
        {
            OperationName = "recovery-test",
            Status = status,
            StartedAt = startedAt,
            CreatedAt = (startedAt ?? DateTime.UtcNow).AddMinutes(-1).AddMilliseconds(createdOffset)
        };
        await repository.CreateAsync(operation);
        return operation;
    }

    private static async Task<List<BulkRowRecord>> AddWaitingRowsAsync(
        InMemoryBulkRowRecordRepository repository, Guid operationId, int count, DateTime startedAt)
    {
        var records = new List<BulkRowRecord>();
        for (var i = 1; i <= count; i++)
        {
            var record = BulkRowRecord.CreateStep(operationId, i, null, "await-signal", 0);
            record.MarkRunning();
            record.StartedAt = startedAt;
            record.MarkWaitingForCompletion();
            records.Add(record);
        }
        await repository.CreateBatchAsync(records);
        return records;
    }

    private static async Task RunSchedulerStartupAsync(InMemoryBulkOperationRepository repository)
    {
        await using var scheduler = CreateScheduler(repository, Mock.Of<IBulkOperationProcessor>(), new ChannelsSchedulerOptions
        {
            WorkerCount = 1,
            StuckOperationTimeout = TimeSpan.FromMinutes(10)
        }, out var provider);
        using var _ = provider;

        await scheduler.StartAsync(CancellationToken.None);
        await scheduler.StopAsync(CancellationToken.None);
    }

    private static ChannelsScheduler CreateScheduler(
        IBulkOperationRepository repository,
        IBulkOperationProcessor processor,
        ChannelsSchedulerOptions options,
        out ServiceProvider provider)
    {
        var services = new ServiceCollection();
        services.AddSingleton(repository);
        services.AddScoped(_ => processor);
        provider = services.BuildServiceProvider();

        return new ChannelsScheduler(NullLogger<ChannelsScheduler>.Instance, provider, Options.Create(options));
    }

    private static async Task RunOrphanRecoveryAsync(
        InMemoryBulkOperationRepository operations, InMemoryBulkRowRecordRepository rows)
    {
        using var service = new OrphanedStepRecoveryService(
            rows,
            operations,
            Options.Create(new BulkSharpOptions { EnableOrphanedStepRecovery = true }),
            NullLogger<OrphanedStepRecoveryService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!;
    }
}
