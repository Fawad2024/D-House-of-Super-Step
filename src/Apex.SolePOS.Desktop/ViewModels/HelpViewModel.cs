using System.Runtime.InteropServices;
using System.Globalization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Licensing;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Infrastructure.Environment;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// Help and Support: about the software, the licence, developer and support contact, keyboard shortcuts,
/// troubleshooting. The licence section shows the state to everyone; preparing the activation request and installing
/// a licence file need "Manage the licence". Nothing is sent anywhere: the request is copied for the user to send.
/// </summary>
public sealed partial class HelpViewModel : PageViewModel
{
    private readonly IBusinessProfileService _profileService;
    private readonly AppPaths _paths;
    private readonly ILicenseService _licenses;
    private readonly CurrentSession _session;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;

    public HelpViewModel(BrandingOptions branding, IBusinessProfileService profileService, AppPaths paths, ILicenseService licenses, CurrentSession session,
        DialogService dialogs, DisplayTimeZone timeZone)
    {
        _profileService = profileService;
        _paths = paths;
        _licenses = licenses;
        _session = session;
        _dialogs = dialogs;
        _timeZone = timeZone;
        ApplicationName = branding.ApplicationName;
        _businessName = branding.DefaultBusinessName;
        _businessAddress = branding.DefaultBusinessAddress;
    }

    public override string Title => "Help and Support";
    public override string Subtitle => "About this software, keyboard shortcuts and how to get help.";
    public string ApplicationName { get; }
    public string VersionText => $"Version {ProductInfo.Version}";
    public string EngineText => $"{ProductInfo.EngineName} {ProductInfo.Version}";
    public string DeveloperName => ProductInfo.DeveloperName;
    public string WhatsAppLocal => ProductInfo.DeveloperWhatsApp;
    public string WhatsAppInternational => ProductInfo.DeveloperWhatsAppInternational;
    public string RuntimeText => $".NET {Environment.Version} · {RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture}";
    public string DataFolder => _paths.DataRoot;
    public string LogsFolder => _paths.LogsDirectory;
    public IReadOnlyList<KeyboardShortcut> Shortcuts => KeyboardShortcuts.All;

    [ObservableProperty] private string _businessName;
    [ObservableProperty] private string _businessAddress;

    // Licence
    [ObservableProperty] private string _licenseTitle = string.Empty;
    [ObservableProperty] private string _licenseMessage = string.Empty;
    [ObservableProperty] private bool _licenseNeedsAttention;
    [ObservableProperty] private bool _licenseIsReadOnly;
    [ObservableProperty] private bool _licensingRequired;
    [ObservableProperty] private IReadOnlyList<LicenseFact> _licenseFacts = [];
    [ObservableProperty] private IReadOnlyList<LicenseHistoryRow> _licenseHistory = [];
    [ObservableProperty] private string? _activationCode;
    [ObservableProperty] private string? _activationSummary;

    /// <summary>Whether this user may prepare the activation request and install licence files.</summary>
    public bool CanManageLicense => _session.HasPermission(Permissions.LicenseManage);

    public bool ShowLicenseActions => LicensingRequired && CanManageLicense;

    public bool HasLicenseHistory => LicenseHistory.Count > 0;

    partial void OnLicensingRequiredChanged(bool value) => OnPropertyChanged(nameof(ShowLicenseActions));

    partial void OnLicenseHistoryChanged(IReadOnlyList<LicenseHistoryRow> value) => OnPropertyChanged(nameof(HasLicenseHistory));

    public override Task LoadAsync() => RunAsync(async () =>
    {
        var profile = await _profileService.GetAsync();
        if (profile is not null)
        {
            BusinessName = profile.BusinessName;
            BusinessAddress = profile.Address;
        }

        await LoadLicenseAsync();
    });

