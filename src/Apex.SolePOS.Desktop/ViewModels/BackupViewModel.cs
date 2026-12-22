using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Apex.SolePOS.Application.Backups;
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

/// <summary>An extra copy place being edited on the backup page.</summary>
public sealed partial class BackupTargetRow : ObservableObject
{
    public BackupTargetRow(BackupTarget target)
    {
        _folder = target.Folder;
        _selectedKind = Choices.Find(BackupViewModel.TargetKinds, target.Kind);
    }

    [ObservableProperty] private string _folder;
    [ObservableProperty] private Choice<BackupTargetKind> _selectedKind;

    public BackupTarget ToTarget() => new(Folder.Trim(), SelectedKind.Value);
}

/// <summary>A row of the backup history table.</summary>
public sealed record BackupHistoryRow(string Time, string Kind, string Destination, string File, string Size, string Result, bool Succeeded,
    string FullPath, string? Detail);

/// <summary>A numbered recovery step.</summary>
public sealed record RecoveryStepRow(string Number, string Text);

/// <summary>One line of the checks made before a restore.</summary>
public sealed record RestoreCheckRow(string Text, bool Passed)
{
    public string Mark => Passed ? "✓" : "✗";
}

public sealed partial class BackupViewModel : PageViewModel
{
    private readonly IBackupService _backupService;
    private readonly IRestoreService _restoreService;
    private readonly ISystemSettingsService _systemSettings;
    private readonly WindowsBackupTask _windowsTask;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private readonly TimeProvider _timeProvider;
    private readonly AppPaths _paths;
    private readonly ShellNavigator _navigator;
    private BackupSettings? _savedSchedule;

    /// <summary>Opens the page and makes a backup straight away.</summary>
    public const string NowAction = "now";

    public BackupViewModel(IBackupService backupService, IRestoreService restoreService, ISystemSettingsService systemSettings, WindowsBackupTask windowsTask,
        CurrentSession session, DialogService dialogs, DisplayTimeZone timeZone, TimeProvider timeProvider, AppPaths paths, ShellNavigator navigator,
        DesktopDeployment deployment)
    {
        IsNetwork = deployment.IsNetwork;
        _navigator = navigator;
        _backupService = backupService;
        _restoreService = restoreService;
        _systemSettings = systemSettings;
        _windowsTask = windowsTask;
        _dialogs = dialogs;
        _timeZone = timeZone;
        _timeProvider = timeProvider;
        _paths = paths;
        _backupFolder = paths.BackupsDirectory;
        CanEditSchedule = session.HasPermission(Permissions.SettingsManage);
        CanRestore = session.HasPermission(Permissions.BackupRestore) && !IsNetwork;
        _selectedSchedule = Schedules[1];
        _selectedWeekday = Weekdays[0];
        _selectedMonthDay = MonthDays[0];
        _selectedBackupTime = Choices.Find(BackupTimes, BackupSettings.DefaultTime);
        _selectedRetention = Choices.Find(RetentionChoices, BackupSettings.DefaultRetentionCount);
        Copies.CollectionChanged += (_, e) =>
        {
            foreach (var row in e.NewItems?.OfType<BackupTargetRow>() ?? [])
            {
                row.PropertyChanged += OnCopyChanged;
            }

            OnScheduleEdited();
            AddCopyCommand.NotifyCanExecuteChanged();
        };
    }

    public override string Title => "Backup and Restore";
    public override string Subtitle => "A backup is a complete copy of the shop's data: products and photos, sales, accounts, customers, staff and settings.";

    public bool CanEditSchedule { get; }
    public bool CanRestore { get; }

