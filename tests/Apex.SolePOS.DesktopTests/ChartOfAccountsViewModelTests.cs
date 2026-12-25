using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The chart of accounts.</summary>
public sealed class ChartOfAccountsViewModelTests
{
    [Fact]
    public Task An_account_is_added_renamed_switched_off_and_opened() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<ChartOfAccountsViewModel>();
        await Refused(page, page.AddCommand);
        page.NewName = "Mock Decoration";
        await Press(page, page.AddCommand);
        Assert.Equal("Mock Decoration", page.Selected!.Item.Name);
        page.Name = "Mock Shop Fittings";
        await Press(page, page.RenameCommand);
        page.Selected = page.Items.First(a => a.Item.Name == "Mock Shop Fittings");
        await Press(page, page.SwitchCommand);
        page.Selected = page.Items.First(a => a.Item.Name == "Mock Shop Fittings");
        Assert.False(page.Selected.Item.IsActive);
        List<Guid> ledgers = [];
        page.LedgerRequested += (_, id) => ledgers.Add(id);
        await Press(page, page.OpenLedgerCommand);
        Assert.Equal([page.Selected.Item.Id], ledgers);
    });
}
