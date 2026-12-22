using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Infrastructure.Network;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// How this computer works: on its own, or as a counter of the shop's server. The address is tested before it is
/// saved; a server with its own (self-made) certificate is accepted only after the person compares its fingerprint.
/// Also shown at start-up when the server cannot be reached: nothing is ever saved anywhere else meanwhile.
/// </summary>
public sealed partial class ConnectionViewModel : ViewModelBase
{
    private readonly DesktopDeployment _deployment;
    private readonly DialogService _dialogs;
    private ConnectionTestResult? _lastTest;
    private Uri? _testedAddress;

    public ConnectionViewModel(DesktopDeployment deployment, DialogService dialogs, BrandingOptions branding)
    {
        _deployment = deployment;
        _dialogs = dialogs;
        ApplicationName = branding.ApplicationName;
        _useServer = deployment.Settings.IsNetwork;
        _serverAddress = deployment.Settings.ServerAddress?.ToString().TrimEnd('/') ?? string.Empty;
    }

    /// <summary>Raised when the person presses "Try again" after the server could not be reached.</summary>
    public event EventHandler? RetryRequested;

    /// <summary>Raised when the person goes back to the sign-in or setup window without changing anything.</summary>
    public event EventHandler? BackRequested;

    /// <summary>Raised after the new connection was saved: the program restarts with it.</summary>
    public event EventHandler? Saved;

    public string ApplicationName { get; }
    public string VersionText => $"{ProductInfo.EngineName} {ProductInfo.Version}";
    public string ComputerName => Environment.MachineName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStandalone))]
    private bool _useServer;

    public bool IsStandalone
    {
        get => !UseServer;
        set => UseServer = !value;
    }

    [ObservableProperty] private string _serverAddress;

    /// <summary>Why this window is shown at start-up (the server could not be reached), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(CanGoBack))]
    private string? _problem;

    public bool HasProblem => Problem is not null;
    public bool CanGoBack => Problem is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCertificateToAccept))]
    private string? _certificateFingerprint;

    [ObservableProperty] private string? _certificateSubject;
    [ObservableProperty] private bool _acceptCertificate;

    public bool HasCertificateToAccept => CertificateFingerprint is not null;

    public void ShowProblem(string message)
    {
        Problem = message;
        Log.Warning("Shop server not reachable at start-up: {Message}", message);
    }

    partial void OnServerAddressChanged(string value)
    {
        _lastTest = null;
        CertificateFingerprint = null;
        AcceptCertificate = false;
    }

    partial void OnAcceptCertificateChanged(bool value) => _lastTest = null;

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        Uri? address = null;
        if (!await RunAsync(() =>
            {
                address = NetworkSettings.ParseAddress(ServerAddress);
                return Task.CompletedTask;
            }))
        {
            return;
        }

        var accepted = AcceptCertificate ? CertificateFingerprint : _deployment.Settings.CertificateThumbprint;
        IsBusy = true;
        try
        {
            _lastTest = await ApiConnection.TestAsync(address!, accepted);
            _testedAddress = address;
        }
        finally
        {
            IsBusy = false;
        }

        if (!_lastTest.CertificateTrusted && _lastTest.CertificateThumbprint is { } fingerprint)
        {
            CertificateFingerprint = fingerprint;
            CertificateSubject = _lastTest.CertificateSubject;
        }

        if (_lastTest.Succeeded)
        {
            ErrorMessage = null;
            StatusMessage = _lastTest.Message;
        }
        else
        {
            StatusMessage = null;
            ErrorMessage = _lastTest.Message;
        }
    }

    [RelayCommand]
    private void Retry() => RetryRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Back() => BackRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (UseServer)
        {
            if (_lastTest is not { Succeeded: true } test || _testedAddress is null)
            {
                await TestConnectionAsync();
                if (_lastTest is not { Succeeded: true })
                {
                    return;
                }

                test = _lastTest;
            }

            if (!_deployment.IsNetwork && !_dialogs.Confirm("Use the shop server?",
                    "This computer will work with the shop server's data. Its own database stays on this computer but is not used while it is connected " +
                    "(to move that data to the server, see the deployment guide). The program restarts.", "Connect and restart"))
            {
                return;
            }

            var thumbprint = test.CertificateTrusted ? null : test.CertificateThumbprint;
            _deployment.Store.Save(new NetworkSettings(DeploymentMode.Network, _testedAddress!, thumbprint));
            Log.Information("Connection changed: this computer now works with the shop server at {Server}", _testedAddress);
        }
        else
        {
            if (_deployment.IsNetwork && !_dialogs.Confirm("Stop using the shop server?",
                    "This computer will work on its own, with its own separate database. Sales made here will NOT be on the shop server, and it will not see the " +
                    "server's stock or accounts. Do this only if this computer is to be used on its own. The program restarts.",
                    "Work on its own", "Keep using the server", destructive: true))
            {
                return;
            }

            _deployment.Store.Save(NetworkSettings.Standalone);
            Log.Information("Connection changed: this computer now works on its own");
        }

        Saved?.Invoke(this, EventArgs.Empty);
    }
}
