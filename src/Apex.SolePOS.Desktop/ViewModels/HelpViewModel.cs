using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Help;
using Apex.SolePOS.Application.Licensing;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// Help and Support, in tabs: the help topics (offline, searchable), contact and diagnostics
/// (<see cref="SupportViewModel"/>), program updates (<see cref="UpdatesViewModel"/>), and the licence. The licence section shows the state to everyone; preparing the activation request and installing
/// a licence file need "Manage the licence". Nothing is sent anywhere: the request is copied for the user to send.
/// </summary>
public sealed partial class HelpViewModel : PageViewModel
{
    private readonly IBusinessProfileService _profileService;
    private readonly ILicenseService _licenses;
    private readonly CurrentSession _session;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private readonly ShellNavigator _navigator;

    public HelpViewModel(BrandingOptions branding, IBusinessProfileService profileService, ILicenseService licenses, CurrentSession session,
        DialogService dialogs, DisplayTimeZone timeZone, ShellNavigator navigator, SupportViewModel support, DesktopDeployment deployment, IServiceProvider services)
    {
        _profileService = profileService;
        _navigator = navigator;
        Support = support;
        IsNetwork = deployment.IsNetwork;
        if (!IsNetwork && session.HasPermission(Permissions.UpdatesManage))
        {
            Updates = services.GetRequiredService<UpdatesViewModel>();
        }

        _licenses = licenses;
        _session = session;
        _dialogs = dialogs;
        _timeZone = timeZone;
        ApplicationName = branding.ApplicationName;
        _businessName = branding.DefaultBusinessName;
        _businessAddress = branding.DefaultBusinessAddress;
    }

    public override string Title => "Help and Support";
    public override string Subtitle => "How to use the program, and how to get help.";
    public string ApplicationName { get; }
    public string VersionText => $"Version {ProductInfo.Version}";
    public string EngineText => $"{ProductInfo.EngineName} {ProductInfo.Version}";
    public string DeveloperName => ProductInfo.DeveloperName;
    public IReadOnlyList<KeyboardShortcut> Shortcuts => KeyboardShortcuts.All;

    public SupportViewModel Support { get; }

    /// <summary>Null for people who may not install updates, and on a counter of a shop server.</summary>
    public UpdatesViewModel? Updates { get; }

    public bool HasUpdates => Updates is not null;

    public bool IsNetwork { get; }

    public const int TopicsTab = 0;
    public const int SupportTab = 1;
    public const int UpdatesTab = 2;
    public const int LicenseTab = 3;

    [ObservableProperty] private int _selectedTab;

    // Help topics
    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private IReadOnlyList<HelpArticle> _topics = HelpCatalog.All;
    [ObservableProperty] private HelpArticle? _topic = HelpCatalog.All[0];
    [ObservableProperty] private IReadOnlyList<HelpStep> _steps = HelpStep.For(HelpCatalog.All[0]);

    public bool HasTopics => Topics.Count > 0;

    public bool IsShortcuts => Topic?.Key == HelpCatalog.ShortcutsKey;

    public bool HasNotes => Topic is { Notes.Count: > 0 };

    /// <summary>"Open Products", when the topic has a page and the person's role includes it.</summary>
    public string? OpenPageText => Topic?.ModuleKey is { } key && NavigationCatalog.CanOpen(key, _session.HasPermission)
        ? "Open " + (NavigationCatalog.Find(key)?.Title ?? "the page")
        : null;

    partial void OnSearchChanged(string value)
    {
        var chosen = Topic;
        Topics = HelpSearch.Find(HelpCatalog.All, value, a => a.Key == HelpCatalog.ShortcutsKey ? string.Join(' ', Shortcuts.Select(s => $"{s.Keys} {s.Action}")) : string.Empty);
        OnPropertyChanged(nameof(HasTopics));

        // While typing, the best match is shown; clearing the search keeps the topic being read.
        Topic = string.IsNullOrWhiteSpace(value) && chosen is not null ? chosen : Topics.Count > 0 ? Topics[0] : null;
    }

    partial void OnTopicChanged(HelpArticle? value)
    {
        Steps = value is null ? [] : HelpStep.For(value);
        OnPropertyChanged(nameof(IsShortcuts));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(OpenPageText));
    }

    [RelayCommand]
    private void ClearSearch() => Search = string.Empty;

    [RelayCommand]
    private void OpenTopicPage()
    {
        if (Topic?.ModuleKey is { } key)
        {
            _navigator.NavigateTo(key);
        }
    }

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
        await Support.LoadAsync();
        if (Updates is { } updates)
        {
            await updates.LoadAsync();
        }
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
}

/// <summary>One numbered step of a help topic.</summary>
public sealed record HelpStep(int Number, string Text)
{
    public static IReadOnlyList<HelpStep> For(HelpArticle article)
    {
        ArgumentNullException.ThrowIfNull(article);
        return [.. article.Steps.Select((text, index) => new HelpStep(index + 1, text))];
    }
}

public sealed record LicenseFact(string Name, string Value);

public sealed record LicenseHistoryRow(string LicenseId, string Customer, string Type, string Expires, string Installed, string State);
