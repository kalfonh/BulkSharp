using BulkSharp.Core.Domain.Queries;
using BulkSharp.Data.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace BulkSharp.UnitTests.Storage;

/// <summary>
/// Behaviour runs on the EF in-memory provider; SQL shape is checked by translating the same queries with the
/// SQL Server provider (no server needed for <c>ToQueryString</c>).
/// </summary>
[Trait("Category", "Unit")]
public class EntityFrameworkBulkRowRecordRepositoryTests
{
    private readonly DbContextOptions<BulkSharpDbContext> _options = new DbContextOptionsBuilder<BulkSharpDbContext>()
        .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
        .Options;

    private readonly Guid _operationId = Guid.NewGuid();

    private EntityFrameworkBulkRowRecordRepository CreateRepository() => new(new TestDbContextFactory(_options));

    private static BulkSharpDbContext CreateSqlServerContext() =>
        new(new DbContextOptionsBuilder<BulkSharpDbContext>()
            .UseSqlServer("Server=unused;Database=unused;Trusted_Connection=True")
            .Options);

    [Fact]
    public async Task SignalKeyPrefix_FindsWaitingRecordBeyondFirstThousand()
    {
        var repo = CreateRepository();
        var records = Enumerable.Range(1, 1500).Select(i => WaitingRecord(i, $"{_operationId}:approve:{i}")).ToList();
        await repo.CreateBatchAsync(records);

        var result = await repo.QueryAsync(new BulkRowRecordQuery
        {
            OperationId = _operationId,
            State = RowRecordState.WaitingForCompletion,
            SignalKeyPrefix = $"{_operationId}:approve:1500"
        });

        result.Items.Should().ContainSingle().Which.RowNumber.Should().Be(1500);
    }

    [Fact]
    public async Task SignalKeyPrefix_TreatsLikeWildcardsAsText()
    {
        var repo = CreateRepository();
        await repo.CreateBatchAsync(
        [
            WaitingRecord(1, $"{_operationId}:a_b:1"),
            WaitingRecord(2, $"{_operationId}:axb:2"),
            WaitingRecord(3, $"{_operationId}:100%:3"),
            WaitingRecord(4, $"{_operationId}:1000:4")
        ]);

        var underscore = await repo.QueryAsync(new BulkRowRecordQuery { OperationId = _operationId, SignalKeyPrefix = $"{_operationId}:a_b:" });
        var percent = await repo.QueryAsync(new BulkRowRecordQuery { OperationId = _operationId, SignalKeyPrefix = $"{_operationId}:100%:" });

        underscore.Items.Select(r => r.RowNumber).Should().Equal(1);
        percent.Items.Select(r => r.RowNumber).Should().Equal(3);
    }

    [Fact]
    public async Task QueryDistinctRowNumbers_WithFilter_PagesPastTenThousandMatches()
    {
        var repo = CreateRepository();
        var records = new List<BulkRowRecord>();
        for (var row = 1; row <= 20_000; row++)
        {
            var validation = BulkRowRecord.CreateValidation(_operationId, row);
            validation.MarkCompleted();
            var step = BulkRowRecord.CreateStep(_operationId, row, null, "import", 0);
            step.MarkFailed("boom");
            records.Add(validation);
            records.Add(step);
        }
        await repo.CreateBatchAsync(records);

        var result = await repo.QueryDistinctRowNumbersAsync(new BulkRowRecordQuery
        {
            OperationId = _operationId,
            State = RowRecordState.Failed,
            Page = 100,
            PageSize = 200
        });

        result.TotalCount.Should().Be(20_000);
        result.Items.Should().HaveCount(200);
        result.Items.First().Should().Be(19_801);
        result.Items.Last().Should().Be(20_000);
        result.HasNextPage.Should().BeFalse();
    }

