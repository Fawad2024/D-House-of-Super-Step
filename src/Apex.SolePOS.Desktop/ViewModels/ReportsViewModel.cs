using System.Globalization;
using System.IO;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record ReportChoice(StockReportKind Kind, string Name, string Description)
{
    public override string ToString() => Name;
}

/// <summary>
/// Stock reports: choose a report, a location (and for the movement history a period), show it in a grid and save it
/// to Excel. Reports with money are offered only to people who may see purchase costs.
/// </summary>
public sealed partial class ReportsViewModel : PageViewModel
{
    private readonly StockReportService _reports;
    private readonly StockService _stock;
    private readonly DialogService _dialogs;
    private readonly DateTime _today;

    public ReportsViewModel(StockReportService reports, StockService stock, CurrentSession session, DialogService dialogs, TimeProvider timeProvider,
        DisplayTimeZone timeZone)
    {
        _reports = reports;
        _stock = stock;
        _dialogs = dialogs;
        var canSeeCost = session.HasPermission(Permissions.DashboardPurchaseCosts);
        CanExport = session.HasPermission(Permissions.DataExport);
        Reports = [.. StockReportService.Catalog.Where(c => canSeeCost || !StockReportService.NeedsCost(c.Kind)).Select(c => new ReportChoice(c.Kind, c.Name, c.Description))];
        _report = Reports[0];
        _today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
        _toText = _today.ToString(DateFormat, CultureInfo.InvariantCulture);
        _fromText = _today.AddDays(-30).ToString(DateFormat, CultureInfo.InvariantCulture);
    }

    public override string Title => "Reports";
    public override string Subtitle => "Stock reports for this branch. Sales and profit are on the Accounts page.";

    public bool CanExport { get; }
    public IReadOnlyList<ReportChoice> Reports { get; }
    public System.Collections.ObjectModel.ObservableCollection<WarehouseOption> Locations { get; } = [];

    [ObservableProperty] private ReportChoice _report;
    [ObservableProperty] private WarehouseOption? _location;
    public const string DateFormat = "dd-MM-yyyy";
    private static readonly string[] DateFormats = ["d-M-yyyy", "d/M/yyyy", "d.M.yyyy", "yyyy-M-d", "d MMM yyyy", "d-MMM-yyyy"];

    [ObservableProperty] private string? _fromText;
    [ObservableProperty] private string? _toText;
    [ObservableProperty] private string? _search;

    /// <summary>The report on screen (the view builds its columns).</summary>
    [ObservableProperty] private ReportTable? _table;

    [ObservableProperty] private string? _tableNote;

    public bool NeedsPeriod => Report.Kind == StockReportKind.Movements;
    public bool UsesLocation => Report.Kind != StockReportKind.Reconciliation;
    public bool HasTable => Table is not null;

    partial void OnReportChanged(ReportChoice value)
    {
        OnPropertyChanged(nameof(NeedsPeriod));
        OnPropertyChanged(nameof(UsesLocation));
        Table = null;
        TableNote = null;
    }

    partial void OnTableChanged(ReportTable? value) => OnPropertyChanged(nameof(HasTable));

    public override async Task LoadAsync()
    {
        if (Locations.Count > 0)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var all = new WarehouseOption(Guid.Empty, "All locations", false);
            Locations.Add(all);
            foreach (var warehouse in await _stock.GetWarehousesAsync())
            {
                Locations.Add(warehouse);
            }

            Location = all;
        });
    }

    private StockReportQuery Query()
    {
        DateOnly? from = null, to = null;
        if (NeedsPeriod)
        {
            from = ParseDate(FromText, "From");
            to = ParseDate(ToText, "To");
            if (from > to)
            {
                throw new AppValidationException("The From date must be on or before the To date.");
            }
        }

        return new StockReportQuery(Report.Kind, Location is { } l && l.Id != Guid.Empty ? l.Id : null, from, to, Search?.Trim());
    }

    private static DateOnly ParseDate(string? text, string field) =>
        DateOnly.TryParseExact(text?.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new AppValidationException($"Type the {field} date as day-month-year, for example 01-12-2026.");

    [RelayCommand]
    private Task ShowAsync() => RunAsync(async () =>
    {
        var table = await _reports.RunAsync(Query());
        Table = table;
        TableNote = string.Join("  ", new[]
        {
            table.Subtitle,
            $"{table.Rows.Count:N0} row{(table.Rows.Count == 1 ? string.Empty : "s")}.",
            TotalsText(table),
            table.Note,
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
    });

    /// <summary>"Totals: Available 1,240 · Value Rs 2,450,000.00" from the report's totals row.</summary>
    private static string? TotalsText(ReportTable table)
    {
        if (table.Totals is not { } totals)
        {
            return null;
        }

        var parts = new List<string>();
        for (var i = 0; i < Math.Min(totals.Length, table.Columns.Count); i++)
        {
            var text = totals[i] switch
            {
                null => null,
                decimal d when table.Columns[i].Kind is ReportColumnKind.Money or ReportColumnKind.UnitCost => Amounts.Format(d),
                int n => n.ToString("#,##0", CultureInfo.InvariantCulture),
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                var other => other.ToString(),
            };
            if (!string.IsNullOrWhiteSpace(text) && i > 0)
            {
                parts.Add($"{table.Columns[i].Name} {text}");
            }
        }

        return parts.Count == 0 ? null : "Totals: " + string.Join(" · ", parts) + ".";
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        StockReportQuery query;
        try
        {
            query = Query();
        }
        catch (AppValidationException ex)
        {
            ErrorMessage = ex.Message;
            return;
        }

        var name = $"{Report.Name} {_today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx".Replace('/', '-');
        var path = _dialogs.PickSpreadsheetToSave($"Save the {Report.Name.ToLowerInvariant()} report", name);
        if (path is null)
        {
            return;
        }

        if (await RunAsync(async () =>
            {
                await using var file = File.Create(path);
                await _reports.ExportAsync(query, file);
            }, $"Report saved to {Path.GetFileName(path)}."))
        {
            if (_dialogs.Confirm("Open the file now?", $"{Path.GetFileName(path)} is saved in {Path.GetDirectoryName(path)}.", "Open", "Not now"))
            {
                try
                {
                    DialogService.OpenFile(path);
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    ErrorMessage = "The file could not be opened. Is Excel (or another spreadsheet program) installed?";
                }
            }
        }
    }
}
