using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Returns, refunds and exchanges end to end: finding the sale, partial and full returns, resellable and damaged
/// pieces, size exchanges at the same price, dearer and cheaper exchanges, customer credit, the return policy and
/// approvals, duplicates, the accounts, the receipts and the returns report. The original sale never changes.
/// </summary>
public sealed class ReturnsTests
{
    internal static async Task<(Till Till, ReturnService Returns)> DeskAsync(TestHost host)
    {
        var till = await TillAsync(host);
        return (till, host.Get<ReturnService>());
    }

    internal static async Task<SaleResult> SellAsync(Till till, string sku, int quantity, decimal cash, decimal billDiscount = 0, Guid? customer = null,
        params SalePaymentInput[] more) =>
        await till.Sales.CompleteAsync(Bill(Line(till, sku, quantity)) with
        {
            BillDiscount = billDiscount,
            CustomerId = customer,
            Payments = cash > 0 ? [Pay(till, SystemPaymentMethods.Cash, cash), .. more] : [.. more],
        });

    internal static async Task<Guid> LineIdAsync(ReturnService returns, Guid saleId, int index = 0) =>
        (await returns.GetSaleAsync(saleId)).Lines[index].SaleLineId;

    internal static ReturnRequest Return(Till till, Guid saleId, Guid lineId, int quantity, ReturnCondition condition = ReturnCondition.Resellable,
        string method = SystemPaymentMethods.Cash, string reason = "Size does not fit") =>
        new(Guid.CreateVersion7(), saleId, [new ReturnLineInput(lineId, quantity, condition, reason)], till.Method(method), null, null, null);

    private static async Task<int> DamagedAsync(Till till, string sku) =>
        (await InventoryManagementTests.BalanceAsync(till.Shop, sku)).QuantityDamaged;

    /// <summary>Article 1057 "Ladies Pump" (cost 3,000, retail 6,000) and 1058 "Ladies Slipper" (cost 1,000, retail 3,000), 5 pieces each of Red 37.</summary>
    private static async Task<(Guid Pump, Guid Slipper)> MoreArticlesAsync(Till till)
    {
        var products = till.Host.Get<ProductService>();
        var category = (await products.GetDetailsAsync(till.Shop.Heel)).CategoryId;
        var pump = await products.CreateAsync(new ProductInput("1057", "Ladies Pump", category, 3_000m, 6_000m), new VariantPlan(SizeSystem.EU, ["Red"], ["37"]));
        var slipper = await products.CreateAsync(new ProductInput("1058", "Ladies Slipper", category, 1_000m, 3_000m), new VariantPlan(SizeSystem.EU, ["Red"], ["37"]));
        var pumpVariant = Assert.Single((await products.GetDetailsAsync(pump)).Variants).Id;
        var slipperVariant = Assert.Single((await products.GetDetailsAsync(slipper)).Variants).Id;
        var stock = till.Host.Get<StockService>();
        await stock.PostOpeningStockAsync(new OpeningStockRequest(pump, till.Shop.Warehouse, [new OpeningStockLine(pumpVariant, 5)]));
        await stock.PostOpeningStockAsync(new OpeningStockRequest(slipper, till.Shop.Warehouse, [new OpeningStockLine(slipperVariant, 5)]));
        return (pumpVariant, slipperVariant);
    }

    // ------------------------------------------------------------------ finding the sale

