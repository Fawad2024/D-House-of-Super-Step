using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Loyalty points and membership levels.</summary>
public sealed class LoyaltyViewModelTests
{
    [Fact]
    public Task Rules_and_levels_are_saved_and_old_points_expire() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<LoyaltyViewModel>();
        page.PointsEnabled = true;
        page.RupeesText = "nothing";
        await Refused(page, page.SaveRulesCommand);
        page.RupeesText = "100";
        page.ValueText = "2";
        page.MinimumText = "10";
        page.MonthsText = "12";
        await Press(page, page.SaveRulesCommand);
        await shop.SellAsync("1001", onAccountOf: await shop.CustomerAsync("Ayesha"));
        shop.Clock.Now = shop.Clock.Now.AddMonths(14);
        await shop.SignInAsync(Owner);
        page = await shop.OpenTabAsync<LoyaltyViewModel>();
        await Press(page, page.ExpireCommand);
        Assert.StartsWith("35 expired points of 1 member", page.StatusMessage);

        await Press(page, page.NewLevelCommand);
        await Refused(page, page.SaveLevelCommand);
        page.LevelName = "Mock Platinum";
        page.LevelPoints = "9000";
        page.LevelDiscount = "7";
        page.LevelMultiplier = "2";
        await Press(page, page.SaveLevelCommand);
        Assert.Contains(page.Levels, l => l.Item.Name == "Mock Platinum");
    });
}
