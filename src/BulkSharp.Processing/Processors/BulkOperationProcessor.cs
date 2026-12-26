using BulkSharp.Core.Abstractions.Events;
using BulkSharp.Core.Domain.Events;
using BulkSharp.Processing.Logging;

namespace BulkSharp.Processing.Processors;

// IServiceProvider is required for runtime generic dispatch — the processor resolves
// ITypedBulkOperationProcessor<T, TMetadata, TRow> with types known only at runtime.
// This is NOT a service locator anti-pattern; it's a typed factory dispatch.
internal sealed class BulkOperationProcessor(
    IBulkOperationRepository operationRepository,
    IBulkOperationDiscovery operationDiscovery,
    IBulkOperationEventDispatcher eventDispatcher,
    ILogger<BulkOperationProcessor> logger,
    IServiceProvider serviceProvider) : IBulkOperationProcessor
{
    private static readonly ActivitySource ActivitySource = new(BulkSharpDiagnostics.ActivitySourceName);

    private static readonly MethodInfo ProcessMethodTemplate = typeof(BulkOperationProcessor)
        .GetMethod(nameof(ProcessOperationInternalAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly ConcurrentDictionary<(Type, Type, Type), MethodInfo> MethodCache = new();

    public async Task ProcessOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        using var activity = ActivitySource.StartActivity("ProcessOperation");
        activity?.SetTag("operation.id", operationId);

        var operation = await operationRepository.GetByIdAsync(operationId, cancellationToken).ConfigureAwait(false);
        if (operation == null)
        {
            logger.OperationNotFound(operationId);
            return;
        }

        // Decide from one read of the status. A store may hand every worker the same live instance (the in-memory
        // store does), so another worker's claim can change Status between two reads. Reading it once per check let
        // a worker see Pending at the "already running?" guard, then Validating at the "is it Pending?" check, skip
        // the claim and process the operation a second time.
        var status = operation.Status;

        // Guard against re-processing already completed/failed/cancelled operations
        if (status is BulkOperationStatus.Completed or BulkOperationStatus.CompletedWithErrors or BulkOperationStatus.Failed or BulkOperationStatus.Cancelled)
        {
            logger.OperationInTerminalState(operationId, status);
            return;
        }

        // Guard against double-processing on re-queue
        if (status is BulkOperationStatus.Running or BulkOperationStatus.Validating)
        {
            logger.OperationAlreadyRunning(operationId);
            return;
        }

        var claimedFromPending = false;
        if (status == BulkOperationStatus.Pending)
        {
            // Claim atomically: when several instances pick up the same Pending operation, exactly one wins.
            if (!await operationRepository.TryClaimAsync(operationId, BulkOperationStatus.Pending, BulkOperationStatus.Validating, cancellationToken).ConfigureAwait(false))
            {
                logger.OperationClaimedElsewhere(operationId);
                return;
            }

            claimedFromPending = true;

            // Re-read so this instance works on the claimed row (status, StartedAt and concurrency token).
            var claimed = await operationRepository.GetByIdAsync(operationId, CancellationToken.None).ConfigureAwait(false);
            if (claimed == null)
            {
                logger.OperationNotFound(operationId);
                return;
            }

            operation = claimed;
        }
        else if (status == BulkOperationStatus.Retrying)
        {
            // Claim retries the same way: when one retry reaches several workers (a re-queue, or several instances),
            // exactly one moves it to Running and runs it. The typed processor reads Running as a claimed retry.
            if (!await operationRepository.TryClaimAsync(operationId, BulkOperationStatus.Retrying, BulkOperationStatus.Running, cancellationToken).ConfigureAwait(false))
            {
                logger.OperationClaimedElsewhere(operationId);
                return;
            }

            var claimed = await operationRepository.GetByIdAsync(operationId, CancellationToken.None).ConfigureAwait(false);
            if (claimed == null)
            {
                logger.OperationNotFound(operationId);
                return;
            }

            operation = claimed;
        }

        BulkOperationConflictException? conflict = null;
        try
        {
            var opInfo = operationDiscovery.GetOperation(operation.OperationName);
            if (opInfo == null)
            {
                throw new BulkProcessingException($"Operation '{operation.OperationName}' not found");
            }

            using var scope = logger.BeginScope(new Dictionary<string, object>
            {
                ["OperationId"] = operationId,
                ["OperationName"] = operation.OperationName
            });

            if (claimedFromPending)
            {
                try
                {
                    await eventDispatcher.DispatchAsync(new BulkOperationStatusChangedEvent
                    {
                        OperationId = operation.Id,
                        OperationName = operation.OperationName,
                        Status = BulkOperationStatus.Validating,
                        PreviousStatus = BulkOperationStatus.Pending
                    }, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.EventDispatchFailed(ex, operation.Id, nameof(BulkOperationStatusChangedEvent));
                }
            }

            // Retrying skips validation inside the typed processor.
            await ProcessOperationWithOperation(operation, opInfo, cancellationToken).ConfigureAwait(false);

            operation.MarkCompleted();
        }
        catch (BulkOperationConflictException ex) when (ex.OperationId == operationId)
        {
            // Another writer (a cancel from another process, a recovery sweep) moved the operation first.
            // Its status stands; stop here instead of carrying on against a state we no longer own.
            if (ex.CurrentStatus == BulkOperationStatus.Cancelled)
                logger.OperationCancelled(operationId);
            else
                logger.OperationStatusChangedExternally(operationId, ex.CurrentStatus);
            conflict = ex;
        }
        catch (OperationCanceledException)
        {
            logger.OperationCancelled(operationId);
            // The in-memory store shares the instance, so a cancel from the service may already show here.
            if (operation.Status != BulkOperationStatus.Cancelled)
                operation.MarkCancelled();
        }
        catch (Exception ex)
        {
            logger.OperationProcessingError(ex, operationId);
            operation.MarkFailed(ex.Message);
        }
        finally
        {
            // Use CancellationToken.None — terminal state must persist even if the original token is cancelled.
            // Wrap in try/catch — if concurrency retries exhaust under heavy load, the operation
            // status will be stale in DB but the processor must not crash.
            try
            {
                if (conflict != null)
                    operation = await PersistCountersOnlyAsync(operation).ConfigureAwait(false);
                else
                    await operationRepository.UpdateAsync(operation, CancellationToken.None).ConfigureAwait(false);
            }
            catch (BulkOperationConflictException ex) when (ex.OperationId == operationId)
            {
                // Our terminal status lost to another writer's (e.g. Completed vs. Cancelled): keep theirs.
                logger.OperationStatusChangedExternally(operationId, ex.CurrentStatus);
                operation = await PersistCountersOnlyAsync(operation).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.FinalStatePersistFailed(ex, operationId);
            }

            // Dispatch terminal event — failures here must never prevent state persistence above
            try
            {
                var terminalEvent = operation.ToTerminalEvent();
                if (terminalEvent != null)
                    await eventDispatcher.DispatchAsync(terminalEvent, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.EventDispatchFailed(ex, operationId, "TerminalEvent");
            }
        }
    }

    /// <summary>
    /// Saves the row counters this instance accumulated without touching the status another writer set.
    /// Returns the stored operation, so the terminal event reflects what was actually persisted.
    /// </summary>
    private async Task<BulkOperation> PersistCountersOnlyAsync(BulkOperation local)
    {
        try
        {
            var stored = await operationRepository.GetByIdAsync(local.Id, CancellationToken.None).ConfigureAwait(false);
            if (stored == null)
                return local;

            if (ReferenceEquals(stored, local))
                return stored;

            stored.TotalRows = Math.Max(stored.TotalRows, local.TotalRows);
            stored.ProcessedRows = Math.Max(stored.ProcessedRows, local.ProcessedRows);
            stored.SuccessfulRows = Math.Max(stored.SuccessfulRows, local.SuccessfulRows);
            stored.FailedRows = Math.Max(stored.FailedRows, local.FailedRows);
            return await operationRepository.UpdateAsync(stored, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.FinalStatePersistFailed(ex, local.Id);
            return local;
        }
    }

    private async Task ProcessOperationWithOperation(BulkOperation operation, BulkOperationInfo opInfo, CancellationToken cancellationToken)
    {
        var operationInstance = serviceProvider.GetService(opInfo.OperationType);
        if (operationInstance == null)
        {
            throw new BulkProcessingException($"Could not resolve operation of type {opInfo.OperationType.Name}");
        }

        await DispatchToTypedProcessor(operation, operationInstance, opInfo, cancellationToken).ConfigureAwait(false);
    }

    private async Task DispatchToTypedProcessor(
        BulkOperation operation,
        object operationInstance,
        BulkOperationInfo opInfo,
        CancellationToken cancellationToken)
    {
        var operationType = opInfo.OperationType;
        var processMethod = MethodCache.GetOrAdd(
            (operationType, opInfo.MetadataType, opInfo.RowType),
            _ => ProcessMethodTemplate.MakeGenericMethod(operationType, opInfo.MetadataType, opInfo.RowType));

        var metadata = JsonSerializer.Deserialize(operation.MetadataJson, opInfo.MetadataType, BulkSharpJsonDefaults.Options);
        if (metadata == null)
            throw new BulkProcessingException("Failed to deserialize operation metadata");

        await ((Task)processMethod.Invoke(this, [operation, operationInstance, metadata, cancellationToken])!).ConfigureAwait(false);
    }

    private async Task ProcessOperationInternalAsync<T, TMetadata, TRow>(
        BulkOperation operation,
        T operationInstance,
        TMetadata metadata,
        CancellationToken cancellationToken)
        where T : IBulkOperationBase<TMetadata, TRow>
        where TMetadata : IBulkMetadata, new()
        where TRow : class, IBulkRow, new()
    {
        var processor = serviceProvider.GetRequiredService<ITypedBulkOperationProcessor<T, TMetadata, TRow>>();
        await processor.ProcessOperationAsync(operation, operationInstance, metadata, cancellationToken).ConfigureAwait(false);
    }
}
