using System.Collections.ObjectModel;
using System.IO;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Employees;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>The Reports tab of the Employees page, on the screen and in Excel.</summary>
public sealed partial class EmployeeReportsViewModel : AccountsTabViewModel
{
    private static readonly Option<Guid?> Everyone = new(null, "Everyone");
    private readonly IEmployeeReportService _reports;
    private readonly IEmployeeService _employees;
    private readonly DialogService _dialogs;
    private bool _changing;

    public EmployeeReportsViewModel(IEmployeeReportService reports, IEmployeeService employees, DialogService dialogs, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        (_reports, _employees, _dialogs) = (reports, employees, dialogs);
        CanExport = session.HasPermission(Permissions.DataExport);
        var seesPay = session.HasPermission(Permissions.AccountsViewSalaries);
        Reports = [.. EmployeeReportService.Catalog.Where(r => seesPay || !r.NeedsSalaries)];
        _report = Reports[0];
        (_from, _to) = (new DateTime(Today.Year, Today.Month, 1), Today);
    }

    public IReadOnlyList<EmployeeReportInfo> Reports { get; }
    public ObservableCollection<Option<Guid?>> People { get; } = [];
    public bool CanExport { get; }

    [ObservableProperty] private EmployeeReportInfo _report;
    [ObservableProperty] private Option<Guid?>? _person;
    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTable), nameof(Heading))]
    private ReportTable? _table;

    [ObservableProperty] private string? _note;

    public bool HasTable => Table is { Rows.Count: > 0 };
    public string Heading => Table is { } t ? $"{t.Title} · {t.Subtitle}" : string.Empty;

    partial void OnReportChanged(EmployeeReportInfo value) => Reload();

    partial void OnPersonChanged(Option<Guid?>? value) => Reload();

    private void Reload()
    {
        if (!_changing && People.Count > 0)
        {
            _ = ShowAsync();
        }
    }

    protected override async Task ReadAsync()
    {
        await ReadPeopleAsync();
        var info = Report;
        var table = await _reports.RunAsync(info.Kind, DayOf(From), DayOf(To), Person?.Value);
        if (Report == info) // otherwise another report was chosen meanwhile
        {
            (Table, Note) = (table, table.Rows.Count > 0 ? table.Note : "There is nothing to show for these days.");
        }
    }

    private async Task ReadPeopleAsync()
    {
        List<Option<Guid?>> options = [Everyone, .. (await _employees.GetListAsync(includeLeft: true)).Select(e => new Option<Guid?>(e.Id, $"{e.FullName} ({e.Code})"))];
        if (options.SequenceEqual(People))
        {
            return;
        }

        var chosen = Person?.Value;
        _changing = true;
        EmployeeForm.Fill(People, options);
        Person = People.FirstOrDefault(o => o.Value == chosen) ?? Everyone;
        _changing = false;
    }

    [RelayCommand]
    private Task ShowAsync() => RunAsync(ReadAsync);

    [RelayCommand]
    private async Task ExportAsync()
    {
        using var buffer = new MemoryStream();
        if (!await RunAsync(() => _reports.ExportAsync(Report.Kind, DayOf(From), DayOf(To), Person?.Value, buffer))
            || _dialogs.PickSpreadsheetToSave("Save the report", $"{Report.Name} {To:yyyy-MM-dd}.xlsx") is not { } path)
        {
            return;
        }

        await RunAsync(() => File.WriteAllBytesAsync(path, buffer.ToArray()), $"Saved to {path}");
    }
}
