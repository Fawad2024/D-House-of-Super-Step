using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Returns and exchanges.</summary>
public sealed class ReturnsViewModelTests
{
    private static async Task<ReturnsViewModel> Open(Shop shop, string invoice)
    {
        var page = await shop.OpenAsync<ReturnsViewModel>();
        page.SearchText = invoice;
        await Press(page, page.FindCommand);
        Assert.Equal(invoice, page.Sale!.Number);
        return page;
    }

    [Fact]
    public Task A_shoe_comes_back_and_the_money_is_paid() => Shop.Run(async shop =>
    {
        var sale = await shop.SellAsync("1001", 2);
        var before = await shop.StockAsync("1001");
        var page = await Open(shop, sale.Number);
        Assert.Contains("Choose the pieces", await Refused(page, page.CompleteCommand));
        await Press(page, page.Lines[0].AllCommand);
        Assert.Equal(7_000m, page.MoneyBack);
        await Press(page, page.Lines[0].LessCommand);
        await Press(page, page.Lines[0].LessCommand);
        await Press(page, page.Lines[0].MoreCommand);
        Assert.Equal(3_500m, page.MoneyBack);
        await Press(page, page.CompleteCommand);
        Assert.NotNull(page.Result);
        Assert.Equal(before + 1, await shop.StockAsync("1001"));
        Outside.InWindow = window => Outside.Click(window, "Print");
        await Press(page, page.PrintResultCommand);
        Assert.Single(Outside.Printed);

        page.SelectedTab = 1;
        await Press(page, page.LoadHistoryCommand);
        Assert.Contains("1 return", page.HistorySummary);
        page.SelectedHistory = page.History[0];
        Outside.File = Path.Combine(shop.Folder, "return.pdf");
        Outside.InWindow = window => Outside.Click(window, "Print") ?? Outside.Click(window, "Save as PDF") ?? Outside.Click(window, "Close");
        await Press(page, page.ReprintHistoryCommand);
        Assert.Equal(2, Outside.Printed.Count);
        Assert.StartsWith("%PDF", File.ReadAllText(Outside.File));
        Assert.Equal(2, Outside.Windows.Count(w => w is Desktop.Views.Receipts.ReceiptPreviewWindow));
        await Press(page, page.NewReturnCommand);
        Assert.Null(page.Sale);
    });

    [Fact]
    public Task Another_size_is_taken_and_the_difference_paid() => Shop.Run(async shop =>
    {
        var sale = await shop.SellAsync("1001");
        var page = await Open(shop, sale.Number);
        page.Lines[0].Quantity = 1;
        page.IsExchange = true;
        Assert.Contains("Choose the size", await Refused(page, page.AddReplacementCommand));
        page.ArticleText = "Mock";
        await Press(page, page.FindArticleCommand);
        await Press(page, page.ChooseArticleCommand, page.ArticleMatches.First(m => m.Match.ArticleNumber == "1002"));
        await Press(page, page.AddReplacementCommand);
        await Press(page, page.RemoveReplacementCommand, page.Replacements[0]);
        Assert.Empty(page.Replacements);
        await Press(page, page.AddReplacementCommand);
        Assert.Equal(1_500m, page.Difference);
        await Press(page, page.CompleteCommand);
        Assert.NotNull(page.Result);
        Assert.Equal((5_000m, 1_500m), (page.Result!.NewSaleTotal, page.Result.CustomerPaid));
    });

    [Fact]
    public Task Several_sales_are_listed_and_one_is_opened() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<ReturnsViewModel>();
        Assert.Contains("Type the invoice number", await Refused(page, page.FindCommand));
        page.SearchText = "no such sale";
        Assert.Contains("No sale matches", await Refused(page, page.FindCommand));
        page.SearchText = "1001";
        await Press(page, page.FindCommand);
        Assert.Equal(2, page.Matches.Count);
        await Press(page, page.OpenSaleCommand, page.Matches[0]);
        page.Lines[0].Quantity = 1;
        Outside.Answer = false;
        await Press(page, page.BackToResultsCommand);
        Assert.NotNull(page.Sale);
        Outside.Answer = true;
        await Press(page, page.BackToResultsCommand);
        Assert.Null(page.Sale);
        Assert.Equal(2, page.Matches.Count);
    });

    [Fact]
    public Task The_value_goes_to_a_customers_account() => Shop.Run(async shop =>
    {
        var sale = await shop.SellAsync("1002");
        var page = await Open(shop, sale.Number);
        page.Lines[0].Quantity = 1;
        page.RefundMethod = page.RefundMethods.First(m => m.Kind == Domain.Sales.PaymentKind.CustomerAccount);
        Assert.Contains("choose the customer", await Refused(page, page.CompleteCommand));
        page.CustomerSearch = "Bilal";
        await Press(page, page.FindCustomerCommand);
        Assert.Equal("Bilal Mock", page.CreditCustomer!.Name);
        await Press(page, page.CompleteCommand);
        Assert.NotNull(page.Result);
    });

    [Fact]
    public Task A_cashier_gives_money_back_only_with_the_manager() => Shop.Run(async shop =>
    {
        var sale = await shop.SellAsync("1002");
        await shop.SignInAsync(Cashier);
        var page = await Open(shop, sale.Number);
        page.Lines[0].Quantity = 1;
        Assert.False(page.CanReturn); // a cashier only exchanges
        page.ArticleText = "1001";
        await Press(page, page.FindArticleCommand);
        await Press(page, page.AddReplacementCommand);
        Assert.Equal(-1_500m, page.Difference);
        await Press(page, page.CompleteCommand);
        Assert.True(page.IsApprovalOpen);
        Assert.Contains("username and password", await Refused(page, page.ApproveCommand));
        await Press(page, page.CancelApprovalCommand);
        Assert.False(page.IsApprovalOpen);
        await Press(page, page.CompleteCommand);
        (page.ManagerUsername, page.ManagerPassword) = (Manager, Shop.Password);
        await Press(page, page.ApproveCommand);
        Assert.NotNull(page.Result);
    });
}
