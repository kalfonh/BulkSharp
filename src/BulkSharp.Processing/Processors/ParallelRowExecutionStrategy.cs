namespace BulkSharp.Processing.Processors;

internal sealed class ParallelRowExecutionStrategy(
    IRowRecordFlushService rowRecordFlushService,
    IBulkRowRecordRepository rowRecordRepository,
    IBulkOperationRepository operationRepository,
    IOptions<BulkSharpOptions> options) : IRowExecutionStrategy
{
    public async Task ExecuteAsync<TMetadata, TRow>(
        BulkOperation operation,
        TMetadata metadata,
        IBulkOperationBase<TMetadata, TRow> operationInstance,
        IAsyncEnumerable<TRow> rows,
        Func<TRow, TMetadata, int, CancellationToken, Task> executeRow,
        HashSet<int>? skipRowIndexes,
        CancellationToken cancellationToken)
        where TMetadata : IBulkMetadata, new()
        where TRow : class, IBulkRow, new()
    {
        var maxConcurrency = options.Value.MaxRowConcurrency;
        var channel = Channel.CreateBounded<(TRow Row, int RowNumber)>(
            new BoundedChannelOptions(maxConcurrency * 2)
            {
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait
            });

        var pendingRecordUpdates = new ConcurrentBag<BulkRowRecord>();

        // Rows run on their own token so a cancel saved by another process (seen at a flush) can stop them.
        using var rowsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var rowsToken = rowsCts.Token;

        var totalRowCount = 0;
        async Task ProduceAsync()
        {
            var rowNumber = 0;
            try
            {
                await foreach (var row in rows.WithCancellation(rowsToken).ConfigureAwait(false))
                {
                    rowNumber++;

                    if (skipRowIndexes?.Contains(rowNumber) == true)
                        continue;

                    await channel.Writer.WriteAsync((row, rowNumber), rowsToken).ConfigureAwait(false);
                }
            }
            finally
            {
                Volatile.Write(ref totalRowCount, rowNumber);
                channel.Writer.Complete();
            }
        }

        async Task ConsumeAsync()
        {
            await foreach (var (row, rowNumber) in channel.Reader.ReadAllAsync(rowsToken).ConfigureAwait(false))
            {
                // Retrieve the validation-phase record and mark it as processing
                var validationRecord = await rowRecordRepository.GetByOperationRowStepAsync(operation.Id, rowNumber, -1, rowsToken).ConfigureAwait(false);
                if (validationRecord != null)
                {
                    validationRecord.MarkRunning();
                    pendingRecordUpdates.Add(validationRecord);
                }

                try
                {
                    await executeRow(row, metadata, rowNumber, rowsToken).ConfigureAwait(false);
                    operation.RecordRowResult(true);

                    if (validationRecord != null)
                    {
                        validationRecord.MarkCompleted();
                    }
                }
                catch (OperationCanceledException) when (rowsToken.IsCancellationRequested)
                {
                    // Interrupted by a cancel: the row was not processed, it did not fail.
                    validationRecord?.MarkPending();
                    throw;
                }
                catch (Exception ex)
                {
                    operation.RecordRowResult(false);

                    if (validationRecord != null)
                    {
                        validationRecord.MarkFailed(ex.Message, BulkErrorType.Processing);
                    }
                }
                finally
                {
                    // Queue the record again with its final state: a periodic flush may already have
                    // written it while Running, and nothing else would write it after that.
                    if (validationRecord != null)
                        pendingRecordUpdates.Add(validationRecord);
                }
            }
        }

        var producerTask = ProduceAsync();
        var consumerTasks = Enumerable.Range(0, maxConcurrency).Select(_ => ConsumeAsync()).ToArray();

        using var flushCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        async Task FlushPeriodicallyAsync()
        {
            while (!flushCts.Token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), flushCts.Token).ConfigureAwait(false);
                    await DrainAndFlushAsync(pendingRecordUpdates, CancellationToken.None).ConfigureAwait(false);
                    await rowRecordFlushService.FlushAsync(CancellationToken.None).ConfigureAwait(false);

                    // A cancel saved by another process can't reach our token: look for it at each flush.
                    if (await operationRepository.IsCancelledAsync(operation).ConfigureAwait(false))
                    {
                        await rowsCts.CancelAsync().ConfigureAwait(false);
                        break;
                    }
                }
                catch (OperationCanceledException) { break; }
            }
        }

        var flusherTask = FlushPeriodicallyAsync();

        try
        {
            // Wait for every task, so no row is still running when the final flush below drains the records.
            await Task.WhenAll(consumerTasks.Prepend(producerTask)).ConfigureAwait(false);
        }
        finally
        {
            await flushCts.CancelAsync().ConfigureAwait(false);
            try { await flusherTask.ConfigureAwait(false); } catch (OperationCanceledException) { }

            // Persist every row that finished or was interrupted, including after a cancel.
            await DrainAndFlushAsync(pendingRecordUpdates, CancellationToken.None).ConfigureAwait(false);
            await rowRecordFlushService.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }

        // A cancel seen after the last row still wins over completing the operation.
        rowsToken.ThrowIfCancellationRequested();
    }

    private async Task DrainAndFlushAsync(
        ConcurrentBag<BulkRowRecord> pendingRecordUpdates,
        CancellationToken cancellationToken)
    {
        List<BulkRowRecord> recordItems = [];
        while (pendingRecordUpdates.TryTake(out var item))
            recordItems.Add(item);

        if (recordItems.Count > 0)
            await rowRecordRepository.UpdateBatchAsync(recordItems, cancellationToken).ConfigureAwait(false);
    }
}
