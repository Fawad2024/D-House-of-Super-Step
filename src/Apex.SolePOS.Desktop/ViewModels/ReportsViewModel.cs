using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Controls;
using Apex.SolePOS.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>A report in the list on the left, under its category.</summary>
public sealed record ReportEntry(ReportDefinition Definition)
{
    public string Category => ReportCatalog.NameOf(Definition.Category);
    public string Name => Definition.Name;
    public string Description => Definition.Description;

    public override string ToString() => Name;
}

public enum ReportDates
{
    Today = 0,
    Yesterday = 1,
    ThisWeek = 2,
    LastSevenDays = 3,
    ThisMonth = 4,
    LastMonth = 5,
    ThisYear = 6,
    LastYear = 7,
    Custom = 8,
}

/// <summary>
/// The Reports page: every report the person may open, in simple categories. Choose a report, its dates and filters and
/// press Show; its main figures stand above the table, and many reports can also be seen as a chart. Then search, sort,
/// group and page through it, and save it to Excel, CSV or PDF, preview it or print it on A4. What is saved or printed is exactly the table on the screen, with the same totals.
/// </summary>
public sealed partial class ReportsViewModel : PageViewModel
{
    public const int PageSize = 100;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly ReportOption Everything = new(Guid.Empty, "All");

    private readonly IReportCenterService _reports;
    private readonly IBusinessProfileService _business;
    private readonly DialogService _dialogs;
    private readonly DateOnly _today;
    private readonly List<ReportEntry> _all;
    private ReportResult? _result;
    private ReportBranding? _branding;
    private bool _loaded;
    private bool _quiet;

