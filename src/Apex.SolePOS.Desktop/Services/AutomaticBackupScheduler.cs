using System.Windows.Threading;
using Apex.SolePOS.Application.Services;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Checks once a minute (and shortly after start) whether the automatic backup set up by an administrator is due, and
/// runs it. Runs while the application is open, signed in or not; a backup missed while the PC was off runs at the
/// next start. Never runs two backups at once.
/// </summary>
public sealed class AutomaticBackupScheduler(IServiceProvider services) : IDisposable
{
    private DispatcherTimer? _timer;
    private bool _running;

    /// <summary>Raised on the UI thread after a backup attempt: the result, or the error when it failed.</summary>
    public event EventHandler<AutomaticBackupEventArgs>? BackupFinished;

    public void Start()
    {
        if (_timer is not null)
        {
            return;
        }

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = TimeSpan.FromMinutes(1);
            await RunIfDueAsync();
        };
        _timer.Start();
    }

    public async Task RunIfDueAsync()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        try
        {
            var result = await services.GetRequiredService<IBackupService>().RunScheduledBackupIfDueAsync();
            if (result is not null)
            {
                WeakReferenceMessenger.Default.Send(new BackupCreatedMessage(result.Path));
                BackupFinished?.Invoke(this, new AutomaticBackupEventArgs(result, null));
            }
        }
        catch (Exception ex)
        {
            // Already logged and audited by IBackupService (or a database problem): try again at the next tick.
            Log.Warning(ex, "Automatic backup attempt failed");
            BackupFinished?.Invoke(this, new AutomaticBackupEventArgs(null, ex));
        }
        finally
        {
            _running = false;
        }
    }

    /// <summary>
    /// The backup made when the program closes (when switched on): waits for an automatic backup that is still running,
    /// then makes it. Returns the error message when it failed (already logged and recorded), otherwise null.
    /// </summary>
    public async Task<string?> RunClosingBackupAsync()
    {
        Dispose();
        while (_running)
        {
            await Task.Delay(200);
        }

        _running = true;
        try
        {
            var result = await services.GetRequiredService<IBackupService>().RunClosingBackupAsync();
            var failed = result?.Copies.FirstOrDefault(c => !c.Succeeded);
            return failed is null ? null : $"The backup was saved, but the copy on {failed.Destination} failed: {failed.Error}";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Backup when closing failed");
            return ex is Application.Common.AppValidationException or IOException or UnauthorizedAccessException
                ? ex.Message
                : "The backup could not be made. Details are in the log.";
        }
        finally
        {
            _running = false;
        }
    }

    public void Dispose()
    {
        _timer?.Stop();
        _timer = null;
    }
}

public sealed class AutomaticBackupEventArgs(AutomaticBackupResult? result, Exception? error) : EventArgs
{
    public AutomaticBackupResult? Result { get; } = result;
    public Exception? Error { get; } = error;
}
