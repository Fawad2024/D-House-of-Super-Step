using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The monthly expense budget.</summary>
public sealed class ExpenseBudgetViewModelTests
{
    [Fact]
    public Task A_budget_is_saved_undone_and_copied_to_the_next_month() => Shop.Run(async shop =>
    {
        var page = shop.Get<ExpenseBudgetViewModel>();
        await page.LoadAsync();
        page.Rows[0].BudgetText = "some";
        Assert.Contains("Type the budget", await Refused(page, page.SaveCommand));
        page.Rows[0].BudgetText = "25000";
        await Press(page, page.UndoCommand);
        Assert.NotEqual(25_000m, page.Rows[0].Budget);
        page.Rows[0].BudgetText = "25000";
        await Press(page, page.SaveCommand);
        Assert.Equal(25_000m, page.Rows[0].Budget);

        shop.Clock.Now = shop.Clock.Now.AddMonths(1);
        await shop.SignInAsync(Owner);
        page = shop.Get<ExpenseBudgetViewModel>();
        await page.LoadAsync();
        await Press(page, page.CopyLastMonthCommand);
        Assert.Equal(25_000m, page.Rows[0].Budget);
    });
}
