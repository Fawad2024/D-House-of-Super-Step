using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Commission rules.</summary>
public sealed class CommissionRulesViewModelTests
{
    [Fact]
    public Task A_rule_is_added_and_changed() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<CommissionRulesViewModel>();
        await Press(page, page.NewCommand);
        await Refused(page, page.SaveCommand);
        await Refused(page, page.AddCategoryCommand);
        page.Category = page.Categories[0];
        await Press(page, page.AddCategoryCommand);
        await Press(page, page.RemoveCategoryCommand, Assert.Single(page.Rates));
        Assert.Empty(page.Rates);
        (page.Name, page.RateText) = ("Mock two percent", "2");
        await Press(page, page.SaveCommand);
        var rule = page.Items.First(r => r.Item.Name == "Mock two percent");
        await Press(page, page.EditCommand, rule);
        page.RateText = "3";
        await Press(page, page.CancelCommand);
        Assert.False(page.IsEditing);
        await Press(page, page.EditCommand, rule);
        page.RateText = "3";
        await Press(page, page.SaveCommand);
        Assert.Equal(3m, page.Items.First(r => r.Item.Name == "Mock two percent").Item.Rate);
    });
}
