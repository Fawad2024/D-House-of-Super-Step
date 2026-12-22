using Apex.SolePOS.Application.Services;

namespace Apex.SolePOS.Api;

/// <summary>
/// Central backup in network mode: the server makes the automatic backups set up on the Backup page (into a folder on
/// the server, with its extra copies), checking once a minute. The desktops never back up the central database
/// themselves; "Back up now" on a desktop asks the server to do it.
/// </summary>
public sealed class ServerBackupScheduler(IServiceProvider services, ILogger<ServerBackupScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = services.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<BackupService>().RunScheduledBackupIfDueAsync(cancellationToken: stoppingToken);
                if (result is not null)
                {
                    logger.LogInformation("Automatic server backup written to {Path}", result.Path);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Already logged and audited by the backup service; try again at the next minute.
                logger.LogWarning(ex, "Automatic server backup failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
