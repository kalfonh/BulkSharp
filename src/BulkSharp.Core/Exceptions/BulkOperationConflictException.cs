namespace BulkSharp.Core.Exceptions;

/// <summary>
/// Thrown by <see cref="IBulkOperationRepository.UpdateAsync"/> when another writer changed the operation's
/// status first and the caller's status is not a legal transition from the stored one, for example a worker
/// saving <see cref="BulkOperationStatus.Running"/> after another process cancelled the operation.
/// The stored state is left as the other writer saved it.
/// </summary>
public sealed class BulkOperationConflictException : BulkProcessingException
{
    public BulkOperationConflictException(Guid operationId, BulkOperationStatus attemptedStatus, BulkOperationStatus currentStatus)
        : base($"Operation {operationId} cannot be saved as {attemptedStatus}: another writer already moved it to {currentStatus}")
    {
        OperationId = operationId;
        AttemptedStatus = attemptedStatus;
        CurrentStatus = currentStatus;
    }

    /// <summary>The operation that could not be saved.</summary>
    public Guid OperationId { get; }

    /// <summary>The status the caller tried to save.</summary>
    public BulkOperationStatus AttemptedStatus { get; }

    /// <summary>The status another writer saved first.</summary>
    public BulkOperationStatus CurrentStatus { get; }
}
