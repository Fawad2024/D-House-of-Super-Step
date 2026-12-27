using System.Globalization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Catalog;

namespace Apex.SolePOS.Application.Dashboard;

public enum DashboardPeriod
{
    Today = 0,
    Yesterday = 1,
    LastSevenDays = 2,
    ThisMonth = 3,
    LastMonth = 4,
    ThisYear = 5,
    Custom = 6,
}

/// <summary>The dates behind each choice of the dashboard's period filter (Pakistan time).</summary>
public static class DashboardPeriods
{
    public const int MaxDays = 366;

    /// <summary>The first and last day; a period that still runs ends today. <paramref name="from"/> and <paramref name="to"/> are for a custom period.</summary>
    public static (DateOnly From, DateOnly To) Range(DashboardPeriod period, DateOnly today, DateOnly? from = null, DateOnly? to = null)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        return period switch
        {
            DashboardPeriod.Today => (today, today),
            DashboardPeriod.Yesterday => (today.AddDays(-1), today.AddDays(-1)),
            DashboardPeriod.LastSevenDays => (today.AddDays(-6), today),
            DashboardPeriod.ThisMonth => (month, today),
            DashboardPeriod.LastMonth => (month.AddMonths(-1), month.AddDays(-1)),
            DashboardPeriod.ThisYear => (new DateOnly(today.Year, 1, 1), today),
            _ => Check(from ?? throw new AppValidationException("Choose the first day."), to ?? throw new AppValidationException("Choose the last day.")),
        };
    }

    public static (DateOnly From, DateOnly To) Check(DateOnly from, DateOnly to)
    {
        if (to < from)
        {
            throw new AppValidationException("The last day must be on or after the first day.");
        }

        return to.DayNumber - from.DayNumber < MaxDays ? (from, to) : throw new AppValidationException("Choose a period of at most one year.");
    }
}

public sealed record DashboardBranch(Guid Id, string Name);

/// <param name="BranchId">One branch, or null for every branch the person works in.</param>
public sealed record DashboardFilter(DateOnly From, DateOnly To, Guid? BranchId = null);

/// <summary>One bar or dot of the charts over time. A figure is null when the person may not see it.</summary>
public sealed record TrendPoint(DateOnly Start, DateOnly End, string Label, decimal? Sales, decimal? GrossProfit, decimal? Expenses, decimal? NetProfit)
{
    public string Period => Start == End ? Day(Start) : $"{Day(Start)} to {Day(End)}";

    private static string Day(DateOnly date) => date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
}

/// <summary>
/// The same figures by day, by week (from Monday) and by month. They end with the chosen period; when it is short they
/// begin earlier, so there is something to compare with.
/// </summary>
public sealed record DashboardTrend(IReadOnlyList<TrendPoint> Days, IReadOnlyList<TrendPoint> Weeks, IReadOnlyList<TrendPoint> Months);

/// <summary>One bar of a ranking.</summary>
/// <param name="Count">Pieces sold, or payments or bills, whatever the ranking counts; null when it only has money.</param>
public sealed record RankedItem(string Name, string? Detail, int? Count, decimal Amount);

/// <summary>An article with what it did in the period.</summary>
public sealed record ArticleHighlight(Guid ProductId, string ArticleNumber, string Name, string Text);

/// <summary>One article of the analysis. Sales are for the period; stock and advice are for now.</summary>
/// <param name="Sold">Pieces sold less returned; null when the person may not see sales.</param>
/// <param name="MissingSizes">Sizes that sold well lately and are finished.</param>
/// <param name="ReorderPieces">How many to order, by the same rule as the Stock page.</param>
public sealed record ArticleRow(Guid ProductId, string ArticleNumber, string Name, StockUnit Unit, int? Sold, decimal? Sales, decimal? GrossProfit, string? DemandedSize,
    int? Available, string? MissingSizes, int ReorderPieces, string? Reorder);

