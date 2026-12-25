using System.Windows.Threading;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Updates;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>Sent when the daily check found a newer version.</summary>
public sealed record UpdateAvailableMessage(string Version);

/// <summary>
/// The optional daily look for a newer version. It does nothing unless an administrator switched it on, and even then it
/// only tells people: downloading and installing always need a person (<see cref="UpdateManager"/>).
/// </summary>
public sealed class UpdateCheckScheduler(IServiceProvider services) : IDisposable
{
    private DispatcherTimer? _timer;
    private bool _running;

    /// <summary>The newer version found since the program started, for people who sign in later.</summary>
    public string? AvailableVersion { get; private set; }

    public void Start()
    {
        if (_timer is not null || !services.GetRequiredService<UpdateManager>().CanCheckOnline)
        {
            return;
        }

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(2) };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(1);
            await RunAsync();
        };
        _timer.Start();
    }

    public async Task RunAsync()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        try
        {
            if (await services.GetRequiredService<UpdateManager>().CheckAutomaticallyAsync() is { } offer)
            {
                AvailableVersion = offer.Manifest.Version;
                WeakReferenceMessenger.Default.Send(new UpdateAvailableMessage(offer.Manifest.Version));
            }
        }
        catch (AppValidationException ex)
        {
            Log.Information("Automatic update check: {Message}", ex.Message); // no internet: tomorrow again
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Automatic update check failed");
        }
        finally
        {
            _running = false;
        }
    }

    public void Dispose() => _timer?.Stop();
}
