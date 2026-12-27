using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Desktop.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>A bill of today, e.g. "03:42 PM", "DH-000125", "2 pieces", "Rs 7,000".</summary>
public sealed record RecentSaleRow(string Time, string Number, string Pieces, string Total);

/// <summary>Today's sales by time: a column for every hour and the newest bills. The page brings it up to date every minute.</summary>
public sealed partial class DashboardViewModel
{
    private SalesByTime? _today;
    private bool _updatingToday;

    public ObservableCollection<RecentSaleRow> LatestSales { get; } = [];

    [ObservableProperty] private TrendCard? _hours;
    [ObservableProperty] private string _hoursText = string.Empty;
    [ObservableProperty] private string _updatedText = string.Empty;
    [ObservableProperty] private bool _hasToday;
    [ObservableProperty] private bool _hasSoldToday;

    /// <summary>
    /// Reads today's sales again without disturbing the person: no busy sign, and when it does not work the last figures
    /// stay with their time. The other figures are read again only when something was sold or returned.
    /// </summary>
    public async Task UpdateTodayAsync()
    {
        if (_today is not { } shown || _updatingToday || IsBusy || !SeesArticleSales)
        {
            return;
        }

        _updatingToday = true;
        try
        {
            var branch = Branch?.Value;
            var (today, figures) = await Task.Run(async () =>
            {
                var latest = await dashboard.GetSalesByTimeAsync(branch);
                var same = (latest.Date, latest.Bills, latest.Returns) == (shown.Date, shown.Bills, shown.Returns);
                return (latest, same ? null : await dashboard.GetOwnerFiguresAsync(branch));
            });
            if (branch != Branch?.Value || !ReferenceEquals(shown, _today))
            {
                return; // the page was read again meanwhile
            }

            ShowToday(today);
            if (figures is not null)
            {
                ShowFigures(figures);
            }
        }
        catch (Exception ex)
        {
            Log.Information(ex, "Today's sales could not be brought up to date");
        }
        finally
        {
            _updatingToday = false;
        }
    }

    private void ShowToday(SalesByTime? today)
    {
        _today = today;
        HasToday = today is not null;
        LatestSales.Clear();
        if (today is null)
        {
            Hours = null;
            return;
        }

        foreach (var sale in today.Latest)
        {
            LatestSales.Add(new RecentSaleRow(timeZone.Format(sale.AtUtc, "hh:mm tt"), sale.Number, Count(sale.Pieces, "piece"), TillMath.Rs(sale.Total)));
        }

        HasSoldToday = LatestSales.Count > 0;
        UpdatedText = $"Updated at {timeZone.Format(timeProvider.GetUtcNow().UtcDateTime, "hh:mm tt")}";
        HoursText = today.Bills == 0 && today.Returns == 0
            ? "Nothing sold yet today."
            : $"{TillMath.Rs(today.Sales)} on {Count(today.Bills, "bill")}{(today.Returns > 0 ? $", less {Count(today.Returns, "return")}" : string.Empty)}. After discounts, without sales tax.";
        var best = today.Hours.MaxBy(h => h.Sales);
        Hours = new TrendCard("Today's sales by time",
            [.. today.Hours.Select(h => new ChartPoint(Clock(h.Hour), $"{Clock(h.Hour)} to {Clock(h.Hour + 1)}, {Count(h.Bills, "bill")}", h.Sales))], "Sales")
        {
            Summary = $"Today's sales by time. {HoursText}{(best is { Sales: > 0 } b ? $" Best hour: {Clock(b.Hour)} to {Clock(b.Hour + 1)}, {TillMath.Rs(b.Sales)}." : string.Empty)}",
        };

        static string Clock(int hour) => new TimeOnly(hour % 24, 0).ToString("h tt", CultureInfo.InvariantCulture);

        static string Count(int count, string one) => $"{count.ToString("N0", CultureInfo.InvariantCulture)} {one}{(count == 1 ? string.Empty : "s")}";
    }
}
