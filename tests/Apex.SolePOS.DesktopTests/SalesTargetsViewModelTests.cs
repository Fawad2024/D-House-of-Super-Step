using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Monthly sales targets.</summary>
public sealed class SalesTargetsViewModelTests
{
    [Fact]
    public Task A_target_is_set() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<SalesTargetsViewModel>();
        page.Selected = page.Rows.First(r => r.Row.FullName == "Sana Mock");
        Assert.Contains("10,500", page.Selected.SalesText);
        page.AmountText = "high";
        await Refused(page, page.SetCommand);
        page.AmountText = "120000";
        await Press(page, page.SetCommand);
        Assert.Contains("120,000", page.Rows.First(r => r.Row.FullName == "Sana Mock").TargetText);
    });
}
