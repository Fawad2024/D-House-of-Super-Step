using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Vouchers.</summary>
public sealed class VouchersViewModelTests
{
    private static VoucherKind[] Kinds => [VoucherKind.Payment, VoucherKind.Receipt, VoucherKind.Contra, VoucherKind.Journal];

    [Fact]
    public Task Every_kind_of_voucher_is_recorded_printed_and_taken_back() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<VouchersViewModel>();
        foreach (var kind in Kinds)
        {
            page.Kind = page.Kinds.First(k => k.Value == kind);
            await Press(page, page.ClearFormCommand);
            await Refused(page, page.PostCommand);
            (page.Date, page.Description) = (shop.Today, $"Mock {kind}");
            var bank = page.MoneyAccounts.FirstOrDefault(a => a.Name.Contains("Bank"));
            if (page.IsJournalKind)
            {
                var accounts = page.OtherAccounts.Where(a => a.Group is AccountGroup.OperatingExpenses or AccountGroup.OtherIncome).ToList();
                (page.Lines[0].Account, page.Lines[0].DebitText) = (accounts[0], "300");
                (page.Lines[1].Account, page.Lines[1].CreditText) = (accounts[1], "200");
                await Refused(page, page.PostCommand); // not equal
                page.Lines[1].CreditText = "300";
            }
            else if (page.IsContra)
            {
                (page.Money, page.MoneyTo, page.TransferText) = (bank, page.MoneyAccounts.First(a => a != bank), "300");
            }
            else
            {
                page.Money = bank;
                page.Lines[0].Account = page.OtherAccounts.First(a => a.Group == (kind == VoucherKind.Payment ? AccountGroup.OperatingExpenses : AccountGroup.OtherIncome));
                page.Lines[0].AmountText = "300";
                await Press(page, page.AddLineCommand);
                Assert.Equal(2, page.Lines.Count);
                await Press(page, page.RemoveLineCommand, page.Lines[1]);
                Assert.Single(page.Lines);
            }

            await Press(page, page.PostCommand);
            Assert.Contains("was recorded", page.StatusMessage);
        }

        await Press(page, page.ShowCommand);
        Outside.Printed.Clear();
        Outside.InWindow = window => Outside.Click(window, "Print");
        foreach (var kind in Kinds)
        {
            page.SelectedItem = page.Items.First(i => i.Item.Description == $"Mock {kind}");
            await Ui.Settle();
            Assert.True(page.HasDetails);
            await Press(page, page.PrintCommand);
            Assert.Contains("why", await Refused(page, page.ReverseCommand));
            page.ReverseReason = "Only a test";
            await Press(page, page.ReverseCommand);
            Assert.False(page.CanReverse);
            await Press(page, page.CloseDetailsCommand);
            Assert.False(page.HasDetails);
        }

        Assert.Equal(4, Outside.Printed.Count);
    });
}
