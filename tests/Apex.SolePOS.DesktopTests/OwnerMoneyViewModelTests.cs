using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Money the owner takes out or puts in.</summary>
public sealed class OwnerMoneyViewModelTests
{
    [Fact]
    public Task Owner_money_is_recorded_and_reversed() => Shop.Run(async shop =>
    {
        var page = shop.Get<OwnerMoneyViewModel>();
        await page.LoadAsync();
        Assert.Contains("amount in rupees", await Refused(page, page.SaveCommand));
        page.IsTakenOut = true;
        page.AmountText = "5000";
        page.Description = "For home";
        page.Option = page.Options.First(o => o.CashSource is null);
        page.Reference = "MOCK-4";
        await Press(page, page.SaveCommand);
        await Press(page, page.ShowCommand);
        page.SelectedItem = Assert.Single(page.Items);
        Assert.Contains("why", await Refused(page, page.ReverseCommand));
        page.ReverseReason = "Wrong amount";
        await Press(page, page.ReverseCommand);
        Assert.Equal(2, page.Items.Count);
    });
}
