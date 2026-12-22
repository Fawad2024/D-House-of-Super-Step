using System.Collections.ObjectModel;
using System.ComponentModel;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Employees;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Employees;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>One person on the attendance sheet, as it is being marked.</summary>
public sealed partial class SheetRow : ObservableObject
{
    public static IReadOnlyList<Option<AttendanceStatus?>> Choices { get; } =
        [new(null, "Not marked"), .. Enum.GetValues<AttendanceStatus>().Select(s => new Option<AttendanceStatus?>(s, EmployeeText.Of(s)))];

    private readonly string _original;

    public SheetRow(AttendanceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Row = row;
        _status = Choices.First(c => c.Value == row.Status);
        (_checkIn, _checkOut, _notes) = (EmployeeForm.Time(row.CheckIn), EmployeeForm.Time(row.CheckOut), row.Notes ?? string.Empty);
        _original = State;
    }

    public AttendanceRow Row { get; }
    public string Detail => Row.Leave is { } leave ? $"{Row.Code}  ·  {leave} recorded" : Row.Code;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTimes))]
    private Option<AttendanceStatus?> _status;

    [ObservableProperty] private string _checkIn;
    [ObservableProperty] private string _checkOut;
    [ObservableProperty] private string _notes;

    public bool HasTimes => Status?.Value is AttendanceStatus.Present or AttendanceStatus.HalfDay;

    private string State => string.Join('|', Status?.Value, CheckIn, CheckOut, Notes);
    public bool IsChanged => State != _original;

    public AttendanceInput ToInput()
    {
        if (!EmployeeForm.TryTime(CheckIn, out var checkIn) || !EmployeeForm.TryTime(CheckOut, out var checkOut))
        {
            throw new AppValidationException($"{Row.FullName}: type times like 9:30 am or 21:30.");
        }

        return new AttendanceInput(Row.EmployeeId, Status?.Value, checkIn, checkOut, Notes);
    }
}

public sealed record LeaveRow(LeaveItem Item, bool CanCancel)
{
    public string KindText => EmployeeText.Of(Item.Kind);
    public string DaysText => Item.Days == 1 ? EmployeeForm.Day(Item.FirstDay) : $"{EmployeeForm.Day(Item.FirstDay)} to {EmployeeForm.Day(Item.LastDay)} ({Item.Days} days)";
}

/// <summary>The Attendance tab: mark a day on one sheet, and record leave ahead or afterwards.</summary>
public sealed partial class AttendanceViewModel : AccountsTabViewModel
{
    private readonly IEmployeeService _employees;
    private readonly DialogService _dialogs;
    private bool _changing;
    private DateOnly _shownDay;
    private Guid _shownBranch;

    public AttendanceViewModel(IEmployeeService employees, DialogService dialogs, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        (_employees, _dialogs) = (employees, dialogs);
        _day = Today;
        (_leaveFrom, _leaveTo) = (Today, Today);
        _leaveKind = LeaveKinds[0];
    }

    public ObservableCollection<SheetRow> Rows { get; } = [];
    public ObservableCollection<NamedOption> Branches { get; } = [];
    public ObservableCollection<LeaveRow> Leaves { get; } = [];
    public ObservableCollection<NamedOption> People { get; } = [];
    public IReadOnlyList<Option<LeaveKind>> LeaveKinds { get; } = [.. Enum.GetValues<LeaveKind>().Select(k => new Option<LeaveKind>(k, EmployeeText.Of(k)))];

    [ObservableProperty] private bool _canMark;
    [ObservableProperty] private bool _hasBranches;
    [ObservableProperty] private NamedOption? _branch;
    [ObservableProperty] private DateTime? _day;
    [ObservableProperty] private string _heading = string.Empty;
    [ObservableProperty] private string _summary = string.Empty;

    [ObservableProperty] private NamedOption? _leavePerson;
    [ObservableProperty] private Option<LeaveKind> _leaveKind;
    [ObservableProperty] private DateTime? _leaveFrom;
    [ObservableProperty] private DateTime? _leaveTo;
    [ObservableProperty] private string _leaveReason = string.Empty;

    public override bool HasUnsavedChanges => Rows.Any(r => r.IsChanged);

    partial void OnDayChanged(DateTime? value) => _ = ReopenAsync();

    partial void OnBranchChanged(NamedOption? value) => _ = ReopenAsync();

