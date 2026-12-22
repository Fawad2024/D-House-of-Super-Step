using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Controls;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public enum TrendStep
{
    Days = 0,
    Weeks = 1,
    Months = 2,
}

/// <summary>A chart over time with one or two series.</summary>
public sealed record TrendCard(string Title, IReadOnlyList<ChartPoint> Points, string FirstName, string SecondName = "", bool IsLine = false)
{
    public bool HasLegend => SecondName.Length > 0;

    /// <summary>What a screen reader says in place of the picture.</summary>
    public string Summary { get; init; } = string.Empty;
}

public sealed record RankingCard(string Title, string Explanation, IReadOnlyList<RankingRow> Rows, string Empty)
{
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>What a screen reader says in place of the picture.</summary>
    public string Summary => $"{Title}: {string.Join(", ", Rows.Select(r => $"{r.Name} {r.Value}"))}";
}

public sealed record HighlightCard(string Title, string Article, string Name, string Text, string Glyph);

public sealed record DashboardArticleRow(ArticleRow Item)
{
    public string SalesText => Item.Sales is { } v ? TillMath.Rs(v) : string.Empty;
    public string ProfitText => Item.GrossProfit is { } v ? TillMath.Rs(v) : string.Empty;
}

/// <summary>The period filter, the charts and the article analysis.</summary>
public sealed partial class DashboardViewModel
{
    private DashboardAnalysis? _analysis;
    private int _request;

    public IReadOnlyList<Choice<DashboardPeriod>> Periods { get; } =
    [
        new(DashboardPeriod.Today, "Today"), new(DashboardPeriod.Yesterday, "Yesterday"), new(DashboardPeriod.LastSevenDays, "Last 7 days"), new(DashboardPeriod.ThisMonth, "This month"),
        new(DashboardPeriod.LastMonth, "Last month"), new(DashboardPeriod.ThisYear, "This year"), new(DashboardPeriod.Custom, "Other dates"),
    ];

    public IReadOnlyList<Choice<TrendStep>> Steps { get; } = [new(TrendStep.Days, "Daily"), new(TrendStep.Weeks, "Weekly"), new(TrendStep.Months, "Monthly")];