    private async Task LoadLicenseAsync()
    {
        if (CanManageLicense)
        {
            var details = await _licenses.GetDetailsAsync();
            LicensingRequired = details.LicensingRequired;
            ActivationCode = details.LicensingRequired ? details.ActivationCode : null;
            ActivationSummary = details.LicensingRequired
                ? $"Installation {details.Request.InstallationId} · {details.Request.Shop} · computer {details.Request.Computer} · {details.Request.Engine} {details.Request.Version} · {details.Request.Date:dd-MMM-yyyy}"
                : null;
            LicenseHistory = [.. details.History.Select(h => new LicenseHistoryRow(h.LicenseId, h.Customer,
                $"{LicenseEvaluator.TypeName(h.Type)}, {LicenseEvaluator.ScopeName(h.Scope)}",
                h.ExpiresOn is { } end ? end.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) : "No expiry",
                _timeZone.Format(h.InstalledAtUtc), h.IsActive ? "In use" : "Replaced"))];
            Show(details.Status, details.ComputersInUse);
        }
        else
        {
            var status = await _licenses.GetStatusAsync();
            LicensingRequired = status.State != LicenseState.NotRequired;
            Show(status, null);
        }
    }

    private void Show(LicenseStatus status, int? computersInUse)
    {
        LicenseTitle = status.Title;
        LicenseMessage = status.Message;
        LicenseNeedsAttention = status.NeedsAttention;
        LicenseIsReadOnly = status.IsReadOnly;
        var facts = new List<LicenseFact>();
        if (status.License is { } license)
        {
            facts.Add(new("Registered customer", license.Customer));
            facts.Add(new("Licence ID", license.LicenseId));
            facts.Add(new("Type", LicenseEvaluator.Describe(license)));
            facts.Add(new("Activation date", license.ActivatesOn.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)));
            facts.Add(new("Expiry date", license.ExpiresOn is { } end ? end.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) : "No expiry"));
            if (license.ExpiresOn is not null)
            {
                facts.Add(new("Grace period", license.GraceDays == 1 ? "1 day" : $"{license.GraceDays} days"));
            }

            facts.Add(new("Computers", computersInUse is { } used ? $"{used} of {license.MaxTerminals} in use" : $"Up to {license.MaxTerminals}"));
            facts.Add(new("Branches", $"Up to {license.MaxBranches}"));
            facts.Add(new("Features", license.Features.Count == 0
                ? "Standard"
                : string.Join(", ", license.Features.Select(f => LicenseFeatures.Descriptions.GetValueOrDefault(f, f)))));
            if (license.Replaces is { } replaces)
            {
                facts.Add(new("Replaces", replaces));
            }
        }
        else if (status.EndsOn is { } ends && status.State is LicenseState.Evaluation or LicenseState.EvaluationEnded)
        {
            facts.Add(new("Evaluation ends", ends.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)));
        }

        LicenseFacts = facts;
    }

    /// <summary>Copies the activation request so the user can send it to Apex Integrated Services (WhatsApp or e-mail).</summary>
    [RelayCommand]
    private void CopyActivationRequest()
    {
        if (string.IsNullOrEmpty(ActivationCode))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(ActivationCode);
            StatusMessage = "The activation request was copied. Paste it into a WhatsApp message or e-mail to Apex Integrated Services.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ErrorMessage = "Could not copy to the clipboard. Select the request text and copy it with Ctrl+C.";
        }
    }

    [RelayCommand]
    private async Task InstallLicenseAsync()
    {
        if (_dialogs.PickLicenseFile() is not { } path)
        {
            return;
        }

        var installed = false;
        await RunAsync(async () =>
        {
            var info = new FileInfo(path);
            if (info.Length > 64 * 1024)
            {
                throw new AppValidationException("This is not a licence file.");
            }

            var status = await _licenses.InstallAsync(await File.ReadAllTextAsync(path));
            installed = true;
            await LoadLicenseAsync();
            StatusMessage = "The licence was installed. " + status.Message;
        });
        if (installed)
        {
            LicenseInstalled?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised after a licence was installed (the main window refreshes its licence banner).</summary>
    public static event EventHandler? LicenseInstalled;

    /// <summary>
    /// Opens https://wa.me/923712218055 in the browser, only when the user clicks the button. No message text or
    /// customer information is added to the link.
    /// </summary>
    [RelayCommand]
    private void OpenWhatsApp()
    {
        try
        {
            DialogService.OpenUrl(new Uri(ProductInfo.DeveloperWhatsAppUrl));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ErrorMessage = $"Could not open a web browser. Contact the developer on WhatsApp at {ProductInfo.DeveloperWhatsAppInternational}.";
        }
    }

    [RelayCommand]
    private void OpenLogsFolder() => DialogService.OpenFolder(_paths.LogsDirectory);

    [RelayCommand]
    private void OpenDataFolder() => DialogService.OpenFolder(_paths.DataRoot);
}

public sealed record LicenseFact(string Name, string Value);

public sealed record LicenseHistoryRow(string LicenseId, string Customer, string Type, string Expires, string Installed, string State);