    private Task ReopenAsync()
    {
        if (_changing || Branch is null || Day is null)
        {
            return Task.CompletedTask;
        }

        if (HasUnsavedChanges && !_dialogs.Confirm("Leave this day without saving?", "The marks you changed are not saved yet.", "Leave without saving", destructive: true))
        {
            _changing = true;
            (Day, Branch) = (_shownDay.ToDateTime(TimeOnly.MinValue), Branches.FirstOrDefault(b => b.Id == _shownBranch));
            _changing = false;
            return Task.CompletedTask;
        }

        return RunAsync(() => ReadSheetAsync(keep: false));
    }

    protected override async Task ReadAsync()
    {
        var desk = await _employees.GetDeskAsync();
        CanMark = desk.CanMarkAttendance;
        _changing = true;
        var chosen = Branch?.Id ?? desk.BranchId;
        if (!desk.Branches.SequenceEqual(Branches))
        {
            EmployeeForm.Fill(Branches, desk.Branches);
        }

        Branch = Branches.FirstOrDefault(b => b.Id == chosen) ?? Branches.FirstOrDefault();
        HasBranches = Branches.Count > 1;
        _changing = false;
        await ReadSheetAsync(keep: true);
    }

    private async Task ReadSheetAsync(bool keep)
    {
        if (Branch is not { } branch)
        {
            return;
        }

        var day = DayOf(Day);
        if (!(keep && HasUnsavedChanges))
        {
            var sheet = await _employees.GetSheetAsync(branch.Id, day);
            foreach (var row in Rows)
            {
                row.PropertyChanged -= OnRowChanged;
            }

            EmployeeForm.Fill(Rows, sheet.Rows.Select(r => new SheetRow(r)));
            foreach (var row in Rows)
            {
                row.PropertyChanged += OnRowChanged;
            }

            (_shownDay, _shownBranch) = (day, branch.Id);
            Heading = day.ToString("dddd, d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
            Count();
            var person = LeavePerson?.Id;
            EmployeeForm.Fill(People, sheet.Rows.Select(r => new NamedOption(r.EmployeeId, $"{r.FullName} ({r.Code})")));
            LeavePerson = People.FirstOrDefault(p => p.Id == person);
        }

        EmployeeForm.Fill(Leaves, (await _employees.GetLeavesAsync(branch.Id, DateOnly.FromDateTime(Today).AddDays(-EmployeeService.AttendanceDaysBack))).Select(l => new LeaveRow(l, CanMark)));
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e) => Count();

    private void Count()
    {
        var parts = Rows.Where(r => r.Status?.Value is not null).GroupBy(r => r.Status.Name).Select(g => $"{g.Count()} {g.Key.ToLowerInvariant()}").ToList();
        var open = Rows.Count(r => r.Status?.Value is null && r.Row.Leave is null);
        Summary = Rows.Count == 0 ? string.Empty : string.Join(" · ", open > 0 ? parts.Append($"{open} not marked") : parts);
    }

    /// <summary>Marks everybody who is not marked and has no leave as present.</summary>
    [RelayCommand]
    private void AllPresent()
    {
        foreach (var row in Rows.Where(r => r.Status?.Value is null && r.Row.Leave is null))
        {
            row.Status = SheetRow.Choices.First(c => c.Value == AttendanceStatus.Present);
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var saved = 0;
        if (await RunAsync(async () =>
            {
                saved = await _employees.SaveSheetAsync(_shownBranch, _shownDay, [.. Rows.Where(r => r.IsChanged).Select(r => r.ToInput())]);
                await ReadSheetAsync(keep: false);
            }))
        {
            StatusMessage = saved == 0 ? "Nothing was changed." : $"Attendance of {EmployeeForm.Day(_shownDay)} is saved.";
        }
    }

    [RelayCommand]
    private async Task AddLeaveAsync()
    {
        var name = LeavePerson?.Name;
        if (await RunAsync(async () =>
            {
                await _employees.AddLeaveAsync(LeavePerson?.Id ?? throw new AppValidationException("Choose who is on leave."), DayOf(LeaveFrom), DayOf(LeaveTo), LeaveKind.Value, LeaveReason);
                await ReadSheetAsync(keep: true);
            }, $"Leave of {name} is recorded."))
        {
            LeaveReason = string.Empty;
        }
    }

    [RelayCommand]
    private async Task CancelLeaveAsync(LeaveRow? row)
    {
        if (row is not null && _dialogs.Confirm("Cancel this leave?", $"{row.Item.Employee}: {row.KindText}, {row.DaysText}.", "Cancel the leave", "Keep it", destructive: true))
        {
            await RunAsync(async () =>
            {
                await _employees.CancelLeaveAsync(row.Item.Id);
                await ReadSheetAsync(keep: true);
            }, "The leave is cancelled.");
        }
    }
}
