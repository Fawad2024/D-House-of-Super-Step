using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Employees;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// The Employees page. Commission rules and pay show only to people who may see salaries; the services check it again, so a
/// hidden tab is only a convenience.
/// </summary>
public sealed partial class EmployeesViewModel(CurrentSession session, StaffViewModel staff, AttendanceViewModel attendance, SalesTargetsViewModel targets, CommissionRulesViewModel rules,
    PayViewModel pay, EmployeeReportsViewModel reports) : PageViewModel
{
    public const int StaffTab = 0;
    public const int AttendanceTab = 1;
    public const int TargetsTab = 2;
    public const int RulesTab = 3;
    public const int PayTab = 4;
    public const int ReportsTab = 5;

    public override string Title => "Employees";
    public override string Subtitle => SeesPay ? "Staff, attendance, targets, salaries and commission" : "Staff, attendance and sales targets";
    public override bool HasUnsavedChanges => Staff.HasUnsavedChanges || Attendance.HasUnsavedChanges || Rules.HasUnsavedChanges;

    public bool SeesPay { get; } = session.HasPermission(Permissions.AccountsViewSalaries);

    public StaffViewModel Staff { get; } = staff;
    public AttendanceViewModel Attendance { get; } = attendance;
    public SalesTargetsViewModel Targets { get; } = targets;
    public CommissionRulesViewModel Rules { get; } = rules;
    public PayViewModel Pay { get; } = pay;
    public EmployeeReportsViewModel Reports { get; } = reports;

    [ObservableProperty] private int _selectedTab;

    partial void OnSelectedTabChanged(int value) => _ = LoadAsync();

    public override Task LoadAsync() => SelectedTab switch
    {
        AttendanceTab => Attendance.LoadAsync(),
        TargetsTab => Targets.LoadAsync(),
        RulesTab => Rules.LoadAsync(),
        PayTab => Pay.LoadAsync(),
        ReportsTab => Reports.LoadAsync(),
        _ => Staff.LoadAsync(),
    };
}

/// <summary>Small helpers of the Employees tabs.</summary>
internal static class EmployeeForm
{
    public static string Month(DateOnly month) => month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    public static string Day(DateOnly day) => day.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);

    /// <summary>Months to choose from, latest first.</summary>
    public static List<Option<DateOnly>> MonthOptions(DateTime today, int ahead, int back)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return [.. Enumerable.Range(-back, back + ahead + 1).Reverse().Select(i => first.AddMonths(i)).Select(m => new Option<DateOnly>(m, Month(m)))];
    }

    /// <summary>An amount that may be left empty.</summary>
    public static decimal Amount(string? text, string name) =>
        string.IsNullOrWhiteSpace(text) ? 0 : Amounts.TryParse(text, out var amount) && amount >= 0 ? amount
            : throw new Application.Common.AppValidationException($"{name}: type an amount in rupees, for example 5000.");

    /// <summary>A time typed like 9, 9:30, 930, 9:30 pm or 21:30.</summary>
    public static bool TryTime(string? text, out TimeOnly? time)
    {
        time = null;
        var value = (text ?? string.Empty).Trim().ToUpperInvariant().Replace('.', ':');
        if (value.Length == 0)
        {
            return true;
        }

        var evening = value.EndsWith("PM", StringComparison.Ordinal);
        var morning = value.EndsWith("AM", StringComparison.Ordinal);
        var digits = (evening || morning ? value[..^2] : value).Trim();
        var parts = digits.Contains(':', StringComparison.Ordinal) ? digits.Split(':') : digits.Length > 2 ? [digits[..^2], digits[^2..]] : [digits, "0"];
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minute) || hour > 23 || minute > 59 || ((evening || morning) && hour is 0 or > 12 && (evening || morning)))
        {
            return false;
        }

        time = new TimeOnly(evening && hour < 12 ? hour + 12 : morning && hour == 12 ? 0 : hour, minute);
        return true;
    }

    public static string Time(TimeOnly? time) => time?.ToString("h:mm tt", CultureInfo.InvariantCulture) ?? string.Empty;

    public static void Fill<T>(ObservableCollection<T> list, IEnumerable<T> items)
    {
        list.Clear();
        foreach (var item in items)
        {
            list.Add(item);
        }
    }
}
