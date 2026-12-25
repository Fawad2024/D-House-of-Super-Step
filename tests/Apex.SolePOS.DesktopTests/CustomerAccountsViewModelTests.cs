using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Customers who buy on account.</summary>
public sealed class CustomerAccountsViewModelTests
{
    private static void Choose(CustomerAccountsViewModel page, string name) => page.Selected = page.Items.First(c => c.Item.Name == name);

    [Fact]
    public Task A_payment_is_received_printed_and_taken_back() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<CustomerAccountsViewModel>();
        page.Search = "Ayesha";
        await Press(page, page.ShowCommand);
        Choose(page, "Ayesha Mock");
        await Press(page, page.ShowStatementCommand);
        Assert.Equal(7_000m, page.Selected!.Item.Balance);
        page.Entry = CustomerEntry.Payment;
        await Refused(page, page.SaveCommand);
        page.AmountText = "3000";
        page.Option = page.Options.First(o => o.IsCash);
        await Press(page, page.SaveCommand);
        Choose(page, "Ayesha Mock");
        await Ui.Settle();
        Assert.Equal(4_000m, page.Selected!.Item.Balance);

        page.SelectedLine = page.Statement.First(l => l.Line.PaymentId is not null);
        Outside.Printed.Clear();
        Outside.InWindow = window => Outside.Click(window, "Print");
        await Press(page, page.PrintReceiptCommand);
        Assert.Single(Outside.Printed);
        page.SelectedLine = page.Statement.First(l => l.Line.PaymentId is not null);
        Assert.Contains("why", await Refused(page, page.TakeBackCommand));
        page.TakeBackReason = "Wrong customer";
        await Press(page, page.TakeBackCommand);
        Choose(page, "Ayesha Mock");
        Assert.Equal(7_000m, page.Selected!.Item.Balance);
    });

    [Fact]
    public Task An_earlier_balance_is_entered_and_written_off() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<CustomerAccountsViewModel>();
        page.Search = "Bilal";
        await Press(page, page.ShowCommand);
        Choose(page, "Bilal Mock");
        await Ui.Settle();
        (page.Entry, page.AmountText, page.Date) = (CustomerEntry.OpeningBalance, "2500", shop.Today);
        await Press(page, page.SaveCommand);
        Choose(page, "Bilal Mock");
        Assert.Equal(2_500m, page.Selected!.Item.Balance);
        (page.Entry, page.AmountText) = (CustomerEntry.WriteOff, "2500");
        await Refused(page, page.SaveCommand); // no reason
        page.Reason = "Moved away";
        Outside.Answer = false;
        await Press(page, page.SaveCommand);
        Outside.Answer = true;
        await Press(page, page.SaveCommand);
        await Press(page, page.ShowCommand);
        Assert.Equal(0m, page.Items.FirstOrDefault(c => c.Item.Name == "Bilal Mock")?.Item.Balance ?? 0m);
    });
}
