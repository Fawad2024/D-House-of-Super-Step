using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Purchases, orders, supplier bills and goods sent back.</summary>
public sealed class PurchasesViewModelTests
{
    [Fact]
    public Task Goods_are_bought_printed_and_partly_sent_back() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<PurchasesViewModel>();
        Assert.Contains("Choose the supplier", await Refused(page, page.PostPurchaseCommand));
        page.PSupplier = page.SupplierOptions[0];
        await PickAsync(page.Entry, "1003", 8, cost: "900");
        await Press(page, page.ClearPurchaseCommand);
        Assert.False(page.Entry.HasLines);
        page.PSupplier = page.SupplierOptions[0];
        await PickAsync(page.Entry, "1003", 8, cost: "900");
        page.PInvoiceNumber = "MOCK-BILL-1";
        page.PFreight = "a lot";
        await Refused(page, page.PostPurchaseCommand);
        page.PFreight = "400";
        await Press(page, page.PostPurchaseCommand);
        Assert.Equal(8, await shop.StockAsync("1003"));

        page.ListSearch = "MOCK-BILL-1";
        await Press(page, page.FindPurchasesCommand);
        page.SelectedPurchase = Assert.Single(page.Purchases);
        await Ui.Settle();
        Assert.Contains("7,600", page.SelectedPurchase.TotalText);
        Outside.Printed.Clear();
        Outside.InWindow = window => Outside.Click(window, "Print");
        await Press(page, page.PrintSelectedPurchaseCommand);
        Assert.Single(Outside.Printed);

        await Press(page, page.ReturnFromSelectedCommand);
        Assert.NotNull(page.RBill);
        Assert.Contains("sizes going back", await Refused(page, page.PostReturnCommand));
        await PickAsync(page.ReturnEntry, "1003", 2);
        Assert.Contains("why", await Refused(page, page.PostReturnCommand));
        page.RReason = "Damaged";
        await Press(page, page.PostReturnCommand);
        Assert.Equal(6, await shop.StockAsync("1003"));
        Assert.NotEmpty(page.Returns);
    });

    [Fact]
    public Task An_order_is_received_in_parts_and_billed() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<PurchasesViewModel>();
        await Press(page, page.NewOrderCommand);
        await Press(page, page.CloseOrderFormCommand);
        Assert.False(page.IsOrderFormOpen);
        await Press(page, page.NewOrderCommand);
        page.OSupplier = page.SupplierOptions[0];
        await PickAsync(page.OrderEntry, "1003", 10, cost: "900");
        await Press(page, page.SaveOrderCommand);
        page.SelectedOrder = page.Orders[0];
        await Ui.Settle();
        await Press(page, page.ApproveOrderCommand);
        page.SelectedOrder = page.Orders[0];
        await Ui.Settle();
        page.SelectedOrderLines[0].Arrived = "11";
        await Refused(page, page.ReceiveOrderCommand);
        page.SelectedOrderLines[0].Arrived = "6";
        await Press(page, page.ReceiveOrderCommand);
        Assert.Equal(6, await shop.StockAsync("1003"));
        page.SelectedOrder = page.Orders[0];
        await Ui.Settle();
        page.CloseReason = "Supplier has no more";
        await Press(page, page.CloseOrderCommand);

        await Refused(page, page.PostBillCommand);
        page.BSupplier = page.SupplierOptions[0];
        await Ui.Settle();
        Assert.Single(page.Receipts).IsSelected = true;
        page.BNumber = "MOCK-BILL-2";
        await Press(page, page.PostBillCommand);
        Assert.Contains("5,400", page.StatusMessage + page.BTotalText + string.Concat(page.Purchases.Select(p => p.TotalText)));

        await Press(page, page.NewOrderCommand);
        page.OSupplier = page.SupplierOptions[0];
        await PickAsync(page.OrderEntry, "1002", 3, cost: "2900");
        await Press(page, page.SaveAndApproveOrderCommand);
        await Press(page, page.NewOrderCommand);
        page.OSupplier = page.SupplierOptions[0];
        await PickAsync(page.OrderEntry, "1002", 1, cost: "2900");
        await Press(page, page.SaveOrderCommand);
        page.SelectedOrder = page.Orders.First(o => o.Item.Number is null);
        await Ui.Settle();
        Assert.True(page.CanCancelSelected);
        await Press(page, page.CancelOrderCommand);
    });

    [Fact]
    public Task A_new_article_is_added_while_buying() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<PurchasesViewModel>();
        await Press(page, page.NewArticleCommand);
        Assert.True(page.IsArticleFormOpen);
        var form = page.ArticleForm;
        form.ArticleNumber = "1010";
        form.Name = "Mock New";
        form.Category = form.Categories[0];
        form.PurchaseCost = "700";
        form.RetailPrice = "1400";
        form.Colours = "Blue";
        form.Sizes = "38";
        await Press(form, form.SaveCommand);
        Assert.False(page.IsArticleFormOpen);
        Assert.Contains("1010", page.Entry.ArticleHeading);
    });
}
