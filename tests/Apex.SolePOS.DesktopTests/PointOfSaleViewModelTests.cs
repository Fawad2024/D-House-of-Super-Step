using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>New Sale: every button of the till, with the mock shop.</summary>
public sealed class PointOfSaleViewModelTests
{
    private static async Task Add(PointOfSaleViewModel till, string article, string colour, string size, int pieces = 1)
    {
        till.ArticleText = article;
        await Press(till, till.SearchCommand);
        till.SelectedColour = till.Colours.First(c => c.Colour == colour);
        till.SelectedSize = till.Sizes.First(s => s.Label == size);
        till.QuantityText = pieces.ToString();
        await Press(till, till.AddToBillCommand);
    }

    [Fact]
    public Task A_cash_sale_from_article_number_to_printed_receipt() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        var before = await shop.StockAsync("1001");
        Assert.Contains("article number", await Refused(till, till.AddToBillCommand));
        Assert.Contains("empty", await Refused(till, till.CompleteCommand));
        await Add(till, "1001", "Black", "37", 2);
        Assert.Equal(7_000m, till.Total);
        await Press(till, till.IncreaseCommand, till.Cart[0]);
        Assert.Equal(10_500m, till.Total);
        await Press(till, till.DecreaseCommand, till.Cart[0]);
        await Press(till, till.FocusPaymentCommand);
        await Press(till, till.ChooseMethodCommand, till.PaymentMethods.First(m => m.Kind == PaymentKind.Cash));
        till.AmountReceivedText = "5000";
        Assert.Contains("less than the bill", await Refused(till, till.CompleteCommand));
        till.AmountReceivedText = "10000";
        Assert.Equal("Rs 3,000", till.ChangeText);
        await Press(till, till.CompleteCommand);
        Assert.Equal((7_000m, 3_000m), (till.LastSale!.Total, till.LastSale.Change));
        Assert.Empty(till.Cart);
        Assert.Equal(before - 2, await shop.StockAsync("1001"));

