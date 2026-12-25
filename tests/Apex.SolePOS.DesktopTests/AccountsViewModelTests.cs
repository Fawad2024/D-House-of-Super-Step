using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The Accounts page.</summary>
public sealed class AccountsViewModelTests
{
    [Fact]
    public Task Every_tab_opens_and_owner_money_is_one_click_away() => Shop.Run(async shop =>
    {
        List<string> opened = [];
        shop.Get<ShellNavigator>().NavigationRequested += (_, key) => opened.Add(key!);
        var page = await shop.OpenAsync<AccountsViewModel>();
        for (var tab = 0; tab < 8; tab++)
        {
            page.SelectedTab = tab;
            await Ui.Settle();
        }

        await Press(page, page.OpenOwnerMoneyCommand);
        Assert.Equal([ModuleKeys.Expenses], opened);
    });
}
