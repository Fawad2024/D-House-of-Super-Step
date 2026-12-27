using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Dashboard;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>The dates, columns and scales behind the dashboard's charts.</summary>
public sealed class DashboardRulesTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    [Fact]
    public void Each_period_has_its_first_and_last_day_also_across_months_and_years()
    {
        var today = D(2027, 1, 3);
        (DateOnly, DateOnly) Range(DashboardPeriod period) => DashboardPeriods.Range(period, today);
        Assert.Equal((today, today), Range(DashboardPeriod.Today));
        Assert.Equal((D(2027, 1, 2), D(2027, 1, 2)), Range(DashboardPeriod.Yesterday));
        Assert.Equal((D(2026, 12, 28), today), Range(DashboardPeriod.LastSevenDays));
        Assert.Equal((D(2027, 1, 1), today), Range(DashboardPeriod.ThisMonth));
        Assert.Equal((D(2026, 12, 1), D(2026, 12, 31)), Range(DashboardPeriod.LastMonth));
        Assert.Equal((D(2027, 1, 1), today), Range(DashboardPeriod.ThisYear));
        Assert.Equal((D(2026, 2, 1), D(2026, 2, 28)), DashboardPeriods.Range(DashboardPeriod.Custom, today, D(2026, 2, 1), D(2026, 2, 28)));

        // A whole leap year fits; a day more, a wrong order or a missing day does not.
        Assert.Equal((D(2028, 1, 1), D(2028, 12, 31)), DashboardPeriods.Check(D(2028, 1, 1), D(2028, 12, 31)));
        Assert.Throws<AppValidationException>(() => DashboardPeriods.Check(D(2028, 1, 1), D(2029, 1, 1)));
        Assert.Throws<AppValidationException>(() => DashboardPeriods.Check(D(2028, 1, 2), D(2028, 1, 1)));
        Assert.Throws<AppValidationException>(() => DashboardPeriods.Range(DashboardPeriod.Custom, today, null, today));
    }

    [Fact]
    public void Days_weeks_and_months_end_with_the_period_without_gaps_or_overlaps()
    {
        foreach (var (from, to) in new[] { (D(2026, 12, 20), D(2026, 12, 20)), (D(2026, 1, 1), D(2026, 12, 31)), (D(2027, 1, 1), D(2027, 1, 3)), (D(2028, 2, 1), D(2028, 2, 29)) })
        {
            var weeks = DashboardAnalysisService.Buckets.Weeks(from, to);
            Assert.All(weeks, w => Assert.Equal(DayOfWeek.Monday, w.Start.DayOfWeek));
            foreach (var buckets in new[] { DashboardAnalysisService.Buckets.Days(from, to), weeks, DashboardAnalysisService.Buckets.Months(from, to) })
            {
                Assert.Equal(to, buckets[^1].End);
                Assert.All(buckets.Zip(buckets.Skip(1)), pair => Assert.Equal(pair.First.End.AddDays(1), pair.Second.Start));
            }

            Assert.True(weeks[0].Start <= from);
            Assert.True(DashboardAnalysisService.Buckets.Months(from, to)[0].Start <= from);
        }

        Assert.Equal(14, DashboardAnalysisService.Buckets.Days(D(2026, 12, 20), D(2026, 12, 20)).Count);
        Assert.Equal(62, DashboardAnalysisService.Buckets.Days(D(2026, 1, 1), D(2026, 12, 31)).Count);
        Assert.Equal(12, DashboardAnalysisService.Buckets.Months(D(2026, 1, 1), D(2026, 12, 31)).Count);
    }

    [Fact]
    public void A_long_ranking_keeps_its_total_by_adding_up_the_rest()
    {
        var few = DashboardAnalysisService.WithOthers([new("B", null, 1, 10m), new("A", null, 2, 30m)]);
        Assert.Equal(["A", "B"], few.Select(i => i.Name));

        List<RankedItem> many = [.. Enumerable.Range(1, 12).Select(i => new RankedItem($"Item {i}", null, i, i * 100m))];
        var shown = DashboardAnalysisService.WithOthers(many);
        Assert.Equal((8, "Item 12", "Others (5)"), (shown.Count, shown[0].Name, shown[^1].Name));
        Assert.Equal((many.Sum(i => i.Amount), many.Sum(i => i.Count)), (shown.Sum(i => i.Amount), shown.Sum(i => i.Count)));
    }

    [Theory]
    [InlineData(0, 0, "0 1k")]
    [InlineData(0, 63_000, "0 20k 40k 60k 80k")]
    [InlineData(-4_000, 26_000, "-10k 0 10k 20k 30k")]
    [InlineData(-500, -20, "-600 -400 -200 0")]
    [InlineData(0, 2_400_000, "0 1M 2M 3M")]
    [InlineData(0, 0.4, "0 1")]
    public void The_amount_axis_has_round_steps_and_always_shows_zero(double smallest, double largest, string expected)
    {
        var ticks = ChartScale.Ticks((decimal)smallest, (decimal)largest);
        Assert.Equal(expected, string.Join(' ', ticks.Select(ChartScale.Compact)));
        Assert.True(ticks[0] <= (decimal)smallest && ticks[^1] >= (decimal)largest);
    }

    [Theory]
    [InlineData(new int[0], 15, 8, 15)]
    [InlineData(new[] { 10, 14 }, 20, 10, 20)] // from the first sale until now
    [InlineData(new[] { 14 }, 15, 8, 15)]
    [InlineData(new[] { 1 }, 2, 0, 7)] // just after midnight there is nothing earlier
    [InlineData(new[] { 23 }, 23, 16, 23)]
    public void The_hours_of_today_run_from_the_first_sale_until_now(int[] used, int now, int first, int last) =>
        Assert.Equal((first, last), SalesByTime.Span(used, now));
}