    public ObservableCollection<FigureCard> PeriodFigures { get; } = [];
    public ObservableCollection<TrendCard> Trends { get; } = [];
    public ObservableCollection<RankingCard> LeftRankings { get; } = [];
    public ObservableCollection<RankingCard> RightRankings { get; } = [];
    public ObservableCollection<HighlightCard> Highlights { get; } = [];
    public ObservableCollection<DashboardArticleRow> Articles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomPeriod))]
    private Choice<DashboardPeriod>? _period;

    [ObservableProperty] private DateTime? _customFrom;
    [ObservableProperty] private DateTime? _customTo;
    [ObservableProperty] private Choice<TrendStep>? _step;
    [ObservableProperty] private bool _showsTable;
    [ObservableProperty] private ReportTable? _trendTable;
    [ObservableProperty] private string _periodText = string.Empty;
    [ObservableProperty] private string _articlesText = string.Empty;
    [ObservableProperty] private bool _hasAnalysis;
    [ObservableProperty] private bool _hasTrends;
    [ObservableProperty] private bool _hasArticles;

    public bool SeesArticleSales => session.HasPermission(Permissions.DashboardSales);
    public bool SeesArticleProfit => SeesArticleSales && session.HasPermission(Permissions.DashboardGrossProfit);
    public bool IsCustomPeriod => Period?.Value == DashboardPeriod.Custom;

    async partial void OnPeriodChanged(Choice<DashboardPeriod>? value)
    {
        if (_analysis is not { } shown || value is null)
        {
            return;
        }

        if (value.Value != DashboardPeriod.Custom)
        {
            await LoadAnalysisAsync();
            return;
        }

        // Other dates are read when both are chosen and Show is clicked.
        CustomFrom ??= shown.From.ToDateTime(TimeOnly.MinValue);
        CustomTo ??= shown.To.ToDateTime(TimeOnly.MinValue);
    }

    partial void OnStepChanged(Choice<TrendStep>? value) => ShowTrends();

    [RelayCommand]
    private Task ShowCustomPeriodAsync() => LoadAnalysisAsync();

    private async Task LoadAnalysisAsync()
    {
        Period ??= Periods.First(p => p.Value == DashboardPeriod.ThisMonth);
        Step ??= Steps[0];
        var period = Period.Value;
        var request = ++_request;
        DashboardAnalysis? result = null;
        var loaded = await RunAsync(async () =>
        {
            var (from, to) = analysis.Range(period, Day(CustomFrom), Day(CustomTo));
            var filter = new DashboardFilter(from, to, Branch?.Value);
            result = await Task.Run(() => analysis.GetAsync(filter));
        });

        // An answer that comes after the next choice was made is not shown.
        if (loaded && request == _request)
        {
            _analysis = result;
            ShowAnalysis(result!);
        }

        static DateOnly? Day(DateTime? date) => date is { } d ? DateOnly.FromDateTime(d) : null;
    }

    private void ShowAnalysis(DashboardAnalysis a)
    {
        PeriodText = a.From == a.To
            ? a.From.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture)
            : $"{a.From.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)} to {a.To.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)}";
        PeriodFigures.Clear();
        AddFigure("Sales", a.Sales);
        AddFigure("Gross profit", a.GrossProfit);
        AddFigure("Expenses", a.Expenses);
        AddFigure("Net profit", a.NetProfit);
        if (a.Pieces is { } pieces)
        {
            PeriodFigures.Add(new FigureCard("Pieces sold", pieces.ToString("N0", CultureInfo.InvariantCulture), false, "Every kind of goods, less what was brought back."));
        }

        ShowTrends();
        ShowRankings(a);
        ShowArticles(a);
        HasAnalysis = true;

        void AddFigure(string title, decimal? value)
        {
            if (value is { } v)
            {
                PeriodFigures.Add(new FigureCard(title, TillMath.Rs(v), v < 0, $"{title}: {PeriodText}."));
            }
        }
    }

    private void ShowTrends()
    {
        Trends.Clear();
        TrendTable = null;
        HasTrends = false;
        if (_analysis?.Trend is not { } trend)
        {
            return;
        }

        var (points, step) = Step?.Value switch
        {
            TrendStep.Weeks => (trend.Weeks, "Weekly"),
            TrendStep.Months => (trend.Months, "Monthly"),
            _ => (trend.Days, "Daily"),
        };
        Add($"{step} sales", "Sales", p => p.Sales);
        Add($"{step} sales and expenses", "Sales", p => p.Sales, "Expenses", p => p.Expenses);
        Add($"{step} gross profit", "Gross profit", p => p.GrossProfit, isLine: true);
        Add($"{step} net profit", "Net profit", p => p.NetProfit, isLine: true);
        HasTrends = Trends.Count > 0;

        (string Name, Func<TrendPoint, decimal?> Amount)[] columns =
            [("Sales", p => p.Sales), ("Gross profit", p => p.GrossProfit), ("Expenses", p => p.Expenses), ("Net profit", p => p.NetProfit)];
        List<(string Name, Func<TrendPoint, decimal?> Amount)> seen = [.. columns.Where(c => points.Any(p => c.Amount(p) is not null))];
        TrendTable = new ReportTable($"{step} figures", PeriodText, [new ReportColumn("Period"), .. seen.Select(c => new ReportColumn(c.Name, ReportColumnKind.Money))],
            [.. points.Reverse().Select(p => new object?[] { p.Period }.Concat(seen.Select(c => (object?)c.Amount(p))).ToArray())]);

        void Add(string title, string firstName, Func<TrendPoint, decimal?> first, string secondName = "", Func<TrendPoint, decimal?>? second = null, bool isLine = false)
        {
            if (points.Count == 0 || first(points[0]) is null || (second is not null && second(points[0]) is null))
            {
                return; // this person may not see it
            }

            List<ChartPoint> shown = [.. points.Select(p => new ChartPoint(p.Label, p.Period, first(p) ?? 0m, second?.Invoke(p)))];
            var last = shown[^1];
            Trends.Add(new TrendCard(title, shown, firstName, secondName, isLine)
            {
                Summary = $"{title}, {points[0].Period} to {points[^1].Period}. Last: {firstName} {TillMath.Rs(last.First)}"
                    + $"{(last.Second is { } s ? $", {secondName} {TillMath.Rs(s)}" : string.Empty)}.",
            });
        }
    }

    private void ShowRankings(DashboardAnalysis a)
    {
        const string AfterReturns = "Sales after discounts and returns, without sales tax.";
        LeftRankings.Clear();
        RightRankings.Clear();
        if (a.Sales is not null)
        {
            Add("Best-selling articles", "By pieces sold, less returns.", a.BestArticles, byPieces: true);
            Add("Top-selling sizes", "By pieces sold, less returns.", a.Sizes, byPieces: true);
            Add("Top-selling colours", "By pieces sold, less returns.", a.Colours, byPieces: true);
            Add("Sales by category", AfterReturns, a.Categories);
            Add("Sales by brand", AfterReturns, a.Brands);
            Add("How customers paid", "Received on the bills of these days, after change. Money given back for returns is not taken off.", a.Payments, unit: "payment");
        }

        if (a.Expenses is not null)
        {
            Add("Expenses by kind", "Running costs of these days. The cost of sold goods is not an expense.", a.ExpenseBreakdown, empty: "No expenses in these days.");
        }

        if (a.Sales is not null && session.HasPermission(Permissions.EmployeesView))
        {
            Add("Sales by salesperson", "The salesperson chosen on each bill, less what their customers brought back.", a.Employees, empty: "No salesperson was chosen on a bill in these days.");
        }

        void Add(string title, string explanation, IReadOnlyList<RankedItem> items, bool byPieces = false, string unit = "piece", string empty = "Nothing sold in these days.")
        {
            var largest = items.Count == 0 ? 1m : Math.Max(1m, items.Max(Size));
            var total = items.Sum(Size);
            (LeftRankings.Count <= RightRankings.Count ? LeftRankings : RightRankings).Add(new RankingCard(title, explanation,
                [.. items.Select(i => new RankingRow(i.Name, i.Detail, (double)(Math.Max(0m, Size(i)) / largest), byPieces ? $"{i.Count:N0}" : TillMath.Rs(i.Amount), Extra(i)))], empty));

            decimal Size(RankedItem i) => byPieces ? i.Count ?? 0 : i.Amount;

            string Extra(RankedItem i) => byPieces
                ? TillMath.Rs(i.Amount)
                : string.Join(" · ", new[]
                {
                    total > 0 && i.Amount > 0 ? $"{i.Amount / total:0%}" : null,
                    i.Count is { } count ? $"{count:N0} {unit}{(count == 1 ? string.Empty : "s")}" : null,
                }.OfType<string>());
        }
    }

    private void ShowArticles(DashboardAnalysis a)
    {
        Highlights.Clear();
        Add("Most often sold", a.MostFrequent, Icons.Star);
        Add("Highest gross profit", a.HighestProfit, Icons.Bank);
        Add("Slow-moving", a.SlowMoving, Icons.Clock);
        Articles.Clear();
        foreach (var row in a.Articles)
        {
            Articles.Add(new DashboardArticleRow(row));
        }

        HasArticles = Articles.Count > 0;
        var count = a.ArticleCount > a.Articles.Count
            ? $"The first {a.Articles.Count} of {a.ArticleCount:N0} articles"
            : $"{a.ArticleCount:N0} {(a.ArticleCount == 1 ? "article" : "articles")}";
        ArticlesText = $"{count}{(SeesArticleSales ? ", best sellers first" : string.Empty)}. Demanded and missing sizes are judged by the sales of the last {DashboardAnalysisService.DemandDays} days.";

        void Add(string title, ArticleHighlight? highlight, string glyph)
        {
            if (highlight is not null)
            {
                Highlights.Add(new HighlightCard(title, highlight.ArticleNumber, highlight.Name, highlight.Text, glyph));
            }
        }
    }
}
