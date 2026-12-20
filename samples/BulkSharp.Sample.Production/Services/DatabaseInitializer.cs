
namespace BulkSharp.Sample.Production.Services;

public sealed class DatabaseInitializer(
    IServiceProvider serviceProvider,
    ILogger<DatabaseInitializer> logger,
    DatabaseReadySignal readySignal) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                logger.LogInformation("Applying BulkSharp migrations (attempt {Attempt})...", attempt);

                // Applies only the migrations the database is missing, so data survives restarts
                // and upgrades. A single instance runs this sample; a scaled-out deployment should
                // migrate from one place before instances start.
                await serviceProvider.MigrateBulkSharpDatabaseAsync(stoppingToken).ConfigureAwait(false);
                logger.LogInformation("Database schema ready");
                readySignal.Signal();
                return;
            }
            catch (Exception ex) when (attempt < 10)
            {
                logger.LogWarning(ex, "Database not ready yet (attempt {Attempt}/30), retrying in 2s...", attempt);
                await Task.Delay(2000, stoppingToken).ConfigureAwait(false);
            }
        }
    }
}
