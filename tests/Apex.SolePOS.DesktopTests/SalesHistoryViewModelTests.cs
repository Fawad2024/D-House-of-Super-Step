using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Sales history.</summary>
public sealed class SalesHistoryViewModelTests
{
    [Fact]
    public Task Sales_are_found_printed_again_and_shared() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<SalesHistoryViewModel>();
        Assert.Equal(3, page.Sales.Count);
        Assert.True(page.ShowsProfit);
        page.Search = page.Sales.First(s => s.Item.Total == 5_000m).Item.Number;
        await Press(page, page.ReloadCommand);
        Assert.Equal(5_000m, Assert.Single(page.Sales).Item.Total);
        Assert.Contains("1002", Assert.Single(page.Lines).Text + page.Lines[0].Detail);
        await Press(page, page.ReprintCommand);
        Assert.Single(Outside.Windows);
        await Press(page, page.ShareCommand);
        Assert.True(page.Share.IsOpen);
    });

    [Fact]
    public Task A_cashier_sees_no_profit() => Shop.Run(async shop =>
    {
        await shop.SellAsync("1001");
        var page = await shop.OpenAsync<SalesHistoryViewModel>();
        Assert.Single(page.Sales); // only the cashier's own sale of today
        Assert.False(page.ShowsProfit);
        Assert.DoesNotContain("profit", page.Summary);
        Assert.Empty(page.DetailProfit);
    }, Cashier);
}
