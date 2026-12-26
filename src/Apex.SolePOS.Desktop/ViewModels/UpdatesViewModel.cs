using System.Globalization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Support;
using Apex.SolePOS.Application.Updates;
using Apex.SolePOS.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// Program updates, for people with "Install program updates": look now, download new versions by themselves, open an update
/// file, read what is new, and install after confirming. The checks themselves are in <see cref="UpdateManager"/>.
/// </summary>
public sealed partial class UpdatesViewModel(UpdateManager updates, DialogService dialogs, DisplayTimeZone timeZone, UpdateCheckScheduler scheduler) : ViewModelBase
{
    private bool _loading;
    private UpdateOffer? _offer;

    public string CurrentVersionText => $"Installed version: {ProductInfo.Version}";
    public bool IsSetUp => updates.IsSetUp;
    public bool CanCheckOnline => updates.CanCheckOnline;
    public string NotSetUpText => UpdateManager.NotSetUpMessage;

    [ObservableProperty] private bool _automaticCheck;
    [ObservableProperty] private string? _lastCheckText;

    [ObservableProperty] private string? _offerTitle;
    [ObservableProperty] private string? _offerDetails;
    [ObservableProperty] private IReadOnlyList<string> _releaseNotes = [];
    [ObservableProperty] private string? _dataText;
    [ObservableProperty] private string? _blocker;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InstallCommand))] private bool _canInstall;
    [ObservableProperty] private string? _progressText;

    public Task LoadAsync() => RunAsync(async () =>
    {
        await ReadSettingsAsync();
        if (_offer is null && scheduler.Available is { } found)
        {
            Show(found.Offer);
        }
    });

    /// <summary>"Update now" on the notice: shows the update and asks to install it.</summary>
    public Task InstallReadyAsync(UpdateOffer offer)
    {
        Clear();
        Show(offer);
        return InstallCommand.CanExecute(null) ? InstallCommand.ExecuteAsync(null) : Task.CompletedTask;
    }

    private async Task ReadSettingsAsync()
    {
        var settings = await updates.GetSettingsAsync();
        _loading = true;
        AutomaticCheck = settings.AutomaticCheck;
        _loading = false;
        LastCheckText = settings.LastCheckUtc is { } last ? $"Last checked: {timeZone.Format(last)}" : "Not checked yet.";
    }

    partial void OnAutomaticCheckChanged(bool value)
    {
        if (!_loading)
        {
            _ = SaveAutomaticCheckAsync(value);
        }
    }

    private async Task SaveAutomaticCheckAsync(bool value)
    {
        if (!await RunAsync(() => updates.SetAutomaticCheckAsync(value), value ? "New versions are downloaded by themselves. They are installed only when you press Update now." : "New versions are not downloaded by themselves any more."))
        {
            _loading = true;
            AutomaticCheck = !value;
            _loading = false;
            return;
        }

        if (value)
        {
            _ = scheduler.RunAsync(); // now, not only in an hour; the notice appears when it is ready
        }
    }

    [RelayCommand]
    private async Task CheckAsync()
    {
        Clear();
        UpdateOffer? offer = null;
        if (await RunAsync(async () =>
            {
                offer = await updates.CheckOnlineAsync();
                await ReadSettingsAsync();
            }))
        {
            Show(offer!);
        }
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        if (dialogs.PickUpdateFile() is { } path)
        {
            await OpenAsync(path);
        }
    }

    public async Task OpenAsync(string path)
    {
        Clear();
        UpdateOffer? offer = null;
        if (await RunAsync(async () => offer = await updates.OpenFileAsync(path)))
        {
            Show(offer!);
        }
    }

    private void Clear()
    {
        _offer = null;
        OfferTitle = OfferDetails = DataText = Blocker = ProgressText = null;
        ReleaseNotes = [];
        CanInstall = false;
    }

    private void Show(UpdateOffer offer)
    {
        var manifest = offer.Manifest;
        if (!offer.IsNewer)
        {
            StatusMessage = $"You have the newest version ({ProductInfo.Version}).";
            return;
        }

        _offer = offer;
        OfferTitle = $"Version {manifest.Version} is available";
        OfferDetails = $"Released {manifest.ReleasedOn.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)} by {manifest.Issuer} · {SupportPackage.SizeText(manifest.PackageSize)} · signature checked";
        ReleaseNotes = manifest.Notes;
        DataText = offer.DatabaseSteps == 0
            ? "Your data stays as it is."
            : "Your data is adapted to the new version at its first start. Afterwards the older version cannot open it.";
        Blocker = offer.Blocker;
        CanInstall = offer.CanInstall;
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (_offer is not { } offer || !dialogs.Confirm($"Install version {offer.Manifest.Version}?",
                "Finish and save any open work first. The program makes a backup, checks the setup file and then closes. " +
                "When Windows asks for permission, answer Yes. The program then updates itself and opens again. It takes a few minutes; do not switch the computer off.",
                "Update now", "Later"))
        {
            return;
        }

        CanInstall = false;
        ProgressText = "Getting the setup file and making a backup…";
        var progress = new Progress<double>(p => ProgressText = $"Downloading… {p:P0}");
        UpdateMarker? started = null;
        await RunAsync(async () => started = await updates.InstallAsync(offer, progress));
        ProgressText = null;
        if (started is null)
        {
            CanInstall = true;
            return;
        }

        App.CloseForUpdate();
    }
}
