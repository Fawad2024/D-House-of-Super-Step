using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Customers: details, points, statement and reminder.</summary>
public sealed class CustomersViewModelTests
{
    private static async Task<CustomersViewModel> Open(Shop shop, string name)
    {
        var page = await shop.OpenAsync<CustomersViewModel>();
        page.Selected = page.Items.First(i => i.Item.Name == name);
        await Ui.Settle();
        Assert.True(page.HasProfile);
        return page;
    }

    [Fact]
    public Task A_customer_is_added_changed_and_switched_off() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<CustomersViewModel>();
        await Press(page, page.NewCommand);
        await Refused(page, page.SaveCommand);
        await Press(page, page.CancelCommand);
        Assert.False(page.IsEditing);
        await Press(page, page.NewCommand);
        page.Name = "Danish Mock";
        page.Phone = "03000000011";
        await Press(page, page.SaveCommand);
        page.Search = "Danish";
        await Press(page, page.ShowCommand);
        page.Selected = Assert.Single(page.Items);
        await Ui.Settle();
        await Press(page, page.ChangeCommand);
        page.Name = "Danish Mock Khan";
        await Press(page, page.SaveCommand);
        Assert.Contains("Danish Mock Khan", page.Heading);
        await Press(page, page.SwitchCommand);
        Assert.Contains("switched off", page.StatusMessage);
    });

    [Fact]
    public Task The_statement_is_shown_printed_and_saved() => Shop.Run(async shop =>
    {
        var page = await Open(shop, "Ayesha Mock"); // bought two pairs on credit
        Assert.Contains("7,000", page.BalanceText);
        Assert.NotEmpty(page.Purchases);
        await Press(page, page.ShowStatementCommand);
        Outside.InWindow = window => Outside.Click(window, "Print");
        await Press(page, page.PrintStatementCommand);
        Assert.Single(Outside.Printed);
        Outside.File = Path.Combine(shop.Folder, "statement.pdf");
        await Press(page, page.SaveStatementCommand);
        Assert.StartsWith("%PDF", File.ReadAllText(Outside.File));
        await Press(page, page.ReceivePaymentCommand);
        Assert.Equal(CustomersViewModel.AccountsTab, page.SelectedTab);
    });

    [Fact]
    public Task Points_are_corrected_and_a_reminder_is_prepared() => Shop.Run(async shop =>
    {
        var page = await Open(shop, "Ayesha Mock");
        var points = page.Profile!.Points;
        page.AdjustText = "many";
        Assert.Contains("how many points", await Refused(page, page.AdjustPointsCommand));
        page.AdjustText = "50";
        page.AdjustReason = "Forgotten on a sale";
        await Press(page, page.AdjustPointsCommand);
        await Ui.Settle();
        Assert.Equal(points + 50, page.Profile!.Points);

        Outside.Answer = false;
        await Press(page, page.RemindCommand);
        Assert.Empty(Outside.Started);
        Outside.Answer = true;
        await Press(page, page.RemindCommand);
        Assert.StartsWith("https://wa.me/92", Assert.Single(Outside.Started).FileName);
    });
}
