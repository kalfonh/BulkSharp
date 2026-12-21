using BulkSharp.Core.Domain.Queries;

namespace BulkSharp.Core.Abstractions.Storage;

/// <summary>
/// Persistence for bulk operation records.
/// </summary>
public interface IBulkOperationRepository
{
    Task<BulkOperation> CreateAsync(BulkOperation bulkOperation, CancellationToken cancellationToken = default);
    Task<BulkOperation?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the operation. If another writer saved it first, row counters are merged (largest value wins) and the
    /// caller's status is applied on top of the stored one only when <see cref="BulkOperation.CanTransition"/> allows it;
    /// otherwise implementations throw <see cref="Exceptions.BulkOperationConflictException"/> and leave the stored state alone.
    /// </summary>
    Task<BulkOperation> UpdateAsync(BulkOperation bulkOperation, CancellationToken cancellationToken = default);

    Task<PagedResult<BulkOperation>> QueryAsync(BulkOperationQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically moves the operation from <paramref name="expectedStatus"/> to <paramref name="newStatus"/> and sets
    /// <see cref="BulkOperation.StartedAt"/> if it is not set yet. Returns <c>true</c> only for the one caller that made
    /// the change; every other caller gets <c>false</c> and must not process the operation.
    /// </summary>
    /// <remarks>
    /// The default implementation reads and then writes, so it is <b>not</b> atomic across processes. Repositories used
    /// by more than one instance must override it with a conditional update
    /// (<c>UPDATE ... WHERE Id = @id AND Status = @expected</c>) or an equivalent compare-and-set.
    /// </remarks>
    /// <exception cref="ArgumentException">The state machine does not allow the transition.</exception>
    async Task<bool> TryClaimAsync(Guid id, BulkOperationStatus expectedStatus, BulkOperationStatus newStatus, CancellationToken cancellationToken = default)
    {
        if (!BulkOperation.CanTransition(expectedStatus, newStatus))
            throw new ArgumentException($"Cannot claim an operation by moving it from {expectedStatus} to {newStatus}", nameof(newStatus));

        var operation = await GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        if (operation is null || operation.Status != expectedStatus)
            return false;

        operation.Status = newStatus;
        operation.StartedAt ??= DateTime.UtcNow;
        await UpdateAsync(operation, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
