using System.IO;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Application.Support;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Infrastructure.Environment;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// Contacting software support, and the state of the program for them. Everything here is started by the person: the
/// contact button opens WhatsApp, and a support package is a file they save, look at and send themselves.
/// </summary>
public sealed partial class SupportViewModel(BrandingOptions branding, IDiagnosticsService diagnostics, ISystemSettingsService settings,
    ComputerInspector inspector, CurrentSession session, DialogService dialogs, DisplayTimeZone timeZone, TimeProvider clock, AppPaths paths) : ViewModelBase
{
    private SystemDiagnostics? _system;

    public string ApplicationName { get; } = branding.ApplicationName;
    public string PoweredBy => $"Powered by {ProductInfo.EngineName}";
    public string DeveloperName => ProductInfo.DeveloperName;
    public string WhatsAppLocal => ProductInfo.DeveloperWhatsApp;
    public string WhatsAppInternational => ProductInfo.DeveloperWhatsAppInternational;
    public string WhatsAppLink => ProductInfo.DeveloperWhatsAppUrl;
    public string LogsFolder => paths.LogsDirectory;
    public string DataFolder => paths.DataRoot;

    /// <summary>The prepared message: the program's name only, nothing about the shop's business.</summary>
    public string PreparedMessage => ProductInfo.SupportMessage(ApplicationName);

    [ObservableProperty] private bool _usePreparedMessage = true;
    [ObservableProperty] private IReadOnlyList<DeviceState> _states = [];

    /// <summary>The whole report, shown before anything is saved.</summary>
    [ObservableProperty] private string? _report;

    public bool CanSavePackage => session.HasPermission(Permissions.SupportDiagnostics);

    public Task LoadAsync() => RunAsync(ReadAsync);

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(ReadAsync, "The state was read again.");

    private async Task ReadAsync()
    {
        _system = await diagnostics.GetAsync();
        Show(_system, await inspector.InspectAsync(await settings.GetHardwareAsync()));
    }

    private void Show(SystemDiagnostics system, ComputerDiagnostics computer)
    {
        var backupMissing = system.LastBackupUtc is null || system.LastBackupAttemptFailed || clock.GetUtcNow().UtcDateTime - system.LastBackupUtc > TimeSpan.FromDays(DashboardService.BackupDays);
        States =
        [
            new("Program version", computer.ProgramVersion),
            new("Database", SupportPackage.DatabaseText(system), system.DatabaseProblem is not null),
            new("Database size", SupportPackage.SizeText(system.DatabaseSizeBytes)),
            new("Last backup", (system.LastBackupUtc is { } last ? timeZone.Format(last) : "Never") + (system.LastBackupAttemptFailed ? " (the last attempt failed)" : string.Empty), backupMissing),
            new("Licence", system.LicenseStatus),
            new("Free disk space", SupportPackage.SizeText(computer.FreeDiskBytes), computer.FreeDiskBytes < 1024L * 1024 * 1024),
            .. computer.Devices,
        ];
        Report = SupportPackage.Report(system, computer, timeZone);
    }

    /// <summary>
    /// Opens the official WhatsApp link in the browser, only when this button is pressed. The only text that can be added is
    /// the prepared message shown beside the button; the person still has to press Send in WhatsApp.
    /// </summary>
    [RelayCommand]
    private void ContactSupport()
    {
        ErrorMessage = null;
        try
        {
            DialogService.OpenUrl(ProductInfo.SupportLink(UsePreparedMessage ? PreparedMessage : null));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ErrorMessage = $"Could not open a web browser. Contact support on WhatsApp at {ProductInfo.DeveloperWhatsAppInternational}.";
        }
    }

    [RelayCommand]
    private async Task SavePackageAsync()
    {
        if (!CanSavePackage || dialogs.PickSupportPackageToSave(SupportPackage.FileName(timeZone.ToLocal(clock.GetUtcNow().UtcDateTime))) is not { } path)
        {
            return;
        }

        if (await SavePackageToAsync(path))
        {
            DialogService.ShowInFolder(path);
        }
    }

    public Task<bool> SavePackageToAsync(string path) => RunAsync(async () =>
    {
        _system = await diagnostics.PrepareSupportPackageAsync();
        Show(_system, await inspector.InspectAsync(await settings.GetHardwareAsync()));
        await SupportPackage.WriteAsync(path, Report!, SupportPackage.LogFiles(paths.LogsDirectory));
    }, $"The support file was saved: {Path.GetFileName(path)}. Nothing was sent. You can look inside it, and send it to support yourself.");

    [RelayCommand]
    private void OpenLogsFolder() => DialogService.OpenFolder(paths.LogsDirectory);

    [RelayCommand]
    private void OpenDataFolder() => DialogService.OpenFolder(paths.DataRoot);
}
