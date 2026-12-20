using BulkSharp.Core.Domain.Queries;

namespace BulkSharp.Core.Abstractions.Storage;

public interface IBulkRowRecordRepository
{
    Task CreateBatchAsync(IEnumerable<BulkRowRecord> records, CancellationToken ct = default);
    Task UpdateBatchAsync(IEnumerable<BulkRowRecord> records, CancellationToken ct = default);
    Task CreateAsync(BulkRowRecord record, CancellationToken ct = default);
    Task UpdateAsync(BulkRowRecord record, CancellationToken ct = default);
    Task<BulkRowRecord?> GetBySignalKeyAsync(string signalKey, CancellationToken ct = default);
    Task<BulkRowRecord?> GetByOperationRowStepAsync(Guid operationId, int rowNumber, int stepIndex, CancellationToken ct = default);
    Task<PagedResult<BulkRowRecord>> QueryAsync(BulkRowRecordQuery query, CancellationToken ct = default);
    Task<PagedResult<int>> QueryDistinctRowNumbersAsync(Guid operationId, int page, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// Returns one page of the distinct row numbers that have at least one record matching <paramref name="query"/>,
    /// in ascending order. <see cref="BulkRowRecordQuery.Page"/> and <see cref="BulkRowRecordQuery.PageSize"/> page the
    /// row numbers, and <see cref="PagedResult{T}.TotalCount"/> counts every matching row, not records.
    /// Sorting options on the query are ignored.
    /// </summary>
    /// <remarks>
    /// The default implementation pages through <see cref="QueryAsync"/> and holds the matching row numbers in memory.
    /// Providers backed by a database should override it so the paging runs in the store.
    /// </remarks>
    async Task<PagedResult<int>> QueryDistinctRowNumbersAsync(BulkRowRecordQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var rowNumbers = new SortedSet<int>();
        var scan = CopyForScan(query);
        while (true)
        {
            var result = await QueryAsync(scan, ct).ConfigureAwait(false);
            foreach (var record in result.Items)
                rowNumbers.Add(record.RowNumber);
            if (!result.HasNextPage || result.Items.Count == 0)
                break;
            scan.Page++;
        }

        return new PagedResult<int>
        {
            Items = rowNumbers.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToList(),
            TotalCount = rowNumbers.Count,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    /// <summary>
    /// Counts the rows of an operation by the state of each row's latest execution step: the record with the highest
    /// <see cref="BulkRowRecord.StepIndex"/> of zero or more. Rows that only have a validation record are not counted.
    /// States with no rows are left out of the result.
    /// </summary>
    /// <remarks>
    /// The default implementation pages through <see cref="QueryAsync"/> and keeps one entry per row in memory.
    /// Providers backed by a database should override it with a grouped query.
    /// </remarks>
    async Task<IReadOnlyDictionary<RowRecordState, int>> CountRowsByLatestStepStateAsync(Guid operationId, CancellationToken ct = default)
    {
        var latest = new Dictionary<int, (int StepIndex, RowRecordState State)>();
        var scan = new BulkRowRecordQuery { OperationId = operationId, Page = 1, PageSize = BulkRowRecordQuery.MaxPageSize };
        while (true)
        {
            var result = await QueryAsync(scan, ct).ConfigureAwait(false);
            foreach (var record in result.Items)
            {
                if (record.StepIndex < 0)
                    continue;
                if (!latest.TryGetValue(record.RowNumber, out var current) || record.StepIndex > current.StepIndex)
                    latest[record.RowNumber] = (record.StepIndex, record.State);
            }
            if (!result.HasNextPage || result.Items.Count == 0)
                break;
            scan.Page++;
        }

        return latest.Values
            .GroupBy(v => v.State)
            .ToDictionary(g => g.Key, g => g.Count());
    }

    private static BulkRowRecordQuery CopyForScan(BulkRowRecordQuery query) => new()
    {
        OperationId = query.OperationId,
        RowNumber = query.RowNumber,
        RowNumbers = query.RowNumbers,
        RowId = query.RowId,
        StepIndex = query.StepIndex,
        StepName = query.StepName,
        State = query.State,
        ErrorType = query.ErrorType,
        ErrorsOnly = query.ErrorsOnly,
        FromRowNumber = query.FromRowNumber,
        ToRowNumber = query.ToRowNumber,
        MinRetryAttempt = query.MinRetryAttempt,
        SignalKeyPrefix = query.SignalKeyPrefix,
        Page = 1,
        PageSize = BulkRowRecordQuery.MaxPageSize
    };
}
