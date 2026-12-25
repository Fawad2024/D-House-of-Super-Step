using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Expense categories and regular expenses.</summary>
public sealed class ExpenseSetupViewModelTests
{
    [Fact]
    public Task Categories_and_regular_expenses_are_saved_and_changed() => Shop.Run(async shop =>
    {
        var page = shop.Get<ExpenseSetupViewModel>();
        await page.LoadAsync();
        await Press(page, page.NewCategoryCommand);
        await Refused(page, page.SaveCategoryCommand);
        page.CategoryName = "Mock Courier";
        await Press(page, page.SaveCategoryCommand);
        page.SelectedCategory = page.Categories.First(c => c.Item.Name == "Mock Courier");
        page.CategoryName = "Mock Delivery";
        await Press(page, page.SaveCategoryCommand);
        Assert.Contains(page.Categories, c => c.Item.Name == "Mock Delivery");

        await Press(page, page.NewRegularCommand);
        page.RegularAmountText = "1500";
        page.RegularCategory = page.CategoryOptions[0];
        page.RegularDescription = "Mock water";
        page.FirstDueDate = shop.Today.AddDays(3);
        await Press(page, page.SaveRegularCommand);
        page.SelectedRegular = Assert.Single(page.Regular);
        page.RegularAmountText = "1700";
        await Press(page, page.SaveRegularCommand);
        Assert.Equal(1_700m, Assert.Single(page.Regular).Item.Amount);
    });
}