    [Fact]
    public async Task The_original_sale_is_found_by_invoice_number_article_customer_phone_name_and_date()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);
        var ayesha = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Ayesha Khan", "0300-1112223"));
        var first = await SellAsync(till, "1056-BLK-36", 1, 4_500m);
        var second = await SellAsync(till, "1056-BLK-37", 1, 4_500m, customer: ayesha.Id);

        Assert.Equal([first.SaleId], (await returns.FindSalesAsync(new ReturnSearch("DH-000001"))).Select(s => s.SaleId));
        Assert.Equal([first.SaleId], (await returns.FindSalesAsync(new ReturnSearch("dh-000001"))).Select(s => s.SaleId)); // scanned or typed
        Assert.Equal([second.SaleId], (await returns.FindSalesAsync(new ReturnSearch("2"))).Select(s => s.SaleId)); // just the digits
        Assert.Equal([second.SaleId, first.SaleId], (await returns.FindSalesAsync(new ReturnSearch("1056"))).Select(s => s.SaleId)); // article, newest first
        Assert.Equal([second.SaleId], (await returns.FindSalesAsync(new ReturnSearch("0300 111 2223"))).Select(s => s.SaleId)); // phone, any spacing
        var byName = Assert.Single(await returns.FindSalesAsync(new ReturnSearch("ayesha")));
        Assert.Equal(("DH-000002", "Ayesha Khan", "0300-1112223", 1, 0, 4_500m), (byName.Number, byName.Customer, byName.Phone, byName.Pieces, byName.ReturnedPieces, byName.Total));
        var today = DateOnly.FromDateTime(host.Get<DisplayTimeZone>().ToLocal(host.Clock.GetUtcNow().UtcDateTime));
        Assert.Equal(2, (await returns.FindSalesAsync(new ReturnSearch(null, today, today))).Count);
        Assert.Empty(await returns.FindSalesAsync(new ReturnSearch(null, today.AddDays(-5), today.AddDays(-1))));
        Assert.Empty(await returns.FindSalesAsync(new ReturnSearch("nothing")));
        Assert.Empty(await returns.FindSalesAsync(new ReturnSearch(" ")));
    }

    // ------------------------------------------------------------------ returns

    [Fact]
    public async Task Partial_and_full_returns_put_pieces_back_at_their_cost_and_never_refund_more_than_was_paid()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);

        // 3 pairs at 4,500 with a bill discount of 300: the customer paid 13,200 (4,400 a pair).
        var sale = await SellAsync(till, "1056-BLK-36", 3, 13_200m, billDiscount: 300m);
        Assert.Equal(7, await OnHandAsync(till, "1056-BLK-36"));
        var line = await LineIdAsync(returns, sale.SaleId);

        // One resellable pair back for cash: 4,400 (not 4,500), back into saleable stock at the cost of the sale.
        var request = Return(till, sale.SaleId, line, 1);
        var first = await returns.ReturnAsync(request);
        Assert.Equal(("SR-000001", 1, 4_400m, 4_400m, "Cash", false), (first.Number, first.Pieces, first.Value, first.RefundPaid, first.RefundMethod, first.AlreadyRecorded));
        Assert.Equal(8, await OnHandAsync(till, "1056-BLK-36"));
        Assert.Equal(13_200m - 4_400m, await AccountAsync(host, SystemAccounts.CashInShop));
        Assert.Equal(4_400m, await AccountAsync(host, SystemAccounts.SalesReturns));
        Assert.Equal(-13_200m, await AccountAsync(host, SystemAccounts.Sales)); // the sale itself is never changed
        Assert.Equal(3 * 2_500m - 2_500m, await AccountAsync(host, SystemAccounts.CostOfGoodsSold));
        await AssertStockAgreesAsync(host);

        // Pressing the button again records nothing more.
        var again = await returns.ReturnAsync(request);
        Assert.Equal((first.ReturnId, true), (again.ReturnId, again.AlreadyRecorded));
        Assert.Equal(8, await OnHandAsync(till, "1056-BLK-36"));

        // More than is left is refused; the last two (worn) go to damaged stock and take exactly what is left.
        var tooMany = await Assert.ThrowsAsync<AppValidationException>(() => returns.ReturnAsync(Return(till, sale.SaleId, line, 3)));
        Assert.Contains("Only 2 pieces", tooMany.Message, StringComparison.Ordinal);
        var rest = await returns.ReturnAsync(Return(till, sale.SaleId, line, 2, ReturnCondition.Damaged, reason: "Faulty or damaged"));
        Assert.Equal(8_800m, rest.Value);
        Assert.Equal((8, 2), (await OnHandAsync(till, "1056-BLK-36"), await DamagedAsync(till, "1056-BLK-36")));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.CashInShop)); // 13,200 in, 13,200 back
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.CostOfGoodsSold));
        await AssertStockAgreesAsync(host);
        var full = await Assert.ThrowsAsync<AppValidationException>(() => returns.ReturnAsync(Return(till, sale.SaleId, line, 1)));
        Assert.Contains("already returned in full", full.Message, StringComparison.Ordinal);

        var details = await returns.GetSaleAsync(sale.SaleId);
        Assert.Equal((3, 3, 0, false), (details.Lines[0].Sold, details.Lines[0].Returned, details.Lines[0].Returnable, details.HasReturnable));
        Assert.Equal(["SR-000001", "SR-000002"], details.EarlierReturns.Select(r => r.Number));
        Assert.Equal(0m, details.MoneyRefundable);

        await using var db = host.CreateDbContext();
        var original = await db.Sales.Include(s => s.Lines).SingleAsync();
        Assert.Equal((3, 13_200m, DocumentStatus.Posted), (original.Lines.Single().Quantity, original.GrandTotal, original.Status));
        var posted = await db.SaleReturns.Include(r => r.Lines).OrderBy(r => r.Number).ToListAsync();
        Assert.All(posted, r => Assert.Equal(2_500m, r.Lines.Single().UnitCost));
        Assert.Equal((true, false), (posted[0].Lines.Single().Restock, posted[1].Lines.Single().Restock));
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.SaleReturned));

        // Posted returns can never be changed or deleted, not even directly in the database.
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"SaleReturns\" SET \"RefundPaid\" = 0"));
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"SaleReturnLines\""));
    }

    [Fact]
    public async Task The_tax_and_the_damaged_location_follow_the_returned_pieces()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);
        await using (var db = host.CreateDbContext())
        {
            var organization = await db.Organizations.SingleAsync();
            var tax = new TaxCategory(organization.Id, "GST 18%", 18m, pricesIncludeTax: true);
            db.TaxCategories.Add(tax);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Products\" SET \"TaxCategoryId\" = {tax.Id} WHERE \"Id\" = {till.Shop.Heel}");
        }

        await TaxTests.RegisterForSalesTaxAsync(host); // sales tax is charged only by a business registered for it

        var godown = (await host.Get<WarehouseService>().CreateAsync("Damaged shelf")).Id;
        var settings = host.Get<SystemSettingsService>();
        await settings.SaveReturnPolicyAsync(ReturnPolicy.Default with { DamagedReturnsLocationId = godown });
        var sale = await SellAsync(till, "1056-BLK-36", 2, 9_000m);
        Assert.Equal(-1_372.88m, await AccountAsync(host, SystemAccounts.SalesTax)); // 9,000 × 18 / 118

        var faulty = await returns.ReturnAsync(Return(till, sale.SaleId, await LineIdAsync(returns, sale.SaleId), 1, ReturnCondition.Defective, reason: "Faulty or damaged"));
        Assert.Equal(4_500m, faulty.Value);
        Assert.Equal(-1_372.88m + 686.44m, await AccountAsync(host, SystemAccounts.SalesTax));
        Assert.Equal((8, 0), (await OnHandAsync(till, "1056-BLK-36"), await DamagedAsync(till, "1056-BLK-36")));
        Assert.Equal(1, (await InventoryManagementTests.BalanceAsync(till.Shop, "1056-BLK-36", godown)).QuantityDamaged);
        await AssertStockAgreesAsync(host);

        var receipt = await returns.GetReceiptAsync(faulty.ReturnId, again: false);
        Assert.Equal(("SR-000001", "DH-000001", 4_500m, 686.44m, 4_500m, "Cash"), (receipt.Number, receipt.OriginalNumber, receipt.Value, receipt.Tax, receipt.RefundPaid, receipt.RefundMethod));
        Assert.Equal(("Faulty", "Faulty or damaged"), (receipt.Lines.Single().Condition, receipt.Lines.Single().Reason));
        Assert.Null(receipt.NewSale);
    }

    // ------------------------------------------------------------------ exchanges

    [Fact]
    public async Task A_size_exchange_at_the_same_price_swaps_the_stock_and_moves_no_money()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);
        await SignInAsCashierAsync(host); // a cashier may exchange (but not refund)
        var sale = await SellAsync(till, "1056-BLK-36", 1, 5_000m);
        var request = new ExchangeRequest(Guid.CreateVersion7(), sale.SaleId,
            [new ReturnLineInput(await LineIdAsync(returns, sale.SaleId), 1, ReturnCondition.Resellable, "Size does not fit")],
            Bill(Line(till, "1056-BLK-37", 1)), null, null, null);

        var exchange = await returns.ExchangeAsync(request);

        Assert.Equal(("SR-000001", "EX-000001", "DH-000002", 4_500m, 4_500m, 0m, 0m, 0m, true),
            (exchange.Number, exchange.ExchangeNumber, exchange.NewSaleNumber, exchange.Value, exchange.ExchangeCredit, exchange.RefundPaid, exchange.CustomerPaid,
                exchange.Change, exchange.IsExchange));
        Assert.Equal((10, 4), (await OnHandAsync(till, "1056-BLK-36"), await OnHandAsync(till, "1056-BLK-37")));
        Assert.Equal(4_500m, await AccountAsync(host, SystemAccounts.CashInShop)); // only the first sale's cash
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.ExchangeCredit)); // the returned value paid for the new pair
        Assert.Equal(4_500m, await AccountAsync(host, SystemAccounts.SalesReturns));
        Assert.Equal(-9_000m, await AccountAsync(host, SystemAccounts.Sales));
        Assert.Equal(2_500m, await AccountAsync(host, SystemAccounts.CostOfGoodsSold));

        // A second click or a retry records nothing more; the same pair cannot be exchanged twice.
        var again = await returns.ExchangeAsync(request);
        Assert.Equal((exchange.ReturnId, exchange.NewSaleId, true), (again.ReturnId, again.NewSaleId, again.AlreadyRecorded));
        await Assert.ThrowsAsync<AppValidationException>(() => returns.ExchangeAsync(request with { IdempotencyKey = Guid.CreateVersion7() }));
        Assert.Equal((10, 4), (await OnHandAsync(till, "1056-BLK-36"), await OnHandAsync(till, "1056-BLK-37")));

        await SignInAsOwnerAsync(host);
        await AssertStockAgreesAsync(host);
        var receipt = await returns.GetReceiptAsync(exchange.ReturnId, again: false);
        Assert.Equal(("EX-000001", "DH-000002", 0m), (receipt.ExchangeNumber, receipt.NewSale!.Number, receipt.Difference));
        Assert.Equal("37", receipt.NewSale.Lines.Single().Item.Split(" / ")[1]);
        await using var db = host.CreateDbContext();
        Assert.Equal(1, await db.Exchanges.CountAsync());
        Assert.Equal(PaymentKind.ExchangeCredit, (await db.SalePayments.SingleAsync(p => p.SaleId == exchange.NewSaleId)).Kind);
        Assert.Contains("EX-000001", (await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.ExchangeCompleted)).Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dearer_exchange_takes_the_difference_and_a_cheaper_one_pays_it_back_with_approval()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);
        var (pump, slipper) = await MoreArticlesAsync(till);
        var first = await SellAsync(till, "1056-BLK-36", 1, 4_500m);
        var second = await SellAsync(till, "1056-BLK-36", 1, 4_500m);

        // 4,500 back, a 6,000 pump taken: the customer pays 1,500 (gives 2,000, gets 500 change).
        await SignInAsCashierAsync(host);
        var dearer = await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), first.SaleId,
            [new ReturnLineInput(await LineIdAsync(returns, first.SaleId), 1, ReturnCondition.Resellable, "Wrong colour")],
            new CompleteSaleRequest(Guid.Empty, [new SaleLineInput(pump, 1, 6_000m, 0)], [Pay(till, SystemPaymentMethods.Cash, 2_000m)]), null, null, null));
        Assert.Equal((6_000m, 4_500m, 1_500m, 500m, 0m), (dearer.NewSaleTotal, dearer.ExchangeCredit, dearer.CustomerPaid, dearer.Change, dearer.RefundPaid));
        Assert.Equal(9_000m + 1_500m, await AccountAsync(host, SystemAccounts.CashInShop));
        var secondLine = await LineIdAsync(returns, second.SaleId);
        var paidLess = await Assert.ThrowsAsync<AppValidationException>(() => returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), second.SaleId,
            [new ReturnLineInput(secondLine, 1, ReturnCondition.Resellable, "Wrong colour")],
            new CompleteSaleRequest(Guid.Empty, [new SaleLineInput(pump, 1, 6_000m, 0)], [Pay(till, SystemPaymentMethods.Cash, 1_000m)]), null, null, null)));
        Assert.Contains("Rs 500", paidLess.Message, StringComparison.Ordinal);

        // 4,500 back, a 3,000 slipper taken: 1,500 is paid back. A cashier needs a manager for that.
        var cheaper = new ExchangeRequest(Guid.CreateVersion7(), second.SaleId,
            [new ReturnLineInput(await LineIdAsync(returns, second.SaleId), 1, ReturnCondition.Resellable, "Not comfortable")],
            new CompleteSaleRequest(Guid.Empty, [new SaleLineInput(slipper, 1, 3_000m, 0)], []), till.Method(SystemPaymentMethods.Cash), null, null);
        var ask = await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => returns.ExchangeAsync(cheaper));
        Assert.Equal(Permissions.SalesApproveRefund, ask.Permission);
        Assert.Contains("Rs 1,500", ask.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() => returns.ExchangeAsync(cheaper with { Approval = OwnerApproval("wrong password") }));
        var refunded = await returns.ExchangeAsync(cheaper with { Approval = OwnerApproval() });
        Assert.Equal((3_000m, 3_000m, 1_500m, "Cash"), (refunded.NewSaleTotal, refunded.ExchangeCredit, refunded.RefundPaid, refunded.RefundMethod));
        Assert.Equal(10_500m - 1_500m, await AccountAsync(host, SystemAccounts.CashInShop));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.ExchangeCredit));
        Assert.Equal((10, 4, 4), (await OnHandAsync(till, "1056-BLK-36"), (await StockOfAsync(host, pump)), await StockOfAsync(host, slipper)));
        await SignInAsOwnerAsync(host);
        await AssertStockAgreesAsync(host);

        var receipt = await returns.GetReceiptAsync(refunded.ReturnId, again: false);
        Assert.Equal((-1_500m, "Shop Owner (admin)"), (receipt.Difference, receipt.ApprovedBy));
    }

    [Fact]
    public async Task Items_taken_in_an_exchange_come_back_as_money_only_as_far_as_money_was_paid_for_them()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);
        var bilal = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0333-4445556", 10_000m));

        async Task<ReturnResult> ExchangeAsync(Guid saleId, string newSku) => await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), saleId,
            [new ReturnLineInput(await LineIdAsync(returns, saleId), 1, ReturnCondition.Resellable, "Size does not fit")],
            Bill(Line(till, newSku, 1)) with { CustomerId = bilal.Id }, null, null, null));

        // Paid in cash, exchanged for another size, then brought back: the cash can be paid back.
        var cash = await SellAsync(till, "1056-BLK-36", 1, 4_500m, customer: bilal.Id);
        var swapped = await ExchangeAsync(cash.SaleId, "1056-BLK-37");
        Assert.Equal(4_500m, (await returns.GetSaleAsync(swapped.NewSaleId!.Value)).MoneyRefundable);
        var back = await returns.ReturnAsync(Return(till, swapped.NewSaleId.Value, await LineIdAsync(returns, swapped.NewSaleId.Value), 1));
        Assert.Equal(4_500m, back.RefundPaid);

        // Bought on the customer's account and exchanged: no cash for it, however often it is exchanged; credit is fine.
        var onAccount = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            CustomerId = bilal.Id,
            Payments = [Pay(till, SystemPaymentMethods.CustomerCredit, 4_500m)],
        });
        var first = await ExchangeAsync(onAccount.SaleId, "1056-BLK-37");
        var second = await ExchangeAsync(first.NewSaleId!.Value, "1056-BLK-36");
        var last = second.NewSaleId!.Value;
        Assert.Equal(0m, (await returns.GetSaleAsync(last)).MoneyRefundable);
        await Assert.ThrowsAsync<AppValidationException>(async () => await returns.ReturnAsync(Return(till, last, await LineIdAsync(returns, last), 1)));
        var credited = await returns.ReturnAsync(Return(till, last, await LineIdAsync(returns, last), 1, method: SystemPaymentMethods.CustomerCredit));
        Assert.Equal(4_500m, credited.RefundPaid);
        Assert.Equal(0m, Assert.Single(await till.Sales.SearchCustomersAsync("Bilal")).Balance); // the debt is cleared, no cash went out
        Assert.Equal(4_500m - 4_500m, await AccountAsync(host, SystemAccounts.CashInShop));
        await AssertStockAgreesAsync(host);
    }

    private static async Task<int> StockOfAsync(TestHost host, Guid variant)
    {
        await using var db = host.CreateDbContext();
        return await db.InventoryBalances.Where(b => b.ProductVariantId == variant).SumAsync(b => b.QuantityOnHand);
    }

    // ------------------------------------------------------------------ customer credit, policy and permissions

    [Fact]
    public async Task Customer_credit_goes_on_the_account_and_pays_for_the_next_purchase_and_credit_sales_are_never_paid_out()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);
        var bilal = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0333-4445556", 10_000m));
        var walkIn = await SellAsync(till, "1056-BLK-36", 1, 4_500m);

        // A walk-in sale can go on an account only when the customer is named.
        var noCustomer = await Assert.ThrowsAsync<AppValidationException>(() =>
            returns.ReturnAsync(Return(till, walkIn.SaleId, Guid.Empty, 1, method: SystemPaymentMethods.CustomerCredit) with { Lines = [] }));
        Assert.Contains("Choose the items", noCustomer.Message, StringComparison.Ordinal);
        var walkInLine = await LineIdAsync(returns, walkIn.SaleId);
        await Assert.ThrowsAsync<AppValidationException>(() => returns.ReturnAsync(Return(till, walkIn.SaleId, walkInLine, 1, method: SystemPaymentMethods.CustomerCredit)));
        var credited = await returns.ReturnAsync(Return(till, walkIn.SaleId, walkInLine, 1, method: SystemPaymentMethods.CustomerCredit) with { CustomerId = bilal.Id });
        Assert.Equal("Customer credit", credited.RefundMethod);
        Assert.Equal(-4_500m, Assert.Single(await till.Sales.SearchCustomersAsync("Bilal")).Balance); // credit in hand
        Assert.Equal(-4_500m, await AccountAsync(host, SystemAccounts.Customers));
        Assert.Equal(4_500m, await AccountAsync(host, SystemAccounts.CashInShop)); // no money went out

        // The credit pays for the next pair.
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 1)) with { CustomerId = bilal.Id, Payments = [Pay(till, SystemPaymentMethods.CustomerCredit, 4_500m)] });
        Assert.Equal(0m, Assert.Single(await till.Sales.SearchCustomersAsync("Bilal")).Balance);

        // 5,000 of a 9,000 sale was on credit: only the 4,000 paid in cash can come back as cash.
        var onCredit = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with
        {
            CustomerId = bilal.Id,
            Payments = [Pay(till, SystemPaymentMethods.Cash, 4_000m), Pay(till, SystemPaymentMethods.CustomerCredit, 5_000m)],
        });
        var line = await LineIdAsync(returns, onCredit.SaleId);
        Assert.Equal(4_000m, (await returns.GetSaleAsync(onCredit.SaleId)).MoneyRefundable);
        var tooMuch = await Assert.ThrowsAsync<AppValidationException>(() => returns.ReturnAsync(Return(till, onCredit.SaleId, line, 2)));
        Assert.Contains("Only Rs 4,000", tooMuch.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() => returns.ReturnAsync(Return(till, onCredit.SaleId, line, 1))); // 4,500 > 4,000
        var toAccount = await returns.ReturnAsync(Return(till, onCredit.SaleId, line, 2, method: SystemPaymentMethods.CustomerCredit));
        Assert.Equal(9_000m, toAccount.RefundPaid);
        Assert.Equal(5_000m - 9_000m, Assert.Single(await till.Sales.SearchCustomersAsync("Bilal")).Balance); // the debt cleared, 4,000 in hand
    }

    [Fact]
    public async Task The_return_policy_period_and_refund_limit_need_approval_and_only_permitted_staff_refund()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);
        var settings = host.Get<SystemSettingsService>();

        // The shop's period is not assumed: until it is set, nothing about age is checked.
        Assert.Equal(ReturnPolicy.Default, await settings.GetReturnPolicyAsync());
        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveReturnPolicyAsync(ReturnPolicy.Default with { ReturnDays = -1 }));
        await settings.SaveReturnPolicyAsync(new ReturnPolicy(7, 14, 1_000m, true, null));
        Assert.Equal(new ReturnPolicy(7, 14, 1_000m, true, null), await settings.GetReturnPolicyAsync());
        Assert.Contains("refunds within 7 days", (await LastSettingsAuditAsync(host))!, StringComparison.Ordinal);

        var sale = await SellAsync(till, "1056-BLK-36", 2, 9_000m);
        var line = await LineIdAsync(returns, sale.SaleId);

        // A cashier may not refund at all; a manager may.
        await SignInAsCashierAsync(host);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => returns.ReturnAsync(Return(till, sale.SaleId, line, 1)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => settings.SaveReturnPolicyAsync(ReturnPolicy.Default));
        var desk = await returns.GetDeskAsync();
        Assert.Equal((false, true, false), (desk.CanReturn, desk.CanExchange, desk.CanApproveRefunds));
        Assert.DoesNotContain(desk.RefundMethods, m => m.Kind is PaymentKind.GiftCard or PaymentKind.ExchangeCredit);

        // Ten days later the sale is outside the 7-day refund period but inside the 14-day exchange period.
        host.Clock.Advance(TimeSpan.FromDays(10));
        await SignInAsOwnerAsync(host);
        var details = await returns.GetSaleAsync(sale.SaleId);
        Assert.Equal((10, false, true), (details.DaysSinceSale, details.WithinReturnPeriod, details.WithinExchangePeriod));
        var manager = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Manager);
        await host.CreateAndSignInAsync("manager1", manager);
        var lateRefund = await returns.ReturnAsync(Return(till, sale.SaleId, line, 1)); // a manager holds "Approve refund"
        Assert.Equal(4_500m, lateRefund.RefundPaid);

        // A sales clerk with "Process return" but not "Approve refund" needs a manager beyond the period or the limit.
        await SignInAsOwnerAsync(host);
        var roles = host.Get<RoleManagementService>();
        var clerkRole = await roles.CreateRoleAsync("Returns clerk", "Takes returns");
        await roles.SetPermissionsAsync(clerkRole, [Permissions.SalesCreate, Permissions.SalesReturn]);
        await host.CreateAndSignInAsync("clerk", clerkRole);
        var late = await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => returns.ReturnAsync(Return(till, sale.SaleId, line, 1)));
        Assert.Contains("10 days ago", late.Message, StringComparison.Ordinal);
        Assert.Contains("above Rs 1,000", late.Message, StringComparison.Ordinal);
        var approved = await returns.ReturnAsync(Return(till, sale.SaleId, line, 1) with { Approval = OwnerApproval() });
        Assert.Equal(0, (await returns.GetSaleAsync(sale.SaleId)).Lines[0].Returnable);
        await using var db = host.CreateDbContext();
        Assert.NotNull((await db.SaleReturns.SingleAsync(r => r.Id == approved.ReturnId)).ApprovalId);
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.CashInShop));

        // A shop that gives no money back offers only the customer's account.
        await SignInAsOwnerAsync(host);
        await settings.SaveReturnPolicyAsync(ReturnPolicy.Default with { MoneyRefunds = false });
        Assert.Equal([SystemPaymentMethods.CustomerCredit], (await returns.GetDeskAsync()).RefundMethods.Select(m => m.Name));
        var another = await SellAsync(till, "1056-BLK-37", 1, 4_500m);
        var noMoney = await Assert.ThrowsAsync<AppValidationException>(() => returns.ReturnAsync(Return(till, another.SaleId, Guid.Empty, 1) with
        {
            Lines = [new ReturnLineInput(Guid.Empty, 0, ReturnCondition.Resellable, "x")],
        }));
        Assert.Contains("Choose the items", noMoney.Message, StringComparison.Ordinal);
        var refused = await Assert.ThrowsAsync<AppValidationException>(async () =>
            await returns.ReturnAsync(Return(till, another.SaleId, await LineIdAsync(returns, another.SaleId), 1)));
        Assert.Contains("no money back", refused.Message, StringComparison.Ordinal);
    }

    private static async Task<string?> LastSettingsAuditAsync(TestHost host)
    {
        await using var db = host.CreateDbContext();
        return await db.AuditLogs.Where(a => a.Action == AuditActions.SettingsChanged).OrderByDescending(a => a.OccurredAtUtc).Select(a => a.Details).FirstAsync();
    }

    // ------------------------------------------------------------------ receipts and report

    [Fact]
    public async Task The_returns_report_totals_refunds_reasons_and_conditions_and_a_cashier_sees_only_their_own()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);
        var one = await SellAsync(till, "1056-BLK-36", 3, 13_500m);
        var two = await SellAsync(till, "1056-BLK-37", 1, 4_500m);
        var refund = await returns.ReturnAsync(Return(till, one.SaleId, await LineIdAsync(returns, one.SaleId), 2, ReturnCondition.Damaged, reason: "Faulty or damaged"));
        await SignInAsCashierAsync(host);
        var exchange = await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), two.SaleId,
            [new ReturnLineInput(await LineIdAsync(returns, two.SaleId), 1, ReturnCondition.Resellable, "Size does not fit")],
            Bill(Line(till, "1056-BLK-36", 1)), null, null, null));

        // The cashier sees only their own exchange of today, without costs.
        var own = await returns.GetReturnsAsync(new ReturnQuery());
        Assert.True(own.OnlyOwnToday);
        Assert.Equal(["SR-000002"], own.Returns.Select(r => r.Number));
        Assert.Null(own.CostReturned);

        // The cashier may print the receipt again right away, but not the owner's return.
        Assert.True((await returns.GetReceiptAsync(exchange.ReturnId, again: true)).IsReprint);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => returns.GetReceiptAsync(refund.ReturnId, again: true));

        await SignInAsOwnerAsync(host);
        var report = await returns.GetReturnsAsync(new ReturnQuery());
        Assert.False(report.OnlyOwnToday);
        Assert.Equal((2, 1, 3, 9_000m + 4_500m, 9_000m, 0m, 4_500m), (report.Count, report.Exchanges, report.Pieces, report.Value, report.RefundedMoney,
            report.RefundedToAccounts, report.ExchangedValue));
        Assert.Equal(3m * 100 / 5, report.ReturnRatePercent); // 3 of the 5 pieces sold today (3 + 1 + 1 in the exchange)
        Assert.Equal(3 * 2_500m, report.CostReturned);
        Assert.Equal([("Faulty or damaged", 2), ("Size does not fit", 1)], report.ByReason.Select(r => (r.Name, r.Pieces)));
        Assert.Equal([("Damaged", 2), ("Resellable", 1)], report.ByCondition.Select(r => (r.Name, r.Pieces)));
        Assert.Equal([("Cash", 9_000m), ("Exchange", 4_500m)], report.ByRefund.Select(r => (r.Name, r.Amount)));
        Assert.Equal(("1056 Ladies Formal Heel", 3), (report.ByArticle.Single().Name, report.ByArticle.Single().Pieces));
        var item = report.Returns.Single(r => r.Number == "SR-000002");
        Assert.Equal(("DH-000002", "EX-000001", "DH-000003", "Exchange"), (item.OriginalNumber, item.ExchangeNumber, item.NewSaleNumber, item.How));
        Assert.Equal(["SR-000001"], (await returns.GetReturnsAsync(new ReturnQuery(Search: "dh-000001"))).Returns.Select(r => r.Number));
        await using var db = host.CreateDbContext();
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.ReturnReceiptPrinted));
    }

    [Fact]
    public async Task Staff_without_return_or_exchange_permission_cannot_open_the_returns_desk()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await DeskAsync(host);
        var sale = await SellAsync(till, "1056-BLK-36", 1, 4_500m);
        var line = await LineIdAsync(returns, sale.SaleId);
        var auditor = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Auditor);
        await host.CreateAndSignInAsync("auditor1", auditor);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => returns.GetDeskAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => returns.FindSalesAsync(new ReturnSearch("DH")));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => returns.GetReturnsAsync(new ReturnQuery()));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => returns.ReturnAsync(Return(till, sale.SaleId, line, 1)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), sale.SaleId,
            [new ReturnLineInput(line, 1, ReturnCondition.Resellable, "Size does not fit")], Bill(Line(till, "1056-BLK-37", 1)), null, null, null)));
        Assert.Equal(9, await OnHandAsync(till, "1056-BLK-36"));
    }
}
