using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Infrastructure.Environment;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed partial class BackupViewModel : PageViewModel
{
    private readonly BackupService _backupService;
    private readonly SystemSettingsService _systemSettings;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private readonly TimeProvider _timeProvider;
    private readonly AppPaths _paths;
    private BackupSettings? _savedSchedule;
    private readonly ShellNavigator _navigator;

    /// <summary>Opens the page and makes a backup straight away.</summary>
    public const string NowAction = "now";

    public BackupViewModel(BackupService backupService, SystemSettingsService systemSettings, CurrentSession session, DialogService dialogs,
        DisplayTimeZone timeZone, TimeProvider timeProvider, AppPaths paths, ShellNavigator navigator)
    {
        _navigator = navigator;
        _backupService = backupService;
        _systemSettings = systemSettings;
        _dialogs = dialogs;
        _timeZone = timeZone;
        _timeProvider = timeProvider;
        _paths = paths;
        _backupFolder = paths.BackupsDirectory;
        CanEditSchedule = session.HasPermission(Permissions.SettingsManage);
        _selectedBackupTime = Choices.Find(BackupTimes, BackupSettings.DefaultTime);
        _selectedRetention = Choices.Find(RetentionChoices, BackupSettings.DefaultRetentionCount);
    }

    public bool CanEditSchedule { get; }
    public IReadOnlyList<Choice<TimeOnly>> BackupTimes => Choices.BackupTimes;
    public IReadOnlyList<Choice<int>> RetentionChoices => Choices.BackupRetention;

    public override bool HasUnsavedChanges => CanEditSchedule && _savedSchedule is not null && CurrentSchedule() != _savedSchedule;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private bool _automaticBackup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private Choice<TimeOnly> _selectedBackupTime;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private Choice<int> _selectedRetention;

    [ObservableProperty] private string _scheduleText = "Automatic backups are not set up.";

    partial void OnBackupFolderChanged(string value) => OnPropertyChanged(nameof(HasUnsavedChanges));

    [RelayCommand]
    private async Task SaveScheduleAsync()
    {
        var schedule = CurrentSchedule();
        if (await RunAsync(() => _systemSettings.SaveBackupSettingsAsync(schedule), "Automatic backup settings saved."))
        {
            ShowSchedule(schedule);
        }
    }

    private BackupSettings CurrentSchedule() => new(BackupFolder.Trim(), AutomaticBackup ? BackupSchedule.Daily : BackupSchedule.Off,
        SelectedBackupTime.Value, SelectedRetention.Value);

    private void ShowSchedule(BackupSettings settings)
    {
        _savedSchedule = null;
        BackupFolder = settings.Folder;
        AutomaticBackup = settings.Schedule == BackupSchedule.Daily;
        SelectedBackupTime = Choices.Find(BackupTimes, settings.Time);
        SelectedRetention = Choices.Find(RetentionChoices, settings.RetentionCount);
        _savedSchedule = CurrentSchedule();
        ScheduleText = settings.Schedule == BackupSchedule.Daily
            ? $"A backup is made every day at {SelectedBackupTime.Text} while the application is open (or at the next start if the computer was off). " +
              $"Next: {_timeZone.Format(_timeZone.ToUtc(BackupPlanner.NextScheduledTime(_timeZone.ToLocal(_timeProvider.GetUtcNow().UtcDateTime), settings.Time)))}."
            : "Automatic backups are off. Remember to make a backup every evening.";
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    public override string Title => "Backup and Restore";
    public override string Subtitle => "A backup is a complete copy of the shop's data. Make one every evening.";
    public string DefaultFolder => _paths.BackupsDirectory;
    public string SupportText => $"WhatsApp {ProductInfo.DeveloperWhatsApp}";

    [ObservableProperty] private string _backupFolder;
    [ObservableProperty] private string _lastBackupText = "No backup yet";
    [ObservableProperty] private string? _lastBackupPath;
    [ObservableProperty] private bool _isBackupOverdue = true;
    [ObservableProperty] private string? _lastCreatedPath;

    public override async Task LoadAsync()
    {
        var now = _navigator.TakeAction(ModuleKeys.Backup) == NowAction;
        await LoadPageAsync();
        if (now)
        {
            await BackupNowCommand.ExecuteAsync(null);
        }
    }

    private Task LoadPageAsync() => RunAsync(async () =>
    {
        await LoadBackupInfoAsync();
        if (!HasUnsavedChanges && await _systemSettings.GetBackupSettingsAsync() is { } schedule)
        {
            ShowSchedule(schedule);
        }
    });

    [RelayCommand]
    private void BrowseBackupFolder()
    {
        var folder = _dialogs.PickFolder("Choose where to save backups (a USB drive is recommended)", BackupFolder);
        if (folder is not null)
        {
            BackupFolder = folder;
        }
    }

    [RelayCommand]
    private async Task BackupNowAsync()
    {
        string? path = null;
        var ok = await RunAsync(async () =>
        {
            path = await _backupService.CreateBackupAsync(BackupFolder);
            await LoadBackupInfoAsync();
        });
        if (ok && path is not null)
        {
            LastCreatedPath = path;
            StatusMessage = $"Backup saved and checked: {path}";
            WeakReferenceMessenger.Default.Send(new BackupCreatedMessage(path));
        }
    }

    [RelayCommand]
    private void OpenBackupFolder() => DialogService.OpenFolder(BackupFolder);

    [RelayCommand]
    private void UseDefaultFolder() => BackupFolder = _paths.BackupsDirectory;

    [RelayCommand]
    private void ContactSupport()
    {
        try
        {
            DialogService.OpenUrl(new Uri(ProductInfo.DeveloperWhatsAppUrl));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ErrorMessage = $"Could not open a web browser. Contact support on WhatsApp at {ProductInfo.DeveloperWhatsAppInternational}.";
        }
    }

    private async Task LoadBackupInfoAsync()
    {
        var info = await _backupService.GetLastBackupAsync();
        LastBackupPath = info.LastBackupPath;
        if (info.LastBackupUtc is { } utc)
        {
            LastBackupText = _timeZone.Format(utc);
            IsBackupOverdue = (_timeProvider.GetUtcNow().UtcDateTime - utc).TotalDays > StatusBarViewModel.BackupWarningDays;
        }
        else
        {
            LastBackupText = "No backup yet";
            IsBackupOverdue = true;
        }
    }
}