        Outside.InWindow = window => Outside.Click(window, "Print");
        await Press(till, till.PrintLastCommand);
        Assert.Contains(till.LastSale.Number, Assert.Single(Outside.Printed).Title);
        await Press(till, till.ShareLastCommand);
        Assert.True(till.Share.IsOpen);
        await Press(till, till.ClosePanelCommand);
        Assert.False(till.IsPanelOpen);
    });

    [Fact]
    public Task Offers_coupons_and_points_lower_the_bill() => Shop.Run(async shop =>
    {
        var loyalty = await shop.OpenTabAsync<LoyaltyViewModel>();
        (loyalty.PointsEnabled, loyalty.RupeesText, loyalty.ValueText, loyalty.MinimumText) = (true, "100", "2", "10");
        await Press(loyalty, loyalty.SaveRulesCommand);
        var ayesha = await shop.CustomerAsync("Ayesha");
        await shop.SellAsync("1002", onAccountOf: ayesha);
        var (today, offers) = (DateOnly.FromDateTime(shop.Today), shop.Get<IPromotionService>());
        await offers.SaveAsync(new SavePromotionRequest(null, "Mock Sale", null, new PromotionTerms(PromotionType.Percentage, DiscountType.Percentage, 10, today, today), []));
        var coupons = await offers.SaveAsync(new SavePromotionRequest(null, "Mock Coupon", null, new PromotionTerms(PromotionType.Coupon, DiscountType.Percentage, 20, today, today), []));
        await offers.AddCouponAsync(coupons, "MOCK20", 1);

        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        await Add(till, "1002", "Brown", "41");
        Assert.Equal(4_500m, till.Total);
        await Press(till, till.SwitchOfferCommand, till.OfferRows.First(o => o.IsUsed));
        Assert.Equal(5_000m, till.Total);
        await Press(till, till.SwitchOfferCommand, till.OfferRows.First(o => o.LeftOut));
        Assert.Equal(4_500m, till.Total);
        till.CouponText = "WRONG";
        await Refused(till, till.UseCouponCommand);
        till.CouponText = "mock20";
        await Press(till, till.UseCouponCommand);
        Assert.Equal(4_000m, till.Total); // the better offer, not both
        await Press(till, till.RemoveCouponCommand);
        Assert.Equal(4_500m, till.Total);

        await Press(till, till.OpenCustomerCommand);
        till.CustomerSearch = "Ayesha";
        await Press(till, till.SearchCustomersCommand);
        await Press(till, till.ChooseCustomerCommand, Assert.Single(till.Customers));
        await Press(till, till.UsePointsCommand);
        var points = Assert.Single(till.PaymentParts);
        Assert.Equal(PaymentKind.LoyaltyPoints, points.Method.Kind);
        Assert.True(points.Amount > 0);
    });

    [Fact]
    public Task Lines_can_be_removed_and_the_bill_cancelled_without_touching_stock() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        var before = await shop.StockAsync("1001");
        await Add(till, "1001", "Black", "36");
        await Add(till, "1002", "Brown", "41");
        await Press(till, till.RemoveCommand, till.Cart[0]);
        Assert.Equal("1002", Assert.Single(till.Cart).ArticleNumber);
        Outside.Answer = false;
        await Press(till, till.CancelBillCommand);
        Assert.Single(till.Cart);
        Outside.Answer = true;
        await Press(till, till.CancelBillCommand);
        Assert.Empty(till.Cart);
        Assert.Equal(before, await shop.StockAsync("1001"));
    });

    [Fact]
    public Task More_than_the_stock_cannot_be_sold() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        await Add(till, "1002", "Brown", "42", 5);
        Assert.Contains("Only 5", await Refused(till, till.IncreaseCommand, till.Cart[0]));
        till.ArticleText = "1003";
        Assert.Contains("out of stock", await Refused(till, till.SearchCommand));
        till.ArticleText = "9999";
        Assert.Contains("No article matches", await Refused(till, till.SearchCommand));
    });

    [Fact]
    public Task An_article_is_found_by_part_of_its_name() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        till.ArticleText = "Mock";
        await Press(till, till.SearchCommand);
        Assert.Equal(3, till.Matches.Count);
        await Press(till, till.ChooseMatchCommand, till.Matches.First(m => m.Match.ArticleNumber == "1002"));
        Assert.Equal("Article 1002", till.ArticleNumber);
        await Press(till, till.FocusArticleCommand);
    });

    [Fact]
    public Task A_bill_is_held_resumed_and_thrown_away() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        Assert.Contains("nothing to hold", await Refused(till, till.OpenHoldCommand));
        foreach (var name in new[] { "Lady in blue", "Second bill" })
        {
            await Add(till, "1001", "Maroon", "38");
            await Press(till, till.OpenHoldCommand);
            till.HoldLabel = name;
            await Press(till, till.HoldCommand);
            Assert.Empty(till.Cart);
        }

        await Press(till, till.OpenResumeCommand);
        Assert.Equal(2, till.HeldBills.Count);
        await Press(till, till.DiscardHeldCommand, till.HeldBills.First(b => b.Item.Label == "Second bill"));
        await Press(till, till.ResumeHeldCommand, Assert.Single(till.HeldBills));
        Assert.Equal(3_500m, till.Total);
    });

    [Fact]
    public Task A_customer_is_chosen_registered_and_removed() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        await Press(till, till.OpenCustomerCommand);
        till.CustomerSearch = "Ayesha";
        await Press(till, till.SearchCustomersCommand);
        await Press(till, till.ChooseCustomerCommand, Assert.Single(till.Customers));
        Assert.Equal("Ayesha Mock", till.Customer!.Name);
        await Press(till, till.WalkInCommand);
        Assert.Null(till.Customer);
        await Press(till, till.OpenCustomerCommand);
        till.NewCustomerName = "Zara Mock";
        till.NewCustomerPhone = "03000000009";
        till.NewCustomerLimit = "much";
        Assert.Contains("credit limit", await Refused(till, till.AddCustomerCommand));
        till.NewCustomerLimit = "";
        await Press(till, till.AddCustomerCommand);
        Assert.Equal("Zara Mock", till.Customer!.Name);
    });

    [Fact]
    public Task A_bill_is_paid_in_parts_with_the_rest_on_credit() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        Assert.Contains("Add an item", await Refused(till, till.OpenSplitCommand));
        await Add(till, "1002", "Brown", "41");
        await Press(till, till.OpenSplitCommand);
        till.PartMethod = till.PartMethods.First(m => m.Kind == PaymentKind.Cash);
        till.PartAmountText = "1000";
        await Press(till, till.AddPartCommand);
        await Press(till, till.RemovePartCommand, Assert.Single(till.PaymentParts));
        await Press(till, till.AddPartCommand);
        await Press(till, till.ClearSplitCommand);
        Assert.False(till.IsSplit);
        await Press(till, till.OpenSplitCommand);
        till.PartAmountText = "2000";
        await Press(till, till.AddPartCommand);
        Assert.Contains("Choose the customer", await Refused(till, till.RestOnCreditCommand));
        await Press(till, till.OpenCustomerCommand);
        till.CustomerSearch = "Ayesha";
        await Press(till, till.SearchCustomersCommand);
        await Press(till, till.ChooseCustomerCommand, till.Customers[0]);
        await Press(till, till.RestOnCreditCommand);
        await Press(till, till.CompleteCommand);
        Assert.Equal((5_000m, 3_000m), (till.LastSale!.Total, till.LastSale.OnCredit));
    });

    [Fact]
    public Task The_price_check_shows_an_article_and_can_sell_it() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        await Press(till, till.OpenPriceCheckCommand);
        till.PriceCheckText = "Mock";
        await Press(till, till.PriceCheckCommand);
        await Press(till, till.PriceCheckMatchCommand, till.PriceCheckMatches.First(m => m.Match.ArticleNumber == "1001"));
        Assert.Equal(6, till.PriceCheckVariants.Count);
        await Press(till, till.SellPriceCheckedCommand);
        Assert.Equal("Article 1001", till.ArticleNumber);
        Assert.False(till.IsPanelOpen);
    });

    [Fact]
    public Task A_cashiers_big_discount_needs_the_manager() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        Assert.Contains("Add an item", await Refused(till, till.OpenDiscountCommand));
        await Add(till, "1001", "Black", "36");
        await Press(till, till.OpenDiscountCommand);
        till.BillDiscountText = "1000";
        await Press(till, till.ClearDiscountsCommand);
        Assert.Equal(3_500m, till.Total);
        till.BillDiscountText = "1000";
        Assert.Equal(2_500m, till.Total);
        await Press(till, till.CompleteCommand);
        Assert.Equal(TillPanel.Approval, till.Panel);
        Assert.Contains("username and password", await Refused(till, till.ApproveCommand));
        (till.ManagerUsername, till.ManagerPassword) = (Manager, "wrong-password");
        await Refused(till, till.ApproveCommand);
        Assert.Null(till.LastSale);
        (till.ManagerUsername, till.ManagerPassword, till.ApprovalReason) = (Manager, Shop.Password, "Regular customer");
        await Press(till, till.ApproveCommand);
        Assert.Equal(2_500m, till.LastSale!.Total);
        Assert.Empty(till.ManagerPassword);
    }, Cashier);

    [Fact]
    public Task The_till_opens_sales_returns_and_cash() => Shop.Run(async shop =>
    {
        var till = await shop.OpenAsync<PointOfSaleViewModel>();
        List<string> opened = [];
        shop.Get<Desktop.Services.ShellNavigator>().NavigationRequested += (_, key) => opened.Add(key);
        await Press(till, till.OpenHistoryCommand);
        await Press(till, till.OpenReturnsCommand);
        await Press(till, till.OpenCashCommand);
        Assert.Equal([Application.Navigation.ModuleKeys.SalesHistory, Application.Navigation.ModuleKeys.Returns, Application.Navigation.ModuleKeys.Cash], opened);
    });
}
