using System.Globalization;
using Apex.SolePOS.Application.Inventory;

namespace Apex.SolePOS.Application.Reports;

/// <summary>One of the main figures of a report: a total of the table, or a bold line of a statement.</summary>
public sealed record ReportFigure(string Name, ReportColumnKind Kind, decimal Value);

/// <summary>One bar of a report's chart.</summary>
public sealed record ReportBar(string Name, string? Detail, decimal Value);

/// <summary>A report as a chart: over time (every row, in order) or as a ranking (the largest first).</summary>
/// <param name="More">How many rows of a ranking are not drawn.</param>
public sealed record ReportChart(string Measure, ReportColumnKind Kind, bool OverTime, IReadOnlyList<ReportBar> Bars, int More);

/// <summary>
/// What is shown above and instead of the table of a report. Nothing is calculated here: the figures are the totals of the
/// report itself and the chart draws one of its columns, so they can never say something else than the table.
/// </summary>
public static class ReportHighlights
{
    public const int MaxFigures = 5;
    public const int MaxBars = 12;

    /// <summary>The reports that make sense as a chart, with the column that is drawn.</summary>
    public static IReadOnlyDictionary<ReportId, (string Column, bool OverTime)> Charts { get; } = new Dictionary<ReportId, (string, bool)>
    {
        [ReportId.DailySales] = ("Net sales", true),
        [ReportId.WeeklySales] = ("Net sales", true),
        [ReportId.MonthlySales] = ("Net sales", true),
        [ReportId.AnnualSales] = ("Net sales", true),
        [ReportId.ArticleSales] = ("Net sales", false),
        [ReportId.ProductSales] = ("Net sales", false),
        [ReportId.SizeSales] = ("Net sales", false),
        [ReportId.ColourSales] = ("Net sales", false),
        [ReportId.CategorySales] = ("Net sales", false),
        [ReportId.BrandSales] = ("Net sales", false),
        [ReportId.CashierSales] = ("Net sales", false),
        [ReportId.EmployeeSales] = ("Net sales", false),
        [ReportId.PaymentMethods] = ("Net", false),
        [ReportId.FastMovingStock] = ("Pieces sold", false),
        [ReportId.ArticlePurchases] = ("Net cost", false),
        [ReportId.SupplierPurchases] = ("Net bought", false),
        [ReportId.SupplierPayable] = ("Balance", false),
        [ReportId.CustomerAgeing] = ("Owed", false),
        [ReportId.MonthlyExpenses] = ("Amount", true),
        [ReportId.ExpenseCategories] = ("Amount", false),
        [ReportId.ExpensePaymentMethods] = ("Net", false),
        [ReportId.DailyGrossProfit] = ("Gross profit", true),
        [ReportId.ArticleGrossProfit] = ("Gross profit", false),
        [ReportId.CategoryGrossProfit] = ("Gross profit", false),
    };

    /// <summary>The totals of a list (at most five: the pieces or bills first, then the amounts at the end of the row), or the last bold lines of a statement.</summary>
    public static IReadOnlyList<ReportFigure> Figures(ReportTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.BoldRows is { Count: > 0 } bold)
        {
            var lines = bold.Where(i => i >= 0 && i < table.Rows.Count).Select(i => Line(table, table.Rows[i])).OfType<ReportFigure>().ToList();
            return lines.Count <= MaxFigures ? lines : lines[^MaxFigures..];
        }

        if (table.Totals is not { } totals || table.Rows.Count == 0)
        {
            return [];
        }

        // The shares always add up to 100 %, so their total says nothing.
        var figures = table.Columns.Select((c, i) => IsAmount(c.Kind) && c.Name != "Share" && Number(totals[i]) is { } value ? new ReportFigure(c.Name, c.Kind, value) : null)
            .OfType<ReportFigure>().ToList();
        if (figures.Count <= MaxFigures)
        {
            return figures;
        }

        var money = figures.Where(f => f.Kind != ReportColumnKind.Number).ToList();
        var count = figures.FirstOrDefault(f => f.Kind == ReportColumnKind.Number);
        var room = MaxFigures - (count is null ? 0 : 1);
        IEnumerable<ReportFigure> last = money.Count >= room ? money.Skip(money.Count - room) : figures.Where(f => f != count).TakeLast(room);
        return count is null ? [.. last] : [count, .. last];
    }

    /// <summary>The chart of a report, or null when a chart would not help (lists of documents, statements, a single row).</summary>
    /// <param name="table">The report before it is sorted or grouped.</param>
    public static ReportChart? Chart(ReportId id, ReportTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (!Charts.TryGetValue(id, out var chart) || table.Rows.Count < 2)
        {
            return null;
        }

        var column = table.Columns.ToList().FindIndex(c => c.Name == chart.Column);
        if (column < 0)
        {
            return null;
        }

        // The name is the first column, with the other words at the start of the row (article, name, colour, size) beside it.
        var words = table.Columns.Skip(1).TakeWhile(c => c.Kind == ReportColumnKind.Text).Count();
        var bars = table.Rows.Select(r => new ReportBar(Name(r[0]), chart.OverTime ? null : string.Join(" · ", r.Skip(1).Take(words).OfType<string>().Where(t => t.Length > 0)),
            Number(r[column]) ?? 0m)).ToList();
        if (chart.OverTime)
        {
            return new ReportChart(chart.Column, table.Columns[column].Kind, true, bars, 0);
        }

        var ranked = bars.Where(b => b.Value != 0m).OrderByDescending(b => b.Value).ToList();
        return ranked.Count == 0 ? null : new ReportChart(chart.Column, table.Columns[column].Kind, false, [.. ranked.Take(MaxBars)], Math.Max(0, ranked.Count - MaxBars));
    }

    private static bool IsAmount(ReportColumnKind kind) => kind is ReportColumnKind.Number or ReportColumnKind.Money or ReportColumnKind.Percent;

    private static string Name(object? value) => value is DateOnly or DateTime
        ? ((IFormattable)value).ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)
        : value?.ToString()?.Trim() is { Length: > 0 } text ? text : "Not set";

    private static decimal? Number(object? value) => value switch
    {
        decimal d => d,
        int i => i,
        long l => l,
        _ => null,
    };

    /// <summary>A bold line with its last amount of money; headings without an amount are no figures.</summary>
    private static ReportFigure? Line(ReportTable table, object?[] row)
    {
        var name = row[0] as string;
        for (var c = table.Columns.Count - 1; c > 0 && !string.IsNullOrWhiteSpace(name); c--)
        {
            // The comparison with another period is not this report's figure.
            if (table.Columns[c].Kind == ReportColumnKind.Money && table.Columns[c].Name is not ("Period before" or "Change") && Number(row[c]) is { } value)
            {
                return new ReportFigure(name.Trim(), ReportColumnKind.Money, value);
            }
        }

        return null;
    }
}
