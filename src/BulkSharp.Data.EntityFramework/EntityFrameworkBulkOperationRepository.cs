using BulkSharp.Core.Domain.Queries;

namespace BulkSharp.Data.EntityFramework;

internal sealed class EntityFrameworkBulkOperationRepository(
    IDbContextFactory<BulkSharpDbContext> contextFactory) : IBulkOperationRepository
{
    public Task<BulkOperation> CreateAsync(BulkOperation bulkOperation, CancellationToken cancellationToken = default) =>
        DbContextHelper.QueryAsync(contextFactory, async ctx =>
        {
            ctx.BulkOperations.Add(bulkOperation);
            await ctx.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return bulkOperation;
        }, cancellationToken);

    public Task<BulkOperation?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        DbContextHelper.QueryAsync(contextFactory, async ctx =>
            await ctx.BulkOperations.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken).ConfigureAwait(false),
        cancellationToken);

    public async Task<BulkOperation> UpdateAsync(BulkOperation bulkOperation, CancellationToken cancellationToken = default)
    {
        const int maxRetries = 5;

        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                context.BulkOperations.Update(bulkOperation);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return bulkOperation;
            }
            catch (DbUpdateConcurrencyException)
            {
                if (attempt >= maxRetries - 1)
                    throw;

                using var reloadContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                var fresh = await reloadContext.BulkOperations
                    .AsNoTracking()
                    .FirstAsync(b => b.Id == bulkOperation.Id, cancellationToken).ConfigureAwait(false);

                MergeConcurrentWrite(bulkOperation, fresh);
            }
        }

        throw new InvalidOperationException("UpdateAsync failed after all retry attempts.");
    }

    public async Task<bool> TryClaimAsync(
        Guid id,
        BulkOperationStatus expectedStatus,
        BulkOperationStatus newStatus,
        CancellationToken cancellationToken = default)
    {
        if (!BulkOperation.CanTransition(expectedStatus, newStatus))
            throw new ArgumentException($"Cannot claim an operation by moving it from {expectedStatus} to {newStatus}", nameof(newStatus));

        using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTime.UtcNow;

        if (context.Database.IsRelational())
        {
            // One conditional UPDATE: only the caller whose statement changes the row owns the operation.
            // SQL Server bumps RowVersion, so writers holding the old version get a concurrency conflict.
            var changed = await context.BulkOperations
                .Where(b => b.Id == id && b.Status == expectedStatus)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(b => b.Status, newStatus)
                    .SetProperty(b => b.StartedAt, b => b.StartedAt ?? now), cancellationToken)
                .ConfigureAwait(false);

            return changed == 1;
        }

        // Non-relational providers (EF InMemory, used in tests) don't support ExecuteUpdate:
        // fall back to a tracked compare-and-set guarded by the concurrency token.
        var operation = await context.BulkOperations
            .FirstOrDefaultAsync(b => b.Id == id, cancellationToken).ConfigureAwait(false);
        if (operation is null || operation.Status != expectedStatus)
            return false;

        operation.Status = newStatus;
        operation.StartedAt ??= now;

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    /// <summary>
    /// Prepares <paramref name="pending"/> for another save attempt after <paramref name="fresh"/> was written by
    /// someone else. Counters only grow, so the larger value wins. A status change is kept only if the state machine
    /// allows it from the stored status; otherwise the other writer's status stands and the caller is told.
    /// </summary>
    /// <exception cref="Core.Exceptions.BulkOperationConflictException">The caller's status cannot follow the stored one.</exception>
    internal static void MergeConcurrentWrite(BulkOperation pending, BulkOperation fresh)
    {
        var statusChanged = pending.Status != fresh.Status;
        if (statusChanged && !BulkOperation.CanTransition(fresh.Status, pending.Status))
            throw new Core.Exceptions.BulkOperationConflictException(pending.Id, pending.Status, fresh.Status);

        // Row counters are monotonically increasing — take max to avoid data loss.
        pending.TotalRows = Math.Max(pending.TotalRows, fresh.TotalRows);
        pending.ProcessedRows = Math.Max(pending.ProcessedRows, fresh.ProcessedRows);
        pending.SuccessfulRows = Math.Max(pending.SuccessfulRows, fresh.SuccessfulRows);
        pending.FailedRows = Math.Max(pending.FailedRows, fresh.FailedRows);

        if (statusChanged)
        {
            // The caller is making a legal transition from the stored status: apply it on top of the stored row.
            pending.StartedAt ??= fresh.StartedAt;
        }
        else
        {
            // Same status on both sides: the caller is not transitioning, so keep what the other writer stored.
            pending.ErrorMessage = fresh.ErrorMessage;
            pending.StartedAt = fresh.StartedAt;
            pending.CompletedAt = fresh.CompletedAt;
        }

        pending.FileId = fresh.FileId;
        pending.FileSize = fresh.FileSize;

        // RowVersion must match DB for the next attempt.
        pending.RowVersion = fresh.RowVersion;
    }

    public Task<PagedResult<BulkOperation>> QueryAsync(BulkOperationQuery query, CancellationToken cancellationToken = default) =>
        DbContextHelper.QueryAsync(contextFactory, async ctx =>
        {
            var dbSet = ctx.BulkOperations.AsNoTracking().AsQueryable();

            if (!string.IsNullOrEmpty(query.OperationName))
            {
                var pattern = $"%{EscapeLikePattern(query.OperationName)}%";
                dbSet = dbSet.Where(b => EF.Functions.Like(b.OperationName, pattern));
            }

            if (!string.IsNullOrEmpty(query.CreatedBy))
            {
                var pattern = $"%{EscapeLikePattern(query.CreatedBy)}%";
                dbSet = dbSet.Where(b => EF.Functions.Like(b.CreatedBy, pattern));
            }

            if (query.Status.HasValue)
                dbSet = dbSet.Where(b => b.Status == query.Status.Value);

            if (query.FromDate.HasValue)
                dbSet = dbSet.Where(b => b.CreatedAt >= query.FromDate.Value);

            if (query.ToDate.HasValue)
                dbSet = dbSet.Where(b => b.CreatedAt <= query.ToDate.Value);

            var totalCount = await dbSet.CountAsync(cancellationToken).ConfigureAwait(false);

            IQueryable<BulkOperation> sorted = (query.SortBy?.ToLowerInvariant()) switch
            {
                "operationname" => query.SortDescending
                    ? dbSet.OrderByDescending(b => b.OperationName)
                    : dbSet.OrderBy(b => b.OperationName),
                "status" => query.SortDescending
                    ? dbSet.OrderByDescending(b => b.Status)
                    : dbSet.OrderBy(b => b.Status),
                "totalrows" => query.SortDescending
                    ? dbSet.OrderByDescending(b => b.TotalRows)
                    : dbSet.OrderBy(b => b.TotalRows),
                "processedrows" => query.SortDescending
                    ? dbSet.OrderByDescending(b => b.ProcessedRows)
                    : dbSet.OrderBy(b => b.ProcessedRows),
                _ => query.SortDescending
                    ? dbSet.OrderByDescending(b => b.CreatedAt)
                    : dbSet.OrderBy(b => b.CreatedAt),
            };

            var items = await sorted
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            return new PagedResult<BulkOperation>
            {
                Items = items,
                TotalCount = totalCount,
                Page = query.Page,
                PageSize = query.PageSize
            };
        }, cancellationToken);

    private static string EscapeLikePattern(string input) =>
        input.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
}
