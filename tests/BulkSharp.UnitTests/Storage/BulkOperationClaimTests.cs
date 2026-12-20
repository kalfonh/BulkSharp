using BulkSharp.Core.Abstractions.Storage;
using BulkSharp.Core.Domain.Operations;
using BulkSharp.Core.Domain.Queries;
using BulkSharp.Core.Exceptions;
using BulkSharp.Data.EntityFramework;
using BulkSharp.Processing.Storage.InMemory;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BulkSharp.UnitTests.Storage;

/// <summary>
/// TryClaimAsync and the status rules UpdateAsync applies when another writer saved first (R-008, ADR 0002).
/// The EF repository is exercised on the EF InMemory provider here; its conditional UPDATE path needs a
/// relational database and is covered by the SQL Server suite.
/// </summary>
[Trait("Category", "Unit")]
public class BulkOperationClaimTests
{
    private static BulkOperation NewOperation(BulkOperationStatus status = BulkOperationStatus.Pending) => new()
    {
        OperationName = "test",
        FileName = "test.csv",
        CreatedBy = "test",
        Status = status
    };

    // ── In-memory repository ───────────────────────────────────────────

    [Fact]
    public async Task InMemory_TryClaim_OnlyOneOfManyConcurrentCallersWins()
    {
        var repository = new InMemoryBulkOperationRepository();
        var operation = await repository.CreateAsync(NewOperation());

        // Release all callers at once without blocking thread-pool threads.
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var claims = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            await start.Task;
            return await repository.TryClaimAsync(operation.Id, BulkOperationStatus.Pending, BulkOperationStatus.Validating);
        })).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(claims);

        results.Count(won => won).Should().Be(1);
        var stored = await repository.GetByIdAsync(operation.Id);
        stored!.Status.Should().Be(BulkOperationStatus.Validating);
        stored.StartedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task InMemory_TryClaim_ReturnsFalseWhenStatusDiffersOrOperationIsMissing()
    {
        var repository = new InMemoryBulkOperationRepository();
        var running = await repository.CreateAsync(NewOperation(BulkOperationStatus.Running));

        (await repository.TryClaimAsync(running.Id, BulkOperationStatus.Pending, BulkOperationStatus.Validating)).Should().BeFalse();
        (await repository.TryClaimAsync(Guid.NewGuid(), BulkOperationStatus.Pending, BulkOperationStatus.Validating)).Should().BeFalse();
        (await repository.GetByIdAsync(running.Id))!.Status.Should().Be(BulkOperationStatus.Running);
    }

    [Fact]
    public async Task InMemory_TryClaim_RejectsTransitionsTheStateMachineDoesNotAllow()
    {
        var repository = new InMemoryBulkOperationRepository();
        var operation = await repository.CreateAsync(NewOperation());

        var act = () => repository.TryClaimAsync(operation.Id, BulkOperationStatus.Pending, BulkOperationStatus.Completed);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    // ── Default interface implementation (custom repositories) ─────────

    [Fact]
    public async Task DefaultImplementation_ClaimsOnlyFromTheExpectedStatus()
    {
        IBulkOperationRepository repository = new MinimalRepository();
        var operation = await repository.CreateAsync(NewOperation());

        (await repository.TryClaimAsync(operation.Id, BulkOperationStatus.Pending, BulkOperationStatus.Validating)).Should().BeTrue();
        (await repository.TryClaimAsync(operation.Id, BulkOperationStatus.Pending, BulkOperationStatus.Validating)).Should().BeFalse();

        var stored = await repository.GetByIdAsync(operation.Id);
        stored!.Status.Should().Be(BulkOperationStatus.Validating);
        stored.StartedAt.Should().NotBeNull();
    }

    // ── EF repository ──────────────────────────────────────────────────

    [Fact]
    public async Task EntityFramework_TryClaim_MovesStatusOnceAndSetsStartedAt()
    {
        var factory = new TestDbContextFactory();
        var repository = new EntityFrameworkBulkOperationRepository(factory);
        var operation = await repository.CreateAsync(NewOperation());

        (await repository.TryClaimAsync(operation.Id, BulkOperationStatus.Pending, BulkOperationStatus.Validating)).Should().BeTrue();
        (await repository.TryClaimAsync(operation.Id, BulkOperationStatus.Pending, BulkOperationStatus.Validating)).Should().BeFalse();

        var stored = await repository.GetByIdAsync(operation.Id);
        stored!.Status.Should().Be(BulkOperationStatus.Validating);
        stored.StartedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task EntityFramework_TryClaim_KeepsAnExistingStartedAt()
    {
        var factory = new TestDbContextFactory();
        var repository = new EntityFrameworkBulkOperationRepository(factory);
        var startedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var operation = NewOperation(BulkOperationStatus.Retrying);
        operation.StartedAt = startedAt;
        await repository.CreateAsync(operation);

        (await repository.TryClaimAsync(operation.Id, BulkOperationStatus.Retrying, BulkOperationStatus.Running)).Should().BeTrue();

        (await repository.GetByIdAsync(operation.Id))!.StartedAt.Should().Be(startedAt);
    }

    [Fact]
    public async Task EntityFramework_TryClaim_RejectsTransitionsTheStateMachineDoesNotAllow()
    {
        var repository = new EntityFrameworkBulkOperationRepository(new TestDbContextFactory());

        var act = () => repository.TryClaimAsync(Guid.NewGuid(), BulkOperationStatus.Running, BulkOperationStatus.Validating);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    // ── Conflict merge rules used by EF UpdateAsync ────────────────────

    [Fact]
    public void Merge_SameStatus_TakesLargestCountersAndStoredFields()
    {
        var pending = NewOperation(BulkOperationStatus.Running);
        pending.ProcessedRows = 50;
        pending.SuccessfulRows = 45;
        pending.FailedRows = 1;
        var fresh = NewOperation(BulkOperationStatus.Running);
        fresh.Id = pending.Id;
        fresh.ProcessedRows = 60;
        fresh.SuccessfulRows = 40;
        fresh.FailedRows = 5;
        fresh.StartedAt = DateTime.UtcNow.AddMinutes(-1);
        fresh.RowVersion = [1, 2, 3];

        EntityFrameworkBulkOperationRepository.MergeConcurrentWrite(pending, fresh);

        pending.Status.Should().Be(BulkOperationStatus.Running);
        pending.ProcessedRows.Should().Be(60);
        pending.SuccessfulRows.Should().Be(45);
        pending.FailedRows.Should().Be(5);
        pending.StartedAt.Should().Be(fresh.StartedAt);
        pending.RowVersion.Should().Equal(fresh.RowVersion);
    }

    [Fact]
    public void Merge_LegalTransition_KeepsTheCallersStatus()
    {
        // A cancel from the API races a worker's counter flush: the cancel still applies.
        var pending = NewOperation(BulkOperationStatus.Running);
        pending.MarkCancelled();
        var fresh = NewOperation(BulkOperationStatus.Running);
        fresh.Id = pending.Id;
        fresh.ProcessedRows = 30;

        EntityFrameworkBulkOperationRepository.MergeConcurrentWrite(pending, fresh);

        pending.Status.Should().Be(BulkOperationStatus.Cancelled);
        pending.CompletedAt.Should().NotBeNull();
        pending.ProcessedRows.Should().Be(30);
    }

    [Theory]
    [InlineData(BulkOperationStatus.Running, BulkOperationStatus.Cancelled)]   // worker flush after a cancel
    [InlineData(BulkOperationStatus.Completed, BulkOperationStatus.Cancelled)] // worker finishes after a cancel
    [InlineData(BulkOperationStatus.Validating, BulkOperationStatus.Running)]  // a late claimer after the winner moved on
    [InlineData(BulkOperationStatus.Failed, BulkOperationStatus.Completed)]    // recovery sweep after the run finished
    public void Merge_IllegalTransition_ThrowsAndLeavesTheStoredStatus(BulkOperationStatus attempted, BulkOperationStatus stored)
    {
        var pending = NewOperation(attempted);
        var fresh = NewOperation(stored);
        fresh.Id = pending.Id;

        var act = () => EntityFrameworkBulkOperationRepository.MergeConcurrentWrite(pending, fresh);

        act.Should().Throw<BulkOperationConflictException>()
            .Which.Should().Match<BulkOperationConflictException>(e =>
                e.OperationId == pending.Id && e.AttemptedStatus == attempted && e.CurrentStatus == stored);
    }

    private sealed class TestDbContextFactory : IDbContextFactory<BulkSharpDbContext>
    {
        private readonly DbContextOptions<BulkSharpDbContext> _options = new DbContextOptionsBuilder<BulkSharpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        public BulkSharpDbContext CreateDbContext() => new(_options);
    }

    /// <summary>A custom repository that only implements the required members.</summary>
    private sealed class MinimalRepository : IBulkOperationRepository
    {
        private readonly Dictionary<Guid, BulkOperation> _store = [];

        public Task<BulkOperation> CreateAsync(BulkOperation bulkOperation, CancellationToken cancellationToken = default)
        {
            _store[bulkOperation.Id] = bulkOperation;
            return Task.FromResult(bulkOperation);
        }

        public Task<BulkOperation?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_store.TryGetValue(id, out var op) ? op : null);

        public Task<BulkOperation> UpdateAsync(BulkOperation bulkOperation, CancellationToken cancellationToken = default)
        {
            _store[bulkOperation.Id] = bulkOperation;
            return Task.FromResult(bulkOperation);
        }

        public Task<PagedResult<BulkOperation>> QueryAsync(BulkOperationQuery query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