/// <summary>What the charts and the article analysis show for a period. Anything the person may not see is null or empty.</summary>
public sealed record DashboardAnalysis(DateOnly From, DateOnly To)
{
    public decimal? Sales { get; init; }
    public decimal? GrossProfit { get; init; }
    public decimal? Expenses { get; init; }
    public decimal? NetProfit { get; init; }
    public int? Pieces { get; init; }
    public DashboardTrend? Trend { get; init; }
    public IReadOnlyList<RankedItem> ExpenseBreakdown { get; init; } = [];
    public IReadOnlyList<RankedItem> BestArticles { get; init; } = [];
    public IReadOnlyList<RankedItem> Sizes { get; init; } = [];
    public IReadOnlyList<RankedItem> Colours { get; init; } = [];
    public IReadOnlyList<RankedItem> Categories { get; init; } = [];
    public IReadOnlyList<RankedItem> Brands { get; init; } = [];
    public IReadOnlyList<RankedItem> Payments { get; init; } = [];
    public IReadOnlyList<RankedItem> Employees { get; init; } = [];

    /// <summary>The article on the most bills.</summary>
    public ArticleHighlight? MostFrequent { get; init; }
    public ArticleHighlight? HighestProfit { get; init; }

    /// <summary>The slow-moving article with the most pieces in stock.</summary>
    public ArticleHighlight? SlowMoving { get; init; }

    /// <summary>The articles worth a look: best sellers first, then those to reorder, then the biggest stock.</summary>
    public IReadOnlyList<ArticleRow> Articles { get; init; } = [];

    /// <summary>How many articles there were before the list was cut.</summary>
    public int ArticleCount { get; init; }
}

public enum DashboardAlertKind
{
    BackupFailed = 0,
    BackupMissing = 1,
    CashDifference = 2,
    SupplierPaymentDue = 3,
    CustomerOverdue = 4,
    OutOfStock = 5,
    LowStock = 6,
    SlowMoving = 7,
    ExpensesWaiting = 8,
}

/// <param name="IsUrgent">True for what has already gone wrong, false for what needs attention soon.</param>
/// <param name="Module">The page where it can be dealt with.</param>
public sealed record DashboardAlert(DashboardAlertKind Kind, bool IsUrgent, string Title, string Detail, string Module);

/// <summary>One hour of the day.</summary>
/// <param name="Hour">0 to 23, in the shop's time.</param>
/// <param name="Sales">After discounts, less what was returned in this hour, without sales tax.</param>
public sealed record HourSales(int Hour, decimal Sales, int Bills);

/// <summary>A bill of today with its time.</summary>
/// <param name="Total">The total printed on the receipt.</param>
public sealed record RecentSale(string Number, DateTime AtUtc, int Pieces, decimal Total);

/// <summary>Today's sales by time. The hours add up to today's sales figure.</summary>
/// <param name="Latest">The newest bills, newest first.</param>
public sealed record SalesByTime(DateOnly Date, IReadOnlyList<HourSales> Hours, IReadOnlyList<RecentSale> Latest, int Bills, int Returns)
{
    /// <summary>The chart shows at least this many hours.</summary>
    public const int MinimumHours = 8;

    public decimal Sales => Hours.Sum(h => h.Sales);

    /// <summary>The first and last hour of the chart: from the first sale until now, and earlier (or later) when that is short.</summary>
    public static (int First, int Last) Span(IReadOnlyCollection<int> used, int now)
    {
        var last = Math.Max(now, used.Count == 0 ? now : used.Max());
        var first = Math.Max(0, Math.Min(used.Count == 0 ? now : Math.Min(now, used.Min()), last - MinimumHours + 1));
        return (first, Math.Max(last, first + MinimumHours - 1));
    }
}

/// <summary>What a cashier sold today. Never cost or profit.</summary>
public sealed record CashierFigures(int Bills, int Pieces, decimal Sales, int Returns, decimal Returned, bool WholeShop)
{
    public decimal Net => Sales - Returned;
}