    /// <summary>
    /// Network mode: backups of the central database are made on the server, into folders on the server computer
    /// (typed, not browsed from this computer); restoring is done on the server by its administrator.
    /// </summary>
    public bool IsNetwork { get; }
    public bool IsLocal => !IsNetwork;
    public bool CanEditWindowsTask => CanEditSchedule && IsLocal;
    public string RestoreUnavailableText => IsNetwork ? Infrastructure.Network.NetworkRestoreService.Message : "Only the owner or an administrator can restore a backup.";
    public string DefaultFolder => _paths.BackupsDirectory;
    public string SupportText => $"WhatsApp {ProductInfo.DeveloperWhatsApp}";
    public string ConfirmationWord => RestoreService.ConfirmationWord;
    public int MinimumPasswordLength => BackupEncryption.MinimumPasswordLength;

    public static IReadOnlyList<Choice<BackupSchedule>> Schedules { get; } =
    [
        new(BackupSchedule.Off, "Off"),
        new(BackupSchedule.Daily, "Every day"),
        new(BackupSchedule.Weekly, "Once a week"),
        new(BackupSchedule.Monthly, "Once a month"),
    ];

    public static IReadOnlyList<Choice<DayOfWeek>> Weekdays { get; } =
        [.. Enum.GetValues<DayOfWeek>().Select(d => new Choice<DayOfWeek>(d, CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(d)))];

    public static IReadOnlyList<Choice<int>> MonthDays { get; } = [.. Enumerable.Range(1, 28).Select(d => new Choice<int>(d, $"Day {d}"))];

    public static IReadOnlyList<Choice<BackupTargetKind>> TargetKinds { get; } =
        [.. new[] { BackupTargetKind.UsbDrive, BackupTargetKind.ExternalDisk, BackupTargetKind.NetworkFolder, BackupTargetKind.CloudFolder, BackupTargetKind.LocalFolder }
            .Select(k => new Choice<BackupTargetKind>(k, BackupTarget.KindText(k)))];

