using System.Windows.Threading;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Updates;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>Sent when a newer version was found by itself (and downloaded), or is no longer offered (null).</summary>
public sealed record UpdateAvailableMessage(PreparedUpdate? Update);

/// <summary>
/// Looks for a newer version once a day and downloads it in the background, unless an administrator switched that off. It
/// only tells people: installing always needs a person (<see cref="UpdateManager"/>).
/// </summary>
public sealed class UpdateCheckScheduler(IServiceProvider services) : IDisposable
{
    private static readonly TimeSpan Usual = TimeSpan.FromHours(1);

    /// <summary>After an update is ready, or after a broken download (each try can cost the shop's whole data package).</summary>
    private static readonly TimeSpan Rarely = TimeSpan.FromHours(3);

    private DispatcherTimer? _timer;
    private bool _running;

    /// <summary>The newer version found, for people who sign in later.</summary>
    public PreparedUpdate? Available { get; private set; }

    public void Start()
    {
        if (_timer is not null || !services.GetRequiredService<UpdateManager>().CanCheckOnline)
        {
            return;
        }

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(2) };
        _timer.Tick += async (_, _) => await RunAsync();
        _timer.Start();
    }

    public async Task RunAsync()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        var next = Usual;
        try
        {
            var manager = services.GetRequiredService<UpdateManager>();
            var update = await Task.Run(() => manager.PrepareAutomaticallyAsync()); // reading and checking 120 MB must not hold up the till
            var changed = update?.Offer.Manifest.Version != Available?.Offer.Manifest.Version || update?.Ready != Available?.Ready;
            Available = update;
            next = update is { Ready: true } ? Rarely : Usual;
            if (changed)
            {
                WeakReferenceMessenger.Default.Send(new UpdateAvailableMessage(update));
            }
        }
        catch (AppValidationException ex)
        {
            Log.Information("Automatic update: {Message}", ex.Message); // no internet: later again
            next = Rarely;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Automatic update failed");
            next = Rarely;
        }
        finally
        {
            _running = false;
            if (_timer is not null)
            {
                _timer.Interval = next;
            }
        }
    }

    public void Dispose() => _timer?.Stop();
}