    public ReportsViewModel(IReportCenterService reports, IBusinessProfileService business, DialogService dialogs, TimeProvider timeProvider, DisplayTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(timeZone);
        (_reports, _business, _dialogs) = (reports, business, dialogs);
        _today = DateOnly.FromDateTime(timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime));
        _all = [.. reports.GetCatalog().Select(d => new ReportEntry(d))];
        CanExport = reports.CanExport;
        Catalog = new ObservableCollection<ReportEntry>(_all);
        CategoryChoices = [new(null, $"All categories ({_all.Count})"), .. _all.GroupBy(e => e.Category).Select(g => new Choice<string?>(g.Key, $"{g.Key} ({g.Count()})"))];
        _inCategory = CategoryChoices[0];
        _dates = DateChoices[4];
        (_from, _to, _day) = (AsDate(new DateOnly(_today.Year, _today.Month, 1)), AsDate(_today), AsDate(_today));
        _report = _listed = _all.FirstOrDefault();
    }

    public override string Title => "Reports";
    public override string Subtitle => "Sales, stock, purchases, customers, expenses, accounts and administration in one place.";

    public bool CanExport { get; }
    public bool HasReports => _all.Count > 0;

    public ObservableCollection<ReportEntry> Catalog { get; }
    public ObservableCollection<ReportOption> Branches { get; } = [];
    public ObservableCollection<ReportOption> Categories { get; } = [];
    public ObservableCollection<ReportOption> Locations { get; } = [];
    public ObservableCollection<ReportOption> Parties { get; } = [];
    public ObservableCollection<Choice<int>> GroupColumns { get; } = [];
    public ObservableCollection<Choice<int>> SortColumns { get; } = [];

    public IReadOnlyList<Choice<ReportDates>> DateChoices { get; } =
    [
        new(ReportDates.Today, "Today"),
        new(ReportDates.Yesterday, "Yesterday"),
        new(ReportDates.ThisWeek, "This week"),
        new(ReportDates.LastSevenDays, "Last 7 days"),
        new(ReportDates.ThisMonth, "This month"),
        new(ReportDates.LastMonth, "Last month"),
        new(ReportDates.ThisYear, "This year"),
        new(ReportDates.LastYear, "Last year"),
        new(ReportDates.Custom, "Choose dates"),
    ];

    /// <summary>The categories the person has reports in, to shorten the list on the left.</summary>
    public IReadOnlyList<Choice<string?>> CategoryChoices { get; }

    [ObservableProperty] private Choice<string?> _inCategory;
    [ObservableProperty] private string? _findReport;

    /// <summary>The report marked in the list; none while the open report is not among those found.</summary>
    [ObservableProperty] private ReportEntry? _listed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRange), nameof(NeedsDay), nameof(NeedsMonthOrYear), nameof(DayLabel), nameof(NeedsDates), nameof(UsesBranch), nameof(UsesArticle),
        nameof(UsesCategory), nameof(UsesLocation), nameof(UsesParty), nameof(PartyLabel), nameof(PeriodHint))]
    private ReportEntry? _report;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsDates))]
    private Choice<ReportDates> _dates;

    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;
    [ObservableProperty] private DateTime? _day;
    [ObservableProperty] private ReportOption? _branch;
    [ObservableProperty] private ReportOption? _category;
    [ObservableProperty] private ReportOption? _location;
    [ObservableProperty] private ReportOption? _party;
    [ObservableProperty] private string? _article;

    /// <summary>The words typed to find rows in the report on the screen.</summary>
    [ObservableProperty] private string? _search;

    [ObservableProperty] private Choice<int>? _groupBy;
    /// <summary>The column and direction: twice the column, plus one for largest (or newest, or Z) first; -1 as the report comes.</summary>
    [ObservableProperty] private Choice<int>? _sortBy;

    public int SortColumn => SortBy is { Value: >= 0 } sort ? sort.Value / 2 : -1;

    public bool SortDescending => SortBy is { Value: >= 0 } sort && sort.Value % 2 == 1;

    /// <summary>The whole report as it is shown (searched, sorted, grouped): what is saved and printed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTable), nameof(IsEmpty), nameof(PageCount), nameof(PageText), nameof(CanPage), nameof(IsTableVisible), nameof(IsChartVisible))]
    private ReportTable? _shown;

    /// <summary>The rows of the current page, with the totals of all rows.</summary>
    [ObservableProperty] private ReportTable? _pageTable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand), nameof(NextPageCommand))]
    private int _page = 1;

    [ObservableProperty] private string? _heading;
    [ObservableProperty] private string? _periodLine;
    [ObservableProperty] private string? _details;
    [ObservableProperty] private string? _note;

    /// <summary>The main figures: totals of the rows shown, or the bold lines of a statement.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFigures))]
    private IReadOnlyList<FigureCard> _figures = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChart), nameof(IsTableVisible), nameof(IsChartVisible), nameof(ChartTitle), nameof(ChartPoints), nameof(ChartRows), nameof(ChartName),
        nameof(IsChartOverTime), nameof(CanShape))]
    private ReportChart? _chart;

    /// <summary>The person asked for the chart instead of the table.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTableVisible), nameof(IsChartVisible), nameof(CanShape))]
    private bool _showChart;

    public bool HasFigures => Figures.Count > 0;
    public bool CanChart => Chart is not null;
    public bool IsChartVisible => HasTable && ShowChart && CanChart;
    public bool IsTableVisible => HasTable && !IsChartVisible;
    public bool IsChartOverTime => Chart is { OverTime: true };
    public string ChartName => Chart?.Measure ?? string.Empty;

    public string ChartTitle => Chart switch
    {
        null => string.Empty,
        { OverTime: true } chart => chart.Measure + " over time",
        { More: > 0 } chart => $"{chart.Measure}: the largest {chart.Bars.Count}, {chart.More.ToString("N0", Invariant)} more in the table",
        { } chart => chart.Measure + ", largest first",
    };

    public IReadOnlyList<ChartPoint>? ChartPoints => Chart is { OverTime: true } chart ? [.. chart.Bars.Select(b => new ChartPoint(b.Name, b.Name, b.Value))] : null;

    public IReadOnlyList<RankingRow>? ChartRows
    {
        get
        {
            if (Chart is not { OverTime: false } chart)
            {
                return null;
            }

            var longest = Math.Max(1m, chart.Bars.Max(b => b.Value));
            return [.. chart.Bars.Select(b => new RankingRow(b.Name, b.Detail, (double)(Math.Max(0m, b.Value) / longest), ReportTableColumns.TextOf(chart.Kind, b.Value), null))];
        }
    }

    public bool NeedsRange => Report?.Definition.Period == ReportPeriod.Range;
    public bool NeedsDates => NeedsRange && Dates.Value == ReportDates.Custom;
    public bool NeedsDay => Report?.Definition.Period is ReportPeriod.AsOf or ReportPeriod.Month or ReportPeriod.Year or ReportPeriod.FinancialYear;
    public bool NeedsMonthOrYear => Report?.Definition.Period is ReportPeriod.Month or ReportPeriod.Year or ReportPeriod.FinancialYear;

    public string DayLabel => Report?.Definition.Period switch
    {
        ReportPeriod.Month => "Month (any day in it)",
        ReportPeriod.Year => "Year (any day in it)",
        ReportPeriod.FinancialYear => "Financial year (any day in it)",
        _ => "At the end of",
    };

    public string? PeriodHint => Report?.Definition.Period == ReportPeriod.Now ? "Shows how things are now." : null;

    public bool UsesBranch => Has(ReportFilters.Branch) && Branches.Count > 2;
    public bool UsesArticle => Has(ReportFilters.Article);
    public bool UsesCategory => Has(ReportFilters.Category);
    public bool UsesLocation => Has(ReportFilters.Location) && Locations.Count > 2;
    public bool UsesParty => Has(ReportFilters.Customer) || Has(ReportFilters.Account);
    public string PartyLabel => Has(ReportFilters.Account) ? "Account" : "Customer";

    public bool HasTable => Shown is not null;
    public bool CanShape => SortColumns.Count > 1 && !IsChartVisible; // a chart has its own order
    public bool IsEmpty => Shown is { Rows.Count: 0 };
    public int PageCount => Shown is null ? 1 : ReportShaping.PageCount(Shown, PageSize);
    public bool CanPage => PageCount > 1;

    public string PageText => Shown is not { } shown
        ? string.Empty
        : $"Page {Page} of {PageCount} · {shown.Rows.Count.ToString("N0", Invariant)} {(shown.Rows.Count == 1 ? "row" : "rows")}";

    private bool Has(ReportFilters filter) => Report?.Definition.Has(filter) == true;

    private static DateTime AsDate(DateOnly date) => date.ToDateTime(TimeOnly.MinValue);

    public override async Task LoadAsync()
    {
        if (_loaded || _all.Count == 0)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var choices = await _reports.GetChoicesAsync();
            Fill(Branches, choices.Branches, "All branches");
            Fill(Categories, choices.Categories, "All categories");
            Fill(Locations, choices.Locations, "All locations");
            (Branch, Category, Location) = (Branches[0], Categories[0], Locations[0]);
            var profile = await _business.GetAsync();
            _branding = new ReportBranding(string.IsNullOrWhiteSpace(profile?.BusinessName) ? ReportBranding.DefaultShopName : profile.BusinessName,
                string.IsNullOrWhiteSpace(profile?.Address) ? ReportBranding.DefaultShopAddress : profile.Address, ReportBranding.DeveloperLines);
            _loaded = true;
            OnPropertyChanged(nameof(UsesBranch));
            OnPropertyChanged(nameof(UsesLocation));
            await LoadPartiesAsync();
        });
    }

    private static void Fill(ObservableCollection<ReportOption> target, IEnumerable<ReportOption> options, string all)
    {
        target.Clear();
        target.Add(Everything with { Name = all });
        foreach (var option in options)
        {
            target.Add(option);
        }
    }

    partial void OnFindReportChanged(string? value) => FillCatalog();

    partial void OnInCategoryChanged(Choice<string?> value) => FillCatalog();

    /// <summary>The open report stays on the screen while the list is searched.</summary>
    partial void OnListedChanged(ReportEntry? value)
    {
        if (value is not null)
        {
            Report = value;
        }
    }

    private void FillCatalog()
    {
        var words = (FindReport ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Catalog.Clear();
        foreach (var entry in _all.Where(e => (InCategory?.Value is not { } category || e.Category == category) && words.All(w => $"{e.Category} {e.Name} {e.Description}".Contains(w, StringComparison.OrdinalIgnoreCase))))
        {
            Catalog.Add(entry);
        }

        Listed = Report is { } open && Catalog.Contains(open) ? open : null;
    }

    partial void OnReportChanged(ReportEntry? value)
    {
        Clear();
        Listed = value is not null && Catalog.Contains(value) ? value : null;
        if (_loaded)
        {
            _ = RunAsync(LoadPartiesAsync);
        }
    }

    private async Task LoadPartiesAsync()
    {
        Parties.Clear();
        Party = null;
        if (Report is null || !UsesParty)
        {
            return;
        }

        if (Has(ReportFilters.ChoiceOptional))
        {
            Parties.Add(Everything with { Name = "All customers" });
        }

        foreach (var option in await _reports.GetPartiesAsync(Report.Definition.Id))
        {
            Parties.Add(option);
        }

        Party = Has(ReportFilters.ChoiceOptional) ? Parties[0] : null;
    }

    partial void OnDatesChanged(Choice<ReportDates> value)
    {
        if (value.Value != ReportDates.Custom)
        {
            var (from, to) = Range(value.Value, _today);
            (From, To) = (AsDate(from), AsDate(to));
        }
    }

    /// <summary>The days of a quick choice; weeks start on Monday.</summary>
    internal static (DateOnly From, DateOnly To) Range(ReportDates dates, DateOnly today) => dates switch
    {
        ReportDates.Today => (today, today),
        ReportDates.Yesterday => (today.AddDays(-1), today.AddDays(-1)),
        ReportDates.ThisWeek => (today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), today),
        ReportDates.LastSevenDays => (today.AddDays(-6), today),
        ReportDates.ThisMonth => (new DateOnly(today.Year, today.Month, 1), today),
        ReportDates.LastMonth => (new DateOnly(today.Year, today.Month, 1).AddMonths(-1), new DateOnly(today.Year, today.Month, 1).AddDays(-1)),
        ReportDates.ThisYear => (new DateOnly(today.Year, 1, 1), today),
        ReportDates.LastYear => (new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31)),
        _ => (today, today),
    };

    private ReportRequest Request()
    {
        var definition = Report!.Definition;
        var from = DateOnly.FromDateTime(From ?? AsDate(_today));
        var to = DateOnly.FromDateTime(To ?? AsDate(_today));
        if (NeedsDay)
        {
            var day = DateOnly.FromDateTime(Day ?? throw new AppValidationException("Choose the day."));
            (from, to) = (day, day);
        }

        return new ReportRequest(definition.Id, from, to, Picked(Branch), UsesArticle ? Article : null, UsesCategory ? Picked(Category) : null, Picked(Party), Picked(Location));

        static Guid? Picked(ReportOption? option) => option is null || option.Id == Guid.Empty ? null : option.Id;
    }

    [RelayCommand]
    private Task ShowAsync() => Report is null ? Task.CompletedTask : RunAsync(async () =>
    {
        if (UsesParty && !Has(ReportFilters.ChoiceOptional) && Party is null)
        {
            throw new AppValidationException($"Choose the {PartyLabel.ToLowerInvariant()}.");
        }

        _result = await _reports.RunAsync(Request());
        Heading = _result.Table.Title;
        PeriodLine = _result.PeriodText;
        Details = string.Join(" · ", new[] { _branding?.ShopName, _result.FilterText, $"Generated by {_result.GeneratedBy} on {_result.GeneratedAtText}" }.OfType<string>());
        FillColumns(_result.Table);
        OnPropertyChanged(nameof(CanShape));
        _quiet = true;
        (Search, SortBy, GroupBy) = (null, SortColumns[0], GroupColumns[0]);
        _quiet = false;
        Reshape();
    });

    private void FillColumns(ReportTable table)
    {
        GroupColumns.Clear();
        SortColumns.Clear();
        GroupColumns.Add(new Choice<int>(-1, "No groups"));
        SortColumns.Add(new Choice<int>(-1, "Report order"));
        var statement = table.BoldRows is { Count: > 0 }; // a statement keeps its order and its groups
        for (var c = 0; c < table.Columns.Count && !statement; c++)
        {
            var (up, down) = table.Columns[c].Kind switch
            {
                ReportColumnKind.Text => ("A to Z", "Z to A"),
                ReportColumnKind.Date or ReportColumnKind.DateTime => ("oldest first", "newest first"),
                _ => ("smallest first", "largest first"),
            };
            SortColumns.Add(new Choice<int>(2 * c, $"{table.Columns[c].Name}, {up}"));
            SortColumns.Add(new Choice<int>((2 * c) + 1, $"{table.Columns[c].Name}, {down}"));
            if (table.Columns[c].Kind is ReportColumnKind.Text or ReportColumnKind.Date)
            {
                GroupColumns.Add(new Choice<int>(c, "Group by " + table.Columns[c].Name.ToLowerInvariant()));
            }
        }
    }

    partial void OnSearchChanged(string? value) => Reshape();

    partial void OnGroupByChanged(Choice<int>? value) => Reshape();

    partial void OnSortByChanged(Choice<int>? value) => Reshape();

    /// <summary>Sorts by a column: first ascending, then descending (a click on the column heading).</summary>
    public void SortByColumn(int column)
    {
        var descending = SortColumn == column && !SortDescending;
        SortBy = SortColumns.FirstOrDefault(c => c.Value == (2 * column) + (descending ? 1 : 0));
    }

    private void Reshape()
    {
        if (_result is null || _quiet)
        {
            return;
        }

        var table = ReportShaping.Search(_result.Table, Search);
        Chart = ReportHighlights.Chart(_result.Definition.Id, table);
        Figures = [.. ReportHighlights.Figures(table).Select(Card)];
        if (SortColumn >= 0)
        {
            table = ReportShaping.Sort(table, SortColumn, SortDescending);
        }

        if (GroupBy is { Value: >= 0 } group)
        {
            table = ReportShaping.Group(table, group.Value);
        }

        Shown = table;
        Note = table switch
        {
            { Rows.Count: 0 } when _result.Table.Rows.Count == 0 => string.Join(" ", new[] { "There is nothing to show for these days.", table.Note }.OfType<string>()),
            { Rows.Count: 0 } => "No row has these words. Clear the search to see the whole report.",
            _ => table.Note,
        };
        Page = 1;
        ShowPage();
    }

    private static FigureCard Card(ReportFigure figure)
    {
        var text = ReportTableColumns.TextOf(figure.Kind, figure.Value);
        return new FigureCard(figure.Name, figure.Kind == ReportColumnKind.Money ? "Rs " + text : text, figure.Value < 0, $"{figure.Name}: the same figure as in the report below.");
    }

    private void ShowPage()
    {
        if (Shown is not { } shown)
        {
            PageTable = null;
            return;
        }

        Page = Math.Clamp(Page, 1, PageCount);
        var first = (Page - 1) * PageSize;
        var bold = shown.BoldRows?.Where(i => i >= first && i < first + PageSize).Select(i => i - first).ToList();
        PageTable = shown with { Rows = ReportShaping.Page(shown, Page, PageSize), BoldRows = bold };
    }

    private bool CanGoBack() => Page > 1;

    private bool CanGoOn() => Page < PageCount;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void PreviousPage()
    {
        Page--;
        ShowPage();
    }

    [RelayCommand(CanExecute = nameof(CanGoOn))]
    private void NextPage()
    {
        Page++;
        ShowPage();
    }

    private void Clear()
    {
        _result = null;
        Shown = null;
        PageTable = null;
        (Heading, PeriodLine, Details, Note) = (null, null, null, null);
        (Figures, Chart) = ([], null);
        GroupColumns.Clear();
        SortColumns.Clear();
        ErrorMessage = null;
        StatusMessage = null;
    }

    // ------------------------------------------------------------------ files and paper

    private string FileName(string extension) =>
        $"{_result!.Table.Title} {_today.ToString("yyyy-MM-dd", Invariant)}.{extension}".Replace('/', '-').Replace(':', '-');

    private ReportBranding Branding => _branding ?? new ReportBranding(ReportBranding.DefaultShopName, ReportBranding.DefaultShopAddress, ReportBranding.DeveloperLines);

    private static ImageSource? Logo => System.Windows.Application.Current?.TryFindResource(LogoResources.OfficialLogoKey) as ImageSource;

    [RelayCommand]
    private Task SaveExcelAsync() => SaveAsync(ReportFileFormat.Excel);

    [RelayCommand]
    private Task SaveCsvAsync() => SaveAsync(ReportFileFormat.Csv);

    [RelayCommand]
    private Task SavePdfAsync() => SaveAsync(ReportFileFormat.Pdf);

    private async Task SaveAsync(ReportFileFormat format)
    {
        if (_result is not { } result || Shown is not { } shown)
        {
            return;
        }

        ReportPages? pages = null;
        if (format == ReportFileFormat.Pdf && !await RunAsync(() =>
            {
                pages = new ReportPages(result, shown, Branding, Logo);
                return Task.CompletedTask;
            }))
        {
            return;
        }

        var title = $"Save the {result.Table.Title.ToLowerInvariant()} report";
        var path = format switch
        {
            ReportFileFormat.Excel => _dialogs.PickSpreadsheetToSave(title, FileName("xlsx")),
            ReportFileFormat.Csv => _dialogs.PickCsvToSave(title, FileName("csv")),
            _ => _dialogs.PickPdfToSave(title, FileName("pdf")),
        };
        if (path is null)
        {
            return;
        }

        var saved = await RunAsync(async () =>
        {
            if (format == ReportFileFormat.Pdf)
            {
                await _reports.AuthorizeFileAsync(result, format, shown.Rows.Count);
                var bytes = PdfFiles.Document(pages!);
                await File.WriteAllBytesAsync(path, bytes);
                return;
            }

            await using var file = File.Create(path);
            await _reports.ExportAsync(result, shown, format, file, Branding);
        }, $"Report saved to {Path.GetFileName(path)}.");
        if (saved && _dialogs.Confirm("Open the file now?", $"{Path.GetFileName(path)} is saved in {Path.GetDirectoryName(path)}.", "Open", "Not now"))
        {
            try
            {
                DialogService.OpenFile(path);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ErrorMessage = "The file could not be opened. Is a program for this kind of file installed?";
            }
        }
    }

    [RelayCommand]
    private async Task PreviewAsync()
    {
        if (_result is not { } result || Shown is not { } shown)
        {
            return;
        }

        ReportPages? pages = null;
        if (await RunAsync(() =>
            {
                pages = new ReportPages(result, shown, Branding, Logo);
                return Task.CompletedTask;
            }))
        {
            _dialogs.ShowPrintPreview(new PrintPreview(result.Table.Title, () => pages!, pages!.Landscape ? PrintPaper.A4Sideways : PrintPaper.A4)
            {
                CanSavePdf = CanExport,
                SavePdf = SavePdfAsync,
                AfterPrint = () => RunAsync(() => _reports.RecordPrintAsync(result, shown.Rows.Count), $"{result.Table.Title} sent to the printer."),
            });
        }
    }
}
