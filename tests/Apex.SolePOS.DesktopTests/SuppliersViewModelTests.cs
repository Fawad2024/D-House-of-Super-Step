using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Suppliers: details, payments, opening balance and statement.</summary>
public sealed class SuppliersViewModelTests
{
    /// <summary>The screens say "e.g. 13 Dec 2026" and show dates as 13-Dec-2026: both must be accepted.</summary>
    [Theory]
    [InlineData("13 Dec 2026")]
    [InlineData("13-Dec-2026")]
    [InlineData("13/12/2026")]
    [InlineData("13-12-26")]
    [InlineData("2026-12-13")]
    public void Dates_are_understood_as_people_type_them(string typed)
    {
        Assert.True(Dates.TryParse(typed, out var date));
        Assert.Equal(new DateOnly(2026, 12, 13), date);
        Assert.False(Dates.TryParse("13 Dec", out _));
    }

    private static async Task<SuppliersViewModel> Open(Shop shop, string supplier = "Mock Shoes Lahore")
    {
        var page = await shop.OpenAsync<SuppliersViewModel>();
        page.Selected = page.Suppliers.First(s => s.Item.Name == supplier);
        await Ui.Settle();
        Assert.Equal(supplier, page.Details!.Name);
        return page;
    }

    [Fact]
    public Task A_supplier_is_added_found_and_changed() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<SuppliersViewModel>();
        await Press(page, page.NewSupplierCommand);
        Assert.Contains("supplier's name", await Refused(page, page.SaveSupplierCommand));
        page.FormName = "Mock Shoes Karachi";
        page.FormTerms = "many";
        Assert.Contains("days of credit", await Refused(page, page.SaveSupplierCommand));
        page.FormTerms = "15";
        await Press(page, page.SaveSupplierCommand);
        page.Search = "Karachi";
        await Press(page, page.FindCommand);
        page.Selected = Assert.Single(page.Suppliers);
        await Ui.Settle();
        await Press(page, page.EditSupplierCommand);
        await Press(page, page.CloseFormCommand);
        Assert.False(page.IsProfileOpen);
        await Press(page, page.EditSupplierCommand);
        page.FormPhone = "03000000013";
        await Press(page, page.SaveSupplierCommand);
        Assert.Equal("03000000013", page.Details!.Phone);
    });

    [Fact]
    public Task A_payment_is_made_printed_and_taken_back() => Shop.Run(async shop =>
    {
        var page = await Open(shop);
        await Press(page, page.StartOpeningCommand);
        await Refused(page, page.SaveOpeningCommand);
        page.OpeningAmount = "20000";
        page.OpeningDate = "1 Dec 2026"; // as the hint on the screen says
        await Press(page, page.SaveOpeningCommand);
        Assert.Equal(20_000m, page.Details!.Totals!.Balance);

        await Press(page, page.StartPaymentCommand);
        Assert.Contains("amount paid", await Refused(page, page.SavePaymentCommand));
        page.PayAmount = "5000";
        page.PayMethod = page.Methods.First(m => m.Name.Contains("Bank", StringComparison.OrdinalIgnoreCase));
        page.PayReference = "MOCK-TRANSFER-1";
        await Press(page, page.SavePaymentCommand);
        Assert.Equal(15_000m, page.Details!.Totals!.Balance);
        Outside.Printed.Clear();
        await Press(page, page.ReloadPaymentsCommand);
        page.SelectedPayment = page.Payments[0];
        Outside.InWindow = window => Outside.Click(window, "Print");
        await Press(page, page.PrintVoucherCommand);
        await Press(page, page.PrintStatementCommand);
        Assert.Equal(2, Outside.Printed.Count);
        Assert.Contains("why", await Refused(page, page.TakeBackPaymentCommand));
        page.TakeBackReason = "Wrong supplier";
        await Press(page, page.TakeBackPaymentCommand);
        Assert.Equal(20_000m, page.Details!.Totals!.Balance);
        await Press(page, page.ReloadAgeingCommand);
        Assert.Contains("20,000", page.AgeingTotalText);
    });
}
