using Microsoft.EntityFrameworkCore.Migrations;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Applies the EF Core migrations shipped with <c>BulkSharp.Data.EntityFramework</c> to the
/// database behind the built-in <see cref="BulkSharpDbContext"/>.
/// </summary>
public static class BulkSharpDatabaseMigrationExtensions
{
    /// <summary>Migration that creates the 0.1.0 schema.</summary>
    internal const string InitialCreateMigration = "20260318000000_InitialCreate";

    /// <summary>Migration that brings a 0.1.0 schema up to 0.2.0.</summary>
    internal const string AddOperationEventsMigration = "20260809000000_AddOperationEvents";

    /// <summary>
    /// Brings the BulkSharp schema up to date by applying any pending migrations, creating the
    /// database first if it does not exist.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Use this with <c>UseSqlServer</c> / <see cref="BulkSharpEntityFrameworkExtensions.AddBulkSharpSqlServer"/>.
    /// A host that derives its own context from <see cref="BulkSharpDbContext"/> owns its
    /// migrations and should run them with <c>dotnet ef</c> instead; this method throws for
    /// such a context rather than write BulkSharp's migration history into it.
    /// </para>
    /// <para>
    /// A database created by <c>EnsureCreated</c> has the tables but no migration history. When
    /// this method finds BulkSharp tables and no history, it records the migrations that the
    /// existing tables already reflect and applies only the rest. A 0.1.0 database therefore
    /// receives just the 0.2.0 changes.
    /// </para>
    /// <para>
    /// Migrations are not safe to run from several instances at once. In a scaled-out service,
    /// run this from a single deployment step or a single instance before the others start.
    /// </para>
    /// </remarks>
    /// <param name="services">The root service provider of a host configured with BulkSharp EF storage.</param>
    /// <param name="cancellationToken">Cancels the migration.</param>
    public static async Task MigrateBulkSharpDatabaseAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var factory = services.GetRequiredService<IDbContextFactory<BulkSharpDbContext>>();
        await using var context = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await context.MigrateBulkSharpDatabaseAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Brings the BulkSharp schema up to date using the given context.
    /// See <see cref="MigrateBulkSharpDatabaseAsync(IServiceProvider, CancellationToken)"/>.
    /// </summary>
    /// <param name="context">A <see cref="BulkSharpDbContext"/> configured for SQL Server.</param>
    /// <param name="cancellationToken">Cancels the migration.</param>
    public static async Task MigrateBulkSharpDatabaseAsync(
        this BulkSharpDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.GetType() != typeof(BulkSharpDbContext))
        {
            throw new InvalidOperationException(
                $"{context.GetType().Name} derives from {nameof(BulkSharpDbContext)}, so its migrations belong to the host " +
                "application. Add them with 'dotnet ef migrations add' against that context and apply them with " +
                "Database.MigrateAsync(). BulkSharp's shipped migrations only apply to the built-in BulkSharpDbContext.");
        }

        var database = context.Database;
        if (!database.IsSqlServer())
        {
            throw new NotSupportedException(
                $"BulkSharp ships migrations for SQL Server only; the configured provider is {database.ProviderName}.");
        }

        await BaselineEnsureCreatedSchemaAsync(database, cancellationToken).ConfigureAwait(false);
        await database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records history rows for migrations an <c>EnsureCreated</c> schema already contains, so
    /// that <c>Migrate</c> does not try to create tables that exist.
    /// </summary>
    private static async Task BaselineEnsureCreatedSchemaAsync(
        Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade database,
        CancellationToken cancellationToken)
    {
        if (!await database.CanConnectAsync(cancellationToken).ConfigureAwait(false))
            return; // Migrate creates the database.

        var applied = await database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false);
        if (applied.Any())
            return; // Already managed by migrations.

        if (!await ExistsAsync(database, "SELECT CASE WHEN OBJECT_ID(N'BulkOperations', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]", cancellationToken).ConfigureAwait(false))
            return; // Empty database: let Migrate create everything.

        var hasEventsTable = await ExistsAsync(database, "SELECT CASE WHEN OBJECT_ID(N'BulkOperationEvents', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]", cancellationToken).ConfigureAwait(false);
        var hasNotificationColumn = await ExistsAsync(database, "SELECT CASE WHEN COL_LENGTH(N'BulkOperations', N'NotificationOptionsJson') IS NULL THEN 0 ELSE 1 END AS [Value]", cancellationToken).ConfigureAwait(false);

        if (hasEventsTable != hasNotificationColumn)
        {
            throw new InvalidOperationException(
                "The BulkSharp schema is partly upgraded to 0.2.0: exactly one of the BulkOperationEvents table and the " +
                "BulkOperations.NotificationOptionsJson column exists. Complete the upgrade with " +
                "Sql/upgrade-0.1.0-to-0.2.0.sql, which skips what already exists, then run this method again.");
        }

        var baseline = new List<string> { InitialCreateMigration };
        if (hasEventsTable)
            baseline.Add(AddOperationEventsMigration);

        var history = database.GetService<IHistoryRepository>();
        var version = ProductInfo.GetVersion();

        await database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript(), cancellationToken).ConfigureAwait(false);
        foreach (var migrationId in baseline)
        {
            await database.ExecuteSqlRawAsync(
                history.GetInsertScript(new HistoryRow(migrationId, version)),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<bool> ExistsAsync(
        Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade database,
        string sql,
        CancellationToken cancellationToken)
    {
        var result = await database.SqlQueryRaw<int>(sql).ToListAsync(cancellationToken).ConfigureAwait(false);
        return result.Count > 0 && result[0] == 1;
    }
}
