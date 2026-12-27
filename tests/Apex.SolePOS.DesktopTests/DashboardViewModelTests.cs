using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The dashboard.</summary>
public sealed class DashboardViewModelTests
{
    [Fact]
    public Task The_owner_sees_the_figures_of_any_period_and_opens_pages() => Shop.Run(async shop =>
    {
        List<string> opened = [];
        shop.Get<ShellNavigator>().NavigationRequested += (_, key) => opened.Add(key);
        var page = await shop.OpenAsync<DashboardViewModel>();
        Assert.False(page.IsCashierLook);
        Assert.Contains(page.Figures.SelectMany(g => g.Cards), c => c.Value.Contains("15,500")); // 3,500 + 7,000 + 5,000
        foreach (var period in page.Periods)
        {
            page.Period = period;
            await Ui.Settle();
            Assert.Null(page.ErrorMessage);
        }

        page.Period = page.Periods.First(p => p.Value == DashboardPeriod.Custom);
        (page.CustomFrom, page.CustomTo) = (shop.Today.AddDays(-5), shop.Today);
        await Press(page, page.ShowCustomPeriodCommand);
        Assert.True(page.HasAnalysis);
        page.ShowsTable = true;
        await Ui.Settle();
        await Press(page, page.OpenCommand, page.QuickActions[0]);
        await Press(page, page.OpenModuleCommand, ModuleKeys.Reports);
        await Press(page, page.NewSaleCommand);
        await Press(page, page.OpenHeldCommand);
        Assert.Equal([page.QuickActions[0].Module, ModuleKeys.Reports, ModuleKeys.PointOfSale, ModuleKeys.PointOfSale], opened);
    });

    [Fact]
    public Task Todays_sales_by_time_are_brought_up_to_date_while_the_page_is_open() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<DashboardViewModel>();
        Assert.True(page.HasToday);
        var (bills, text) = (page.LatestSales.Count, page.HoursText);
        shop.Clock.Now = shop.Clock.Now.AddMinutes(1);
        await page.UpdateTodayAsync();
        Assert.Equal((bills, text), (page.LatestSales.Count, page.HoursText)); // nothing new

        var sold = await shop.SellAsync("1002");
        await page.UpdateTodayAsync();
        Assert.Null(page.ErrorMessage);
        Assert.NotEqual(text, page.HoursText);
        Assert.Equal((sold.Number, "Rs 5,000"), (page.LatestSales[0].Number, page.LatestSales[0].Total));
        Assert.Contains(page.Hours!.Points, p => p.First >= 5_000m);
        Assert.Contains("Best hour", page.Hours.Summary);
        var today = page.Figures.First(g => g.Title == "Today").Cards.First(c => c.Title == "Sales").Value;
        Assert.StartsWith(today, page.HoursText); // the figure above follows
    });

    [Fact]
    public Task A_cashier_looks_up_a_price_and_sees_no_profit() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<DashboardViewModel>();
        Assert.True(page.IsCashierLook);
        Assert.False(page.CanOpenAccounts);
        Assert.False(page.SeesArticleProfit);
        await page.UpdateTodayAsync();
        Assert.False(page.HasToday); // the shop's sales are not for the till
        Assert.Empty(page.LatestSales);
        Assert.DoesNotContain(page.Figures.SelectMany(g => g.Cards).Concat(page.PeriodFigures).Concat(page.TillFigures),
            c => c.Title.Contains("profit", StringComparison.OrdinalIgnoreCase) || c.Title.Contains("bank", StringComparison.OrdinalIgnoreCase)
                || c.Title.Contains("cost", StringComparison.OrdinalIgnoreCase));
        page.LookupText = "1002";
        await Press(page, page.LookUpCommand);
        page.LookedUp = Assert.Single(page.Found);
        await Ui.Settle();
        Assert.Contains("5,000", page.LookedUp.Price);
        Assert.NotEmpty(page.FoundSizes);
        page.LookupText = "9999";
        await Press(page, page.LookUpCommand);
        Assert.Contains("No article found", page.LookupMessage);
    }, Cashier);
}
