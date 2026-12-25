using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Bank accounts and matching with the bank's statement.</summary>
public sealed class BanksViewModelTests
{
    [Fact]
    public Task A_bank_is_added_and_its_statement_matched() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<BanksViewModel>();
        await Refused(page, page.AddAccountCommand);
        (page.NewBank, page.NewTitle, page.NewNumber, page.NewBalanceText, page.AsOf) = ("Second Mock Bank", "Mock Shoe Shop", "MOCK-0002", "5000", shop.Today);
        await Press(page, page.AddAccountCommand);
        Assert.Contains(page.Items, a => a.Item.Name.Contains("Second Mock Bank"));

        page.Selected = page.Items.First(a => a.Item.Name.Contains("Mock Bank") && !a.Item.Name.Contains("Second"));
        await Ui.Settle();
        page.StatementDate = shop.Today;
        await Refused(page, page.FinishCommand);
        await Press(page, page.TickAllCommand);
        Assert.All(page.Entries, e => Assert.True(e.IsOnStatement));
        page.StatementBalanceText = "99999";
        await Refused(page, page.FinishCommand);
        page.StatementBalanceText = "100000";
        await Press(page, page.FinishCommand);
        Assert.Single(page.History);
        Assert.True(page.CanUndo);
        await Press(page, page.UndoCommand);
        Assert.Empty(page.History);
    });
}
