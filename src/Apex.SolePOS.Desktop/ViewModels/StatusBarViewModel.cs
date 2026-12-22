using System.Windows.Threading;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Serilog;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// The status bar: signed-in user, branch, database connection, date and time, version and last backup.
/// The database is checked once a minute (a tiny query) so a disconnected or locked database is noticed quickly.
/// </summary>
public sealed partial class StatusBarViewModel : ObservableObject, IRecipient<BackupCreatedMessage>, IRecipient<BusinessProfileChangedMessage>
{
    /// <summary>Backups older than this are highlighted (also on the dashboard).</summary>
    public const int BackupWarningDays = 7;

    private const int TicksPerDatabaseCheck = 4;
    private readonly StatusBarService _service;
    private readonly CurrentSession _session;
    private readonly DisplayTimeZone _timeZone;
    private readonly TimeProvider _timeProvider;
    private readonly ShellNavigator _navigator;
    private readonly DispatcherTimer _timer;
    private int _ticks;
    private bool? _lastDatabaseState;

    public StatusBarViewModel(StatusBarService service, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider, ShellNavigator navigator)
    {
        _service = service;
        _session = session;
        _timeZone = timeZone;
        _timeProvider = timeProvider;
        _navigator = navigator;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _timer.Tick += OnTick;
    }

    public string VersionText => $"Version {ProductInfo.Version}";
    public bool CanOpenBackup => _session.HasPermission(Permissions.BackupCreate);

    [ObservableProperty] private string _userText = string.Empty;
    [ObservableProperty] private string _branchText = "—";
    [ObservableProperty] private string _databaseText = "Checking database…";
    [ObservableProperty] private bool _isDatabaseOnline = true;
    [ObservableProperty] private string _dateTimeText = string.Empty;
    [ObservableProperty] private string _backupText = "Checking backups…";
    [ObservableProperty] private bool _isBackupOverdue;
    [ObservableProperty] private string _backupToolTip = string.Empty;

    public void Start()
    {
        WeakReferenceMessenger.Default.RegisterAll(this);
        UpdateUser();
        UpdateClock();
        _ = RefreshAsync();
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }

    public void UpdateUser()
    {
        var user = _session.CurrentUser;
        UserText = user is null ? string.Empty : $"{user.DisplayName} ({user.RoleName})";
        OnPropertyChanged(nameof(CanOpenBackup));
    }

    public void Receive(BackupCreatedMessage message) => _ = RefreshAsync();

    public void Receive(BusinessProfileChangedMessage message) => _ = RefreshAsync();

    [RelayCommand]
    private void OpenBackup() => _navigator.NavigateTo(ModuleKeys.Backup);

    public async Task RefreshAsync()
    {
        try
        {
            var info = await _service.GetAsync();
            SetDatabaseState(true, null);
            BranchText = string.IsNullOrWhiteSpace(info.BranchName) ? "—" : info.BranchName;
            UpdateBackup(info.LastBackupUtc);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetDatabaseState(false, ex);
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        UpdateClock();
        if (++_ticks % TicksPerDatabaseCheck == 0)
        {
            _ = RefreshAsync();
        }
    }

    private void UpdateClock() => DateTimeText = _timeZone.Format(_timeProvider.GetUtcNow().UtcDateTime, "ddd dd-MMM-yyyy  hh:mm tt");

    private void SetDatabaseState(bool online, Exception? error)
    {
        IsDatabaseOnline = online;
        DatabaseText = online ? "Database connected" : "Database not reachable";
        if (_lastDatabaseState != online)
        {
            if (online)
            {
                Log.Information("Database status: connected");
            }
            else
            {
                Log.Warning(error, "Database status: not reachable");
            }

            _lastDatabaseState = online;
        }
    }

    private void UpdateBackup(DateTime? lastBackupUtc)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (lastBackupUtc is not { } last)
        {
            BackupText = "No backup yet";
            IsBackupOverdue = true;
            BackupToolTip = "No backup has been made. Make one now and keep a copy on a USB drive.";
            return;
        }

        var localNow = _timeZone.ToLocal(now).Date;
        var localLast = _timeZone.ToLocal(last);
        var days = (localNow - localLast.Date).Days;
        BackupText = days switch
        {
            <= 0 => $"Backed up today {localLast:hh:mm tt}",
            1 => $"Backed up yesterday {localLast:hh:mm tt}",
            _ => $"Last backup {days} days ago",
        };
        IsBackupOverdue = (now - last).TotalDays > BackupWarningDays;
        BackupToolTip = IsBackupOverdue
            ? $"The last backup is more than {BackupWarningDays} days old. Make a backup now."
            : $"Last backup: {_timeZone.Format(last)}";
    }
}
