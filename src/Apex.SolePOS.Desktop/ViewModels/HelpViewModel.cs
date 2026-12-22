using System.Runtime.InteropServices;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Infrastructure.Environment;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>Help and Support: about the software, developer and support contact, keyboard shortcuts, troubleshooting.</summary>
public sealed partial class HelpViewModel : PageViewModel
{
    private readonly IBusinessProfileService _profileService;
    private readonly AppPaths _paths;

    public HelpViewModel(BrandingOptions branding, IBusinessProfileService profileService, AppPaths paths)
    {
        _profileService = profileService;
        _paths = paths;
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

    public override Task LoadAsync() => RunAsync(async () =>
    {
        var profile = await _profileService.GetAsync();
        if (profile is not null)
        {
            BusinessName = profile.BusinessName;
            BusinessAddress = profile.Address;
        }
    });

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