    public IReadOnlyList<Choice<TimeOnly>> BackupTimes => Choices.BackupTimes;
    public IReadOnlyList<Choice<int>> RetentionChoices => Choices.BackupRetention;
    public IReadOnlyList<RecoveryScenario> RecoveryScenarios => RecoveryGuide.Scenarios;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScenarioSteps))]
    private RecoveryScenario _selectedScenario = RecoveryGuide.Scenarios[0];

    public IReadOnlyList<RecoveryStepRow> ScenarioSteps => [.. SelectedScenario.Steps.Select((s, i) => new RecoveryStepRow($"{i + 1}.", s))];

    // ---- Status and Back up now -------------------------------------------------------------------------------------

    [ObservableProperty] private string _backupFolder;
    [ObservableProperty] private string _lastBackupText = "No backup yet";
    [ObservableProperty] private string? _lastBackupPath;
    [ObservableProperty] private bool _isBackupOverdue = true;
    [ObservableProperty] private string? _lastFailureText;
    [ObservableProperty] private string _nextBackupText = "Automatic backups are off.";
    [ObservableProperty] private string _protectionText = "Backups are not password-protected.";
    [ObservableProperty] private string _copiesText = "No extra copies are set up.";
    [ObservableProperty] private string? _lastCreatedPath;

    public ObservableCollection<BackupHistoryRow> History { get; } = [];

    partial void OnBackupFolderChanged(string value) => OnScheduleEdited();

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
        BackupRunResult? run = null;
        var ok = await RunAsync(async () => run = await _backupService.BackupNowAsync(BackupFolder.Trim()));
        await LoadStatusAsync();
        if (ok && run is not null)
        {
            LastCreatedPath = run.Path;
            var failed = run.FailedCopies.ToList();
            if (failed.Count == 0)
            {
                StatusMessage = $"Backup saved and checked ({DashboardViewModel.FormatSize(run.SizeBytes)}" +
                                (run.Copies.Count == 0 ? ")" : $", with {run.Copies.Count} extra cop{(run.Copies.Count == 1 ? "y" : "ies")})") + $": {run.Path}";
            }
            else
            {
                ErrorMessage = $"The backup was saved in {run.Path}, but these copies failed: " +
                               string.Join("; ", failed.Select(f => $"{f.Destination} ({f.Error})")) + ". Check that the drive or network folder is connected.";
            }

            WeakReferenceMessenger.Default.Send(new BackupCreatedMessage(run.Path));
        }
    }

    [RelayCommand]
    private void OpenBackupFolder() => DialogService.OpenFolder(BackupFolder);

    [RelayCommand]
    private void UseDefaultFolder() => BackupFolder = _paths.BackupsDirectory;

    // ---- Schedule, copies and protection -----------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWeekly), nameof(IsMonthly), nameof(IsAutomatic))]
    private Choice<BackupSchedule> _selectedSchedule;

    [ObservableProperty] private Choice<DayOfWeek> _selectedWeekday;
    [ObservableProperty] private Choice<int> _selectedMonthDay;
    [ObservableProperty] private Choice<TimeOnly> _selectedBackupTime;
    [ObservableProperty] private Choice<int> _selectedRetention;
    [ObservableProperty] private bool _backupOnClose;
    [ObservableProperty] private bool _encryptBackups;
    [ObservableProperty] private bool _hasSavedPassword;
    [ObservableProperty] private string _newBackupPassword = string.Empty;
    [ObservableProperty] private string _repeatBackupPassword = string.Empty;

    public bool IsAutomatic => SelectedSchedule.Value != BackupSchedule.Off;
    public bool IsWeekly => SelectedSchedule.Value == BackupSchedule.Weekly;
    public bool IsMonthly => SelectedSchedule.Value == BackupSchedule.Monthly;

    public ObservableCollection<BackupTargetRow> Copies { get; } = [];

    public override bool HasUnsavedChanges =>
        CanEditSchedule && _savedSchedule is not null && (CurrentSchedule() != _savedSchedule || NewBackupPassword.Length > 0);

    partial void OnSelectedScheduleChanged(Choice<BackupSchedule> value) => OnScheduleEdited();
    partial void OnSelectedWeekdayChanged(Choice<DayOfWeek> value) => OnScheduleEdited();
    partial void OnSelectedMonthDayChanged(Choice<int> value) => OnScheduleEdited();
    partial void OnSelectedBackupTimeChanged(Choice<TimeOnly> value) => OnScheduleEdited();
    partial void OnSelectedRetentionChanged(Choice<int> value) => OnScheduleEdited();
    partial void OnBackupOnCloseChanged(bool value) => OnScheduleEdited();
    partial void OnEncryptBackupsChanged(bool value) => OnScheduleEdited();
    partial void OnNewBackupPasswordChanged(string value) => OnScheduleEdited();

    private void OnCopyChanged(object? sender, PropertyChangedEventArgs e) => OnScheduleEdited();

    private void OnScheduleEdited() => OnPropertyChanged(nameof(HasUnsavedChanges));

    [RelayCommand(CanExecute = nameof(CanAddCopy))]
    private void AddCopy()
    {
        var folder = _dialogs.PickFolder("Choose the folder for an extra copy (on a USB drive, external SSD, network or cloud folder)", null);
        if (folder is null)
        {
            return;
        }

        var kind = folder.StartsWith(@"\\", StringComparison.Ordinal) ? BackupTargetKind.NetworkFolder
            : folder.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) || folder.Contains("Google Drive", StringComparison.OrdinalIgnoreCase) ||
              folder.Contains("Dropbox", StringComparison.OrdinalIgnoreCase) ? BackupTargetKind.CloudFolder
            : IsRemovable(folder) ? BackupTargetKind.UsbDrive
            : BackupTargetKind.ExternalDisk;
        Copies.Add(new BackupTargetRow(new BackupTarget(folder, kind)));
    }

    private bool CanAddCopy() => CanEditSchedule && Copies.Count < BackupSettings.MaxCopies;

    [RelayCommand]
    private void RemoveCopy(BackupTargetRow? row)
    {
        if (row is not null)
        {
            row.PropertyChanged -= OnCopyChanged;
            Copies.Remove(row);
        }
    }

    [RelayCommand]
    private void BrowseCopyFolder(BackupTargetRow? row)
    {
        if (row is not null && _dialogs.PickFolder("Choose the folder for this copy", row.Folder) is { } folder)
        {
            row.Folder = folder;
        }
    }

    [RelayCommand]
    private async Task SaveScheduleAsync()
    {
        var schedule = CurrentSchedule();
        string? password = null;
        if (NewBackupPassword.Length > 0)
        {
            if (NewBackupPassword != RepeatBackupPassword)
            {
                ErrorMessage = "The two backup passwords are not the same. Type the same password in both boxes.";
                return;
            }

            password = NewBackupPassword;
        }

        if (password is not null && !_dialogs.Confirm("Write down the backup password",
                "Keep the backup password on paper in a safe place. A backup protected with it cannot be restored on another computer without it, " +
                "and support cannot recover it.", "I have written it down"))
        {
            return;
        }

        if (await RunAsync(() => _systemSettings.SaveBackupSettingsAsync(schedule, password), "Backup settings saved."))
        {
            NewBackupPassword = string.Empty;
            RepeatBackupPassword = string.Empty;
            if (WindowsTaskOn && schedule.Schedule != BackupSchedule.Off)
            {
                await RunAsync(() => _windowsTask.SetUpAsync(schedule.Time)); // keep the task's time in step
            }

            ShowSchedule(schedule);
            await LoadStatusAsync();
        }
    }

    private BackupSettings CurrentSchedule() =>
        new(BackupFolder.Trim(), SelectedSchedule.Value, SelectedBackupTime.Value, SelectedRetention.Value)
        {
            Weekday = SelectedWeekday.Value,
            MonthDay = SelectedMonthDay.Value,
            OnClose = BackupOnClose,
            Encrypt = EncryptBackups,
            Copies = [.. Copies.Select(c => c.ToTarget())],
        };

    private void ShowSchedule(BackupSettings settings)
    {
        _savedSchedule = null;
        BackupFolder = settings.Folder;
        SelectedSchedule = Choices.Find(Schedules, settings.Schedule);
        SelectedWeekday = Choices.Find(Weekdays, settings.Weekday);
        SelectedMonthDay = Choices.Find(MonthDays, settings.MonthDay);
        SelectedBackupTime = Choices.Find(BackupTimes, settings.Time);
        SelectedRetention = Choices.Find(RetentionChoices, settings.RetentionCount);
        BackupOnClose = settings.OnClose;
        EncryptBackups = settings.Encrypt;
        Copies.Clear();
        foreach (var copy in settings.Copies)
        {
            Copies.Add(new BackupTargetRow(copy));
        }

        _savedSchedule = CurrentSchedule();
        OnScheduleEdited();
    }

    // ---- Backup while the program is closed (Windows task) -----------------------------------------------------------

    [ObservableProperty] private bool _windowsTaskOn;

    [RelayCommand]
    private async Task SetUpWindowsTaskAsync()
    {
        if (_savedSchedule is not { Schedule: not BackupSchedule.Off } saved)
        {
            ErrorMessage = "First choose and save an automatic backup schedule.";
            return;
        }

        if (!_dialogs.Confirm("Back up while the program is closed",
                $"Windows will start a backup check every day at {SelectedBackupTime.Text}, even when this program is closed. " +
                "It works only while the computer is switched on and you are signed in to Windows; it cannot run while the computer is off or asleep " +
                "(the backup is then made the next time the program starts).", "Set it up"))
        {
            return;
        }

        if (await RunAsync(async () =>
            {
                await _windowsTask.SetUpAsync(saved.Time);
                await _systemSettings.SetBackupWindowsTaskAsync(true, $"Windows task set up: a backup check every day at {saved.Time:HH:mm} while the program is closed.");
            }, "Backups while the program is closed are set up in Windows Task Scheduler."))
        {
            WindowsTaskOn = true;
        }
    }

    [RelayCommand]
    private async Task RemoveWindowsTaskAsync()
    {
        if (await RunAsync(async () =>
            {
                await _windowsTask.RemoveAsync();
                await _systemSettings.SetBackupWindowsTaskAsync(false, "Windows task removed: backups run only while the program is open.");
            }, "The Windows backup task was removed. Backups run while the program is open."))
        {
            WindowsTaskOn = false;
        }
    }

    // ---- Restore -----------------------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRestoreFile))]
    private string? _restoreFile;

    [ObservableProperty] private string _restoreBackupPassword = string.Empty;
    [ObservableProperty] private bool _restoreNeedsPassword;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview), nameof(CanStartRestore))]
    private RestorePreview? _preview;

    [ObservableProperty] private string? _previewSummary;
    [ObservableProperty] private string _restoreOwnPassword = string.Empty;
    [ObservableProperty] private string _restoreConfirmation = string.Empty;

    public ObservableCollection<RestoreCheckRow> PreviewChecks { get; } = [];
    public bool HasRestoreFile => !string.IsNullOrEmpty(RestoreFile);
    public bool HasPreview => Preview is not null;
    public bool CanStartRestore => Preview is { CanRestore: true };

    partial void OnRestoreFileChanged(string? value)
    {
        Preview = null;
        PreviewChecks.Clear();
        PreviewSummary = null;
        RestoreNeedsPassword = value is not null && BackupArchive.Detect(value) == BackupFileFormat.EncryptedPackage;
    }

    [RelayCommand]
    private void ChooseRestoreFile()
    {
        if (_dialogs.PickBackupFile("Choose the backup to restore", BackupFolder) is { } file)
        {
            RestoreFile = file;
        }
    }

    [RelayCommand]
    private void UseForRestore(BackupHistoryRow? row)
    {
        if (row is { Succeeded: true } && File.Exists(row.FullPath))
        {
            RestoreFile = row.FullPath;
            StatusMessage = "Backup chosen. Press \"Check this backup\" under Restore.";
        }
        else if (row is not null)
        {
            ErrorMessage = "That backup file is no longer there (the drive may be disconnected).";
        }
    }

    [RelayCommand]
    private async Task CheckBackupAsync()
    {
        if (RestoreFile is null)
        {
            return;
        }

        RestorePreview? preview = null;
        await RunAsync(async () => preview = await _restoreService.InspectAsync(RestoreFile, NullIfEmpty(RestoreBackupPassword)));
        PreviewChecks.Clear();
        foreach (var check in preview?.Checks ?? [])
        {
            PreviewChecks.Add(new RestoreCheckRow(check.Text, check.Passed));
        }

        Preview = preview;
        PreviewSummary = preview is null ? null : Describe(preview);
        if (preview is { CanRestore: false })
        {
            ErrorMessage = preview.Blocker;
        }
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (Preview is not { CanRestore: true } preview)
        {
            return;
        }

        if (!_dialogs.Confirm("Replace all current data?",
                $"All data on this computer will be replaced with the backup made {Made(preview)}. Anything entered after that backup will be gone. " +
                "A copy of the current data is saved first. Every other computer must have the program closed.",
                "Restore the backup", destructive: true))
        {
            return;
        }

        RestoreResult? result = null;
        var request = new RestoreRequest(preview.Path, NullIfEmpty(RestoreBackupPassword), RestoreOwnPassword, RestoreConfirmation);
        await RunAsync(async () => result = await _restoreService.RestoreAsync(request));
        RestoreOwnPassword = string.Empty;
        if (result is null)
        {
            return;
        }

        _dialogs.ShowSuccess(
            $"The data was restored and checked: {result.Contents.Sales:N0} sales, {result.Contents.Products:N0} products, {result.Contents.Customers:N0} customers. " +
            $"The data from before the restore is saved in {result.SafetyBackupPath}. The program will now restart.", "Restore finished");
        App.Restart();
    }

    private string Describe(RestorePreview p)
    {
        var c = p.Contents;
        return $"Made {Made(p)}{(p.MadeOn is null ? string.Empty : $" on {p.MadeOn}")}{(p.AppVersion is null ? string.Empty : $", program version {p.AppVersion}")}. " +
               $"{(string.IsNullOrEmpty(c.BusinessName) ? string.Empty : c.BusinessName + ": ")}{c.Products:N0} products ({c.ProductImages:N0} photos), " +
               $"{c.Customers:N0} customers, {c.Sales:N0} sales" + (c.LastSaleUtc is { } last ? $" (last on {_timeZone.Format(last)})" : string.Empty) +
               $", {c.JournalEntries:N0} accounting entries, {c.StockMovements:N0} stock movements." + (p.Encrypted ? " Password-protected." : string.Empty);
    }

    private string Made(RestorePreview p) => p.MadeAtUtc is { } made ? _timeZone.Format(made) : "at an unknown time";

    // ---- Loading -----------------------------------------------------------------------------------------------------

    public override async Task LoadAsync()
    {
        var now = _navigator.TakeAction(ModuleKeys.Backup) == NowAction;
        await RunAsync(async () =>
        {
            await LoadStatusAsync();
            if (!HasUnsavedChanges && await _systemSettings.GetBackupSettingsAsync() is { } schedule)
            {
                ShowSchedule(schedule);
            }
        });
        if (now)
        {
            await BackupNowCommand.ExecuteAsync(null);
        }
    }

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

    private async Task LoadStatusAsync()
    {
        var status = await _backupService.GetStatusAsync();
        LastBackupPath = status.LastSuccessPath;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (status.LastSuccessUtc is { } utc)
        {
            LastBackupText = _timeZone.Format(utc);
            IsBackupOverdue = (now - utc).TotalDays > StatusBarViewModel.BackupWarningDays || status.LastAttemptFailed;
        }
        else
        {
            LastBackupText = "No backup yet";
            IsBackupOverdue = true;
        }

        LastFailureText = status.LastAttemptFailed && status.LastFailureUtc is { } failed
            ? $"The last backup attempt failed on {_timeZone.Format(failed)}: {status.LastFailure}"
            : null;
        var settings = status.Settings;
        NextBackupText = settings is null || status.NextAutomaticUtc is not { } next
            ? "Automatic backups are off. Remember to make a backup every evening."
            : $"Automatic backups: {SystemSettingsService.ScheduleText(settings)}{(settings.OnClose ? ", and when the program closes" : string.Empty)}. " +
              (next <= now ? "One is due now and starts within a minute." : $"Next: {_timeZone.Format(next)}.") +
              (status.WindowsTask ? " Also runs while the program is closed (Windows task), if the computer is on." :
                  " Runs while the program is open; a backup missed while the computer was off is made at the next start.");
        ProtectionText = settings is { Encrypt: true } ? "Backups are protected with the backup password (AES-256)." : "Backups are not password-protected.";
        CopiesText = settings is { Copies.Count: > 0 }
            ? "Extra copies: " + string.Join(", ", settings.Copies.Select(c => $"{BackupTarget.KindText(c.Kind)} ({c.Folder})")) + "."
            : "No extra copies are set up. Add a USB drive or network folder so a backup survives if this computer fails.";
        HasSavedPassword = status.HasPassword;
        WindowsTaskOn = status.WindowsTask;

        History.Clear();
        foreach (var item in await _backupService.GetHistoryAsync(60))
        {
            History.Add(new BackupHistoryRow(_timeZone.Format(item.StartedAtUtc), item.KindText, item.Destination, Path.GetFileName(item.FilePath),
                item.Succeeded ? DashboardViewModel.FormatSize(item.SizeBytes) : "—",
                item.Succeeded ? (item.Encrypted ? "Protected" : "Saved") : "Failed", item.Succeeded, item.FilePath,
                item.Succeeded ? item.FilePath : item.ErrorMessage));
        }
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static bool IsRemovable(string folder)
    {
        try
        {
            return Path.GetPathRoot(folder) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Removable;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return false;
        }
    }
}
