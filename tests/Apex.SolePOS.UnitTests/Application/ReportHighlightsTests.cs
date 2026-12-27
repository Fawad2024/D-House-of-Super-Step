using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Reports;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>The main figures and the chart of a report say exactly what its table says.</summary>
public sealed class ReportHighlightsTests
{
    private static readonly ReportTable Articles = new("Article-wise sales", "December",
        [
            new("Article"), new("Name"), new("Sold", ReportColumnKind.Number), new("Returned", ReportColumnKind.Number), new("Sales", ReportColumnKind.Money),
            new("Returns", ReportColumnKind.Money), new("Net sales", ReportColumnKind.Money), new("Share", ReportColumnKind.Percent), new("Cost of goods sold", ReportColumnKind.Money),
            new("Gross profit", ReportColumnKind.Money),
        ],
        [
            ["1001", "Heel", 1, 0, 100m, 0m, 100m, 25m, 60m, 40m],
            ["1002", null, 3, 0, 300m, 0m, 300m, 75m, 200m, 100m],
            ["1003", "Given back", 0, 1, 0m, 0m, 0m, 0m, 0m, 0m],
        ],
        ["3 lines", null, 4, 1, 400m, 0m, 400m, 100m, 260m, 140m], null);

    [Fact]
    public void A_wide_list_shows_the_pieces_and_the_last_four_amounts()
    {
        Assert.Equal([("Sold", 4m), ("Returns", 0m), ("Net sales", 400m), ("Cost of goods sold", 260m), ("Gross profit", 140m)],
            ReportHighlights.Figures(Articles).Select(f => (f.Name, f.Value)));
        Assert.Empty(ReportHighlights.Figures(Articles with { Rows = [] }));
        Assert.Empty(ReportHighlights.Figures(Articles with { Totals = null }));
    }

    [Fact]
    public void A_statement_shows_its_last_bold_lines_and_not_the_period_before()
    {
        var statement = new ReportTable("Profit and loss", "December", [new("What"), new("Amount", ReportColumnKind.Money), new("Period before", ReportColumnKind.Money)],
            [["Gross sales", 500m, 9m], ["Net revenue", 400m, 9m], ["Expenses", null, 9m], ["Net profit", -20m, 9m]], null, null, [1, 2, 3]);

        Assert.Equal([("Net revenue", 400m), ("Net profit", -20m)], ReportHighlights.Figures(statement).Select(f => (f.Name, f.Value)));
    }

    [Fact]
    public void A_ranking_has_the_largest_first_and_says_how_many_are_left_out()
    {
        var chart = ReportHighlights.Chart(ReportId.ArticleSales, Articles)!;
        Assert.Equal(("Net sales", false, 0), (chart.Measure, chart.OverTime, chart.More));
        Assert.Equal([new ReportBar("1002", "", 300m), new ReportBar("1001", "Heel", 100m)], chart.Bars);

        var many = Articles with { Rows = [.. Enumerable.Range(1, 20).Select(i => (object?[])[$"{i}", "x", 1, 0, 1m, 0m, (decimal)i, 5m, 0m, 0m])] };
        var cut = ReportHighlights.Chart(ReportId.ArticleSales, many)!;
        Assert.Equal((ReportHighlights.MaxBars, 8, 20m), (cut.Bars.Count, cut.More, cut.Bars[0].Value));
    }

    [Fact]
    public void Time_keeps_its_order_and_lists_of_documents_have_no_chart()
    {
        var days = new ReportTable("Daily sales", "December", [new("Day"), new("Net sales", ReportColumnKind.Money)], [["Mon", 5m], ["Tue", 0m], ["Wed", 9m]], ["Total", 14m], null);
        Assert.Equal([5m, 0m, 9m], ReportHighlights.Chart(ReportId.DailySales, days)!.Bars.Select(b => b.Value));
        Assert.Null(ReportHighlights.Chart(ReportId.InvoiceSales, days));
        Assert.Null(ReportHighlights.Chart(ReportId.DailySales, days with { Rows = [["Mon", 5m]] }));
    }
}
