namespace BulkSharp.Processing.Processors;

/// <summary>
/// Lets a worker notice a cancel saved by another process (an API instance, another worker), which cannot reach
/// this process's cancellation token. Workers call it at each flush, which already makes a database round-trip.
/// </summary>
internal static class OperationCancellationCheck
{
    /// <summary>
    /// Returns true if the operation has been cancelled, re-reading the stored status. Best-effort: a failed read
    /// returns false so the flush that follows reports the real problem.
    /// </summary>
    public static async Task<bool> IsCancelledAsync(this IBulkOperationRepository repository, BulkOperation operation)
    {
        if (operation.Status == BulkOperationStatus.Cancelled)
            return true;

        try
        {
            var stored = await repository.GetByIdAsync(operation.Id, CancellationToken.None).ConfigureAwait(false);
            return stored?.Status == BulkOperationStatus.Cancelled;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Throws <see cref="OperationCanceledException"/> if the operation has been cancelled.</summary>
    public static async Task ThrowIfCancelledAsync(this IBulkOperationRepository repository, BulkOperation operation)
    {
        if (await repository.IsCancelledAsync(operation).ConfigureAwait(false))
            throw new OperationCanceledException($"Operation {operation.Id} was cancelled");
    }
}
