namespace BulkSharp.Processing.Processors;

internal sealed class SequentialRowExecutionStrategy(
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
        List<BulkRowRecord> pendingRecordUpdates = [];
        var rowNumber = 0;

        try
        {
            await foreach (var row in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                rowNumber++;

                if (skipRowIndexes?.Contains(rowNumber) == true)
                    continue;

                // Retrieve the validation-phase record and mark it as processing
                var validationRecord = await rowRecordRepository.GetByOperationRowStepAsync(operation.Id, rowNumber, -1, cancellationToken).ConfigureAwait(false);
                if (validationRecord != null)
                {
                    validationRecord.MarkRunning();
                    pendingRecordUpdates.Add(validationRecord);
                }

                try
                {
                    await executeRow(row, metadata, rowNumber, cancellationToken).ConfigureAwait(false);
                    operation.RecordRowResult(true);

                    if (validationRecord != null)
                    {
                        validationRecord.MarkCompleted();
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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

                if (rowNumber % options.Value.FlushBatchSize == 0)
                {
                    if (pendingRecordUpdates.Count > 0)
                    {
                        await rowRecordRepository.UpdateBatchAsync(pendingRecordUpdates, cancellationToken).ConfigureAwait(false);
                        pendingRecordUpdates.Clear();
                    }

                    await rowRecordFlushService.FlushAsync(cancellationToken).ConfigureAwait(false);

                    // A cancel saved by another process can't reach our token: look for it at each flush.
                    await operationRepository.ThrowIfCancelledAsync(operation).ConfigureAwait(false);
                    await operationRepository.UpdateAsync(operation, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Persist what this batch did before the cancel; the token is already cancelled.
            if (pendingRecordUpdates.Count > 0)
                await rowRecordRepository.UpdateBatchAsync(pendingRecordUpdates, CancellationToken.None).ConfigureAwait(false);
            await rowRecordFlushService.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        // Final flush
        if (pendingRecordUpdates.Count > 0)
            await rowRecordRepository.UpdateBatchAsync(pendingRecordUpdates, cancellationToken).ConfigureAwait(false);

        await rowRecordFlushService.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