    [Fact]
    public async Task CountRowsByLatestStepState_UsesHighestStepIndexPerRow()
    {
        var repo = CreateRepository();
        var records = new List<BulkRowRecord>();
        // Row 1: step 0 completed, step 1 failed -> Failed
        records.Add(Step(1, 0, RowRecordState.Completed));
        records.Add(Step(1, 1, RowRecordState.Failed));
        // Row 2: step 0 failed, step 1 completed -> Completed
        records.Add(Step(2, 0, RowRecordState.Failed));
        records.Add(Step(2, 1, RowRecordState.Completed));
        // Row 3: timed out
        records.Add(Step(3, 0, RowRecordState.TimedOut));
        // Row 4: validation only -> not counted
        records.Add(BulkRowRecord.CreateValidation(_operationId, 4));
        // Another operation's rows are not counted
        records.Add(new BulkRowRecord { BulkOperationId = Guid.NewGuid(), RowNumber = 1, StepIndex = 0, StepName = "s", State = RowRecordState.Completed });
        await repo.CreateBatchAsync(records);

        var counts = await repo.CountRowsByLatestStepStateAsync(_operationId);

        counts.Should().BeEquivalentTo(new Dictionary<RowRecordState, int>
        {
            [RowRecordState.Failed] = 1,
            [RowRecordState.Completed] = 1,
            [RowRecordState.TimedOut] = 1
        });
    }

    [Fact]
    public void SignalKeyPrefix_TranslatesToEscapedLikeOnSqlServer()
    {
        using var ctx = CreateSqlServerContext();
        var sql = EntityFrameworkBulkRowRecordRepository.ApplyFilters(ctx.BulkRowRecords, new BulkRowRecordQuery
        {
            OperationId = _operationId,
            State = RowRecordState.WaitingForCompletion,
            SignalKeyPrefix = $"{_operationId}:a_b:"
        }).ToQueryString();

        sql.Should().Contain("[b].[SignalKey] LIKE");
        sql.Should().Contain("ESCAPE N'\\'");
        sql.Should().Contain(@"a\_b:%");
    }

    [Fact]
    public void DistinctRowNumbers_TranslatesToPagedSqlOnSqlServer()
    {
        using var ctx = CreateSqlServerContext();
        var sql = EntityFrameworkBulkRowRecordRepository
            .BuildDistinctRowNumbersQuery(ctx.BulkRowRecords, new BulkRowRecordQuery { OperationId = _operationId, State = RowRecordState.Failed })
            .Skip(200)
            .Take(100)
            .ToQueryString();

        sql.Should().Contain("DISTINCT");
        sql.Should().Contain("OFFSET");
        sql.Should().Contain("FETCH NEXT");
    }

    [Fact]
    public void LatestStepStateCounts_TranslatesToGroupedSqlOnSqlServer()
    {
        using var ctx = CreateSqlServerContext();
        var sql = EntityFrameworkBulkRowRecordRepository
            .BuildLatestStepStateCountsQuery(ctx.BulkRowRecords, _operationId)
            .ToQueryString();

        sql.Should().Contain("MAX([");
        sql.Should().Contain("COUNT(*)");
        sql.Should().Contain("GROUP BY");
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a_b", @"a\_b")]
    [InlineData("100%", @"100\%")]
    [InlineData("[x]", @"\[x]")]
    [InlineData(@"c:\d", @"c:\\d")]
    public void EscapeLikePattern_EscapesWildcards(string input, string expected) =>
        EntityFrameworkBulkRowRecordRepository.EscapeLikePattern(input).Should().Be(expected);

    private BulkRowRecord WaitingRecord(int rowNumber, string signalKey)
    {
        var record = BulkRowRecord.CreateStep(_operationId, rowNumber, null, "approve", 0);
        record.SignalKey = signalKey;
        record.MarkWaitingForCompletion();
        return record;
    }

    private BulkRowRecord Step(int rowNumber, int stepIndex, RowRecordState state) => new()
    {
        BulkOperationId = _operationId,
        RowNumber = rowNumber,
        StepIndex = stepIndex,
        StepName = $"step{stepIndex}",
        State = state
    };

    private sealed class TestDbContextFactory(
        DbContextOptions<BulkSharpDbContext> options) : IDbContextFactory<BulkSharpDbContext>
    {
        public BulkSharpDbContext CreateDbContext() => new(options);
        public Task<BulkSharpDbContext> CreateDbContextAsync(CancellationToken ct = default) =>
            Task.FromResult(new BulkSharpDbContext(options));
    }
}
