using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The point of sale end to end: finding articles, completing sales with every way of paying, change, discounts and
/// approvals, credit and partial payment, gift cards, held bills, receipts and reprints, the sale history, and what a
/// cashier may and may not see. Each completed sale moves stock, payments and the accounts together, exactly once.
/// </summary>
public sealed class SalesTests
{
    internal const decimal Retail = 4_500m;

    internal sealed record Till(TestHost Host, InventoryManagementTests.Shop Shop, SaleService Sales, TillInfo Info)
    {
        public Guid Method(string name) => Info.PaymentMethods.Single(m => m.Name == name).Id;

        public Guid Variant(string sku) => Shop.Variants[sku];
    }

    /// <summary>
    /// Article 1056 (retail 4,500, cost 2,500) with 10 pairs of Black 36 and 5 of Black 37 in stock; signed in as the
    /// owner, with a shift open on the counter (Rs 10,000 counted in the drawer).
    /// </summary>
    internal static async Task<Till> TillAsync(TestHost host, bool openShift = true)
    {
        var shop = await InventoryManagementTests.ShopAsync(host);
        await host.Get<StockService>().PostOpeningStockAsync(new OpeningStockRequest(shop.Heel, shop.Warehouse,
            [new OpeningStockLine(shop.Variants["1056-BLK-36"], 10), new OpeningStockLine(shop.Variants["1056-BLK-37"], 5)]));
        if (openShift)
        {
            await OpenShiftAsync(host);
        }

        var sales = host.Get<SaleService>();
        return new Till(host, shop, sales, await sales.GetTillAsync());
    }

    internal const decimal OpeningCash = 10_000m;

    /// <summary>Opens a shift on the counter as the person signed in, with <paramref name="cash"/> counted as a total.</summary>
    internal static Task<ShiftSummary> OpenShiftAsync(TestHost host, decimal cash = OpeningCash) =>
        host.Get<ShiftService>().OpenShiftAsync(new OpenShiftRequest(CashCountInput.Total(cash)));

    internal static SaleLineInput Line(Till till, string sku, int quantity, decimal price = Retail, decimal discount = 0) =>
        new(till.Variant(sku), quantity, price, discount);

    internal static SalePaymentInput Pay(Till till, string method, decimal amount, string? reference = null, string? giftCard = null) =>
        new(till.Method(method), amount, reference, giftCard);

    internal static CompleteSaleRequest Bill(params SaleLineInput[] lines) => new(Guid.CreateVersion7(), lines, []);

    internal static async Task<decimal> AccountAsync(TestHost host, string code)
    {
        await using var db = host.CreateDbContext();
        var account = await db.Accounts.SingleAsync(a => a.Code == code);
        var lines = await db.JournalEntryLines.Where(l => l.AccountId == account.Id).Select(l => new { l.Debit, l.Credit }).ToListAsync();
        return lines.Sum(l => l.Debit - l.Credit);
    }

    internal static async Task<int> OnHandAsync(Till till, string sku) =>
        (await InventoryManagementTests.BalanceAsync(till.Shop, sku)).QuantityOnHand;

    internal static async Task AssertStockAgreesAsync(TestHost host)
    {
        var stock = await host.Get<StockReportService>().ReconcileAsync();
        Assert.True(stock.IsBalanced, string.Join("; ", stock.Issues.Select(i => $"{i.Check} {i.Item}: {i.Expected} vs {i.Actual}")));
    }

    private static async Task<int> SalesCountAsync(TestHost host)
    {
        await using var db = host.CreateDbContext();
        return await db.Sales.CountAsync();
    }

    internal static async Task SignInAsCashierAsync(TestHost host, string username = "cashier")
    {
        var role = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Cashier);
        await host.CreateAndSignInAsync(username, role);
    }

    internal static Task SignInAsOwnerAsync(TestHost host) => ProductCatalogTests.SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);

    internal static ManagerApprovalRequest OwnerApproval(string? password = null) =>
        new(string.Empty, string.Empty, TestHost.AdminUsername, password ?? TestHost.AdminPassword, "Regular customer");

    // ------------------------------------------------------------------ finding articles

    [Fact]
    public async Task The_article_number_finds_the_article_with_its_sizes_colours_stock_and_price_but_never_its_cost()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);

        var found = await till.Sales.LookupAsync(" 1056 ");
        var article = Assert.IsType<TillArticle>(found.Article);
        Assert.Empty(found.Matches);
        Assert.Equal(("1056", "Ladies Formal Heel", "Stylo", 6), (article.ArticleNumber, article.Name, article.Brand, article.Variants.Count));
        Assert.Null(article.ScannedVariantId);
        var black36 = article.Variants.Single(v => v.Sku == "1056-BLK-36");
        Assert.Equal(("Black", "36", 10, Retail, true), (black36.Colour, black36.Size, black36.Available, black36.RetailPrice, black36.CanSell));
        Assert.False(article.Variants.Single(v => v.Sku == "1056-BEI-38").CanSell); // none in stock: shown but marked
        Assert.Equal(["Beige", "Black"], article.Variants.Select(v => v.Colour).Distinct());
        // The till's article has no cost or profit at all: the types carry none.
        Assert.DoesNotContain(typeof(TillVariant).GetProperties(), p => p.Name.Contains("Cost", StringComparison.Ordinal));

        // A barcode or item code also picks the size and colour; part of a number or name gives a list.
        var scanned = await till.Sales.LookupAsync("1056-blk-37");
        Assert.Equal(till.Variant("1056-BLK-37"), scanned.Article!.ScannedVariantId);
        await host.Get<ProductService>().CreateAsync(new ProductInput("1057", "Ladies Formal Pump", (await host.Get<ProductService>().GetDetailsAsync(till.Shop.Heel)).CategoryId,
            2_000m, 3_000m), new VariantPlan(SizeSystem.EU, ["Red"], ["37"]));
        var list = await till.Sales.LookupAsync("ladies");
        Assert.Null(list.Article);
        Assert.Equal(["1056", "1057"], list.Matches.Select(m => m.ArticleNumber).Order());
        Assert.Equal(10 + 5, list.Matches.Single(m => m.ArticleNumber == "1056").Available);
        Assert.Equal(3_000m, (await till.Sales.GetArticleAsync(list.Matches.Single(m => m.ArticleNumber == "1057").ProductId)).Variants.Single().RetailPrice);
        Assert.Empty((await till.Sales.LookupAsync("nothing like this")).Matches);
    }

    // ------------------------------------------------------------------ completing sales

    [Fact]
    public async Task A_cash_sale_moves_stock_records_its_cost_gives_change_and_posts_the_accounts_once()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var request = Bill(Line(till, "1056-BLK-36", 2)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 10_000m)] };

        var result = await till.Sales.CompleteAsync(request);

        Assert.Equal(("DH-000001", 2, 9_000m, 10_000m, 1_000m, 0m, false),
            (result.Number, result.Pieces, result.Total, result.Paid, result.Change, result.OnCredit, result.AlreadyRecorded));
        Assert.Equal(8, await OnHandAsync(till, "1056-BLK-36"));
        Assert.Equal(9_000m, await AccountAsync(host, SystemAccounts.CashInShop)); // 10,000 taken, 1,000 given back
        Assert.Equal(-9_000m, await AccountAsync(host, SystemAccounts.Sales));
        Assert.Equal(5_000m, await AccountAsync(host, SystemAccounts.CostOfGoodsSold));
        Assert.Equal(25_000m + 12_500m - 5_000m, await AccountAsync(host, SystemAccounts.Inventory));
        await AssertStockAgreesAsync(host);

        await using (var db = host.CreateDbContext())
        {
            var sale = await db.Sales.Include(s => s.Lines).Include(s => s.Payments).SingleAsync();
            Assert.Equal((DocumentStatus.Posted, SalePriceLevel.Retail, (Guid?)null), (sale.Status, sale.PriceLevel, sale.CustomerId));
            Assert.Equal(2_500m, Assert.Single(sale.Lines).UnitCost); // the historical cost, for profit reports later
            Assert.Equal((PaymentKind.Cash, 10_000m), (Assert.Single(sale.Payments).Kind, sale.Payments.Single().Amount));
            Assert.Equal("DH-000001", (await db.InventoryTransactions.SingleAsync(t => t.SourceDocumentType == DocumentType.Sale)).SourceDocumentNumber);
            Assert.Equal(1, await db.JournalEntries.CountAsync(j => j.SourceDocumentType == DocumentType.Sale));
            Assert.Contains("change Rs 1,000", (await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.SaleCompleted)).Details, StringComparison.Ordinal);

            // A completed sale can never be changed or deleted, not even directly in the database.
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"Sales\" SET \"Notes\" = 'x'"));
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"SaleLines\""));
        }

        // Pressing Complete again (a double click, or a retry after a printer error) returns the same sale.
        var again = await till.Sales.CompleteAsync(request);
        Assert.Equal((result.SaleId, "DH-000001", true, 1_000m), (again.SaleId, again.Number, again.AlreadyRecorded, again.Change));
        Assert.Equal(8, await OnHandAsync(till, "1056-BLK-36"));
        Assert.Equal(1, await SalesCountAsync(host));

        // The next bill takes the next number.
        var next = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] });
        Assert.Equal(("DH-000002", 0m), (next.Number, next.Change));
    }

    [Fact]
    public async Task A_sale_that_breaks_a_rule_is_refused_and_changes_nothing()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var cash = Pay(till, SystemPaymentMethods.Cash, 100_000m);

        // More than is in stock, an empty bill, a changed price, the same item twice, a zero quantity.
        var tooMany = await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 6)) with { Payments = [cash] }));
        Assert.Contains("5", tooMany.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill() with { Payments = [cash] }));
        var price = await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1, price: 4_000m)) with { Payments = [cash] }));
        Assert.Contains("4,500", price.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() =>
            till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1), Line(till, "1056-BLK-36", 1)) with { Payments = [cash] }));
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 0)) with { Payments = [cash] }));

        // Not enough paid; a card or wallet cannot pay more than the bill (only cash gives change).
        var shortPaid = await Assert.ThrowsAsync<AppValidationException>(() =>
            till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 4_000m)] }));
        Assert.Contains("Rs 500", shortPaid.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() =>
            till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.DebitCard, 5_000m, "7781")] }));

        // A full card number is never accepted; wallets and bank transfers need their transaction number.
        var card = await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            Payments = [Pay(till, SystemPaymentMethods.CreditCard, Retail, "4111 1111 1111 1111")],
        }));
        Assert.Contains("card number", card.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() =>
            till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Easypaisa, Retail)] }));

        // A cheque is for suppliers only.
        Assert.DoesNotContain(till.Info.PaymentMethods, m => m.Name == SystemPaymentMethods.Cheque);

        Assert.Equal(0, await SalesCountAsync(host));
        Assert.Equal((10, 5), (await OnHandAsync(till, "1056-BLK-36"), await OnHandAsync(till, "1056-BLK-37")));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.Sales));
    }

    [Fact]
    public async Task A_split_payment_records_each_part_in_its_own_account()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);

        // 3 pairs = 13,500: debit card 5,000 (slip 004512), Easypaisa 3,000, cash 6,000 → change 500.
        var result = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2), Line(till, "1056-BLK-37", 1)) with
        {
            Payments =
            [
                Pay(till, SystemPaymentMethods.DebitCard, 5_000m, "004512"),
                Pay(till, SystemPaymentMethods.Easypaisa, 3_000m, "EP-99812"),
                Pay(till, SystemPaymentMethods.Cash, 6_000m),
            ],
        });

        Assert.Equal((13_500m, 14_000m, 500m), (result.Total, result.Paid, result.Change));
        Assert.Equal(5_000m, await AccountAsync(host, SystemAccounts.Bank));
        Assert.Equal(3_000m, await AccountAsync(host, SystemAccounts.MobileWallets));
        Assert.Equal(5_500m, await AccountAsync(host, SystemAccounts.CashInShop));
        Assert.Equal(-13_500m, await AccountAsync(host, SystemAccounts.Sales));

        var receipt = await till.Sales.GetReceiptAsync(result.SaleId, again: false);
        Assert.Equal(["Debit card", "Easypaisa", "Cash"], receipt.Payments.Select(p => p.Method));
        Assert.Equal("004512", receipt.Payments[0].Reference);
        Assert.Equal((3, 500m, false), (receipt.Pieces, receipt.Change, receipt.IsReprint));
    }

    // ------------------------------------------------------------------ discounts

    [Fact]
    public async Task Item_and_bill_discounts_are_spread_over_the_items_and_large_ones_need_a_manager()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);

        // The owner may give any discount: 500 off one item and 1,000 off the bill (spread 4,000 : 4,500).
        var owner = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1, discount: 500m), Line(till, "1056-BLK-37", 1)) with
        {
            BillDiscount = 1_000m,
            Payments = [Pay(till, SystemPaymentMethods.Cash, 7_500m)],
        });
        Assert.Equal(7_500m, owner.Total);
        await using (var db = host.CreateDbContext())
        {
            var sale = await db.Sales.Include(s => s.Lines).SingleAsync();
            Assert.Equal((500m, 1_000m, 1_500m, (Guid?)null), (sale.LineDiscountTotal, sale.BillDiscount, sale.TotalDiscount, sale.DiscountApprovalId));
            Assert.Equal([470.59m, 529.41m], sale.Lines.OrderBy(l => l.LineNumber).Select(l => l.BillDiscountShare));
            Assert.Equal(7_500m, sale.Lines.Sum(l => l.NetAmount));
        }

        // A cashier may not give a discount alone: a manager approves it with their password.
        await SignInAsCashierAsync(host);
        var request = Bill(Line(till, "1056-BLK-36", 1)) with { BillDiscount = 200m, Payments = [Pay(till, SystemPaymentMethods.Cash, 4_300m)] };
        var needed = await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => till.Sales.CompleteAsync(request));
        Assert.Equal(Permissions.SalesDiscountOverride, needed.Permission);
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(request with { DiscountApproval = OwnerApproval("wrong-password") }));
        Assert.Equal(1, await SalesCountAsync(host));

        var approved = await till.Sales.CompleteAsync(request with { DiscountApproval = OwnerApproval() });
        Assert.Equal(4_300m, approved.Total);
        var details = await till.Sales.GetSaleAsync(approved.SaleId);
        Assert.Equal("Shop Owner (admin)", details.DiscountApprovedBy);
        Assert.Null(details.Cost); // a cashier never sees cost or profit
        Assert.Null(details.Profit);

        // A supervisor who may give discounts gives up to the shop's limit (10%) alone; more needs a manager.
        await SignInAsOwnerAsync(host);
        await using (var db = host.CreateDbContext())
        {
            var role = new Role("Supervisor", "Till supervisor", isSystem: false);
            role.Grant(Permissions.SalesCreate);
            role.Grant(Permissions.SalesDiscount);
            db.Roles.Add(role);
            await db.SaveChangesAsync();
            await host.CreateAndSignInAsync("supervisor", role.Id);
        }

        var tenPercent = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1, discount: 450m)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 4_050m)] });
        Assert.Equal(4_050m, tenPercent.Total);
        var tooMuch = await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() =>
            till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1, discount: 451m)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 4_049m)] }));
        Assert.Contains("10%", tooMuch.Message, StringComparison.Ordinal);

        // More than the bill is never possible.
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            BillDiscount = 4_600m,
            DiscountApproval = OwnerApproval(),
            Payments = [Pay(till, SystemPaymentMethods.Cash, 1m)],
        }));
    }

    [Fact]
    public async Task Wholesale_prices_and_tax_categories_are_applied_by_the_till()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await InventoryManagementTests.ShopAsync(host);
        var products = host.Get<ProductService>();
        var category = (await products.GetDetailsAsync(shop.Heel)).CategoryId;
        var sandal = await products.CreateAsync(new ProductInput("2001", "Kids Sandal", category, 800m, 1_180m, WholesalePrice: 1_000m),
            new VariantPlan(SizeSystem.EU, ["Blue"], ["37"]));
        var variant = Assert.Single((await products.GetDetailsAsync(sandal)).Variants).Id;
        await host.Get<StockService>().PostOpeningStockAsync(new OpeningStockRequest(sandal, shop.Warehouse, [new OpeningStockLine(variant, 20)]));
        await using (var db = host.CreateDbContext())
        {
            // Sales tax of 18%, included in the price.
            var organization = await db.Organizations.SingleAsync();
            var tax = new TaxCategory(organization.Id, "GST 18%", 18m, pricesIncludeTax: true);
            db.TaxCategories.Add(tax);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Products\" SET \"TaxCategoryId\" = {tax.Id} WHERE \"Id\" = {sandal}");
        }

        await TaxTests.RegisterForSalesTaxAsync(host); // sales tax is charged only by a business registered for it

        await OpenShiftAsync(host);
        var sales = host.Get<SaleService>();
        var till = await sales.GetTillAsync();
        var cash = till.PaymentMethods.Single(m => m.Name == SystemPaymentMethods.Cash).Id;
        var article = (await sales.LookupAsync("2001")).Article!;
        Assert.Equal((1_180m, 1_000m, true, 18m), (article.Variants[0].RetailPrice, article.Variants[0].WholesalePrice, article.HasWholesalePrice, article.TaxRatePercent));

        // A retail price on a wholesale bill is refused; the wholesale price is accepted.
        var request = new CompleteSaleRequest(Guid.CreateVersion7(), [new SaleLineInput(variant, 10, 1_180m)], [new SalePaymentInput(cash, 10_000m)],
            PriceLevel: SalePriceLevel.Wholesale);
        await Assert.ThrowsAsync<AppValidationException>(() => sales.CompleteAsync(request));
        var result = await sales.CompleteAsync(request with { Lines = [new SaleLineInput(variant, 10, 1_000m)] });
        Assert.Equal(10_000m, result.Total);

        // Tax inside 10,000 at 18%: 1,525.42 to Sales tax payable, the rest is sales.
        var receipt = await sales.GetReceiptAsync(result.SaleId, again: false);
        Assert.Equal((1_525.42m, SalePriceLevel.Wholesale), (receipt.Tax, receipt.PriceLevel));
        Assert.Equal(-1_525.42m, await AccountAsync(host, SystemAccounts.SalesTax));
        Assert.Equal(-8_474.58m, await AccountAsync(host, SystemAccounts.WholesaleSales));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.Sales));
    }

    // ------------------------------------------------------------------ customers and credit

    [Fact]
    public async Task Credit_and_partial_payment_need_a_customer_within_their_credit_limit()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bill = Bill(Line(till, "1056-BLK-36", 2)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 5_000m), Pay(till, SystemPaymentMethods.CustomerCredit, 4_000m)] };

        // A walk-in customer cannot buy on credit.
        var walkIn = await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(bill));
        Assert.Contains("customer", walkIn.Message, StringComparison.Ordinal);

        // A cashier registers a customer but cannot give them credit.
        await SignInAsCashierAsync(host);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => till.Sales.AddCustomerAsync(new NewCustomerRequest("Ayesha Khan", "0300-1112223", 10_000m)));
        var ayesha = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Ayesha Khan", "0300-1112223"));
        Assert.Equal(("C0001", 0m), (ayesha.Code, ayesha.CreditLimit));
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.AddCustomerAsync(new NewCustomerRequest("Another", "0300 111 2223")));
        var noCredit = await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(bill with { CustomerId = ayesha.Id }));
        Assert.Contains("may not buy on credit", noCredit.Message, StringComparison.Ordinal);

        // The owner registers a customer with a limit of 10,000: 4,000 of a 9,000 bill on credit is fine.
        await SignInAsOwnerAsync(host);
        var bilal = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0333-4445556", 10_000m));
        var first = await till.Sales.CompleteAsync(bill with { CustomerId = bilal.Id });
        Assert.Equal((9_000m, 5_000m, 4_000m, 0m), (first.Total, first.Paid - first.OnCredit, first.OnCredit, first.Change));
        Assert.Equal(4_000m, await AccountAsync(host, SystemAccounts.Customers));
        var found = Assert.Single(await till.Sales.SearchCustomersAsync("4445556"));
        Assert.Equal((4_000m, 6_000m), (found.Balance, found.AvailableCredit));

        // 7,000 more would pass the limit: refused, with what is left.
        var over = await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with
        {
            CustomerId = bilal.Id,
            Payments = [Pay(till, SystemPaymentMethods.Cash, 2_000m), Pay(till, SystemPaymentMethods.CustomerCredit, 7_000m)],
        }));
        Assert.Contains("Rs 6,000", over.Message, StringComparison.Ordinal);
        Assert.Equal(8, await OnHandAsync(till, "1056-BLK-36"));

        var receipt = await till.Sales.GetReceiptAsync(first.SaleId, again: false);
        Assert.Equal(("Bilal Ahmed", 4_000m), (receipt.Customer, receipt.OnCredit));
        Assert.Equal(["Ayesha Khan", "Bilal Ahmed"], (await till.Sales.SearchCustomersAsync(null)).Select(c => c.Name));
    }

    [Fact]
    public async Task A_gift_card_pays_up_to_its_balance()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await using (var db = host.CreateDbContext())
        {
            var organization = await db.Organizations.SingleAsync();
            var card = new GiftCard(organization.Id, "GC1001", new DateOnly(2026, 12, 1), null, null);
            db.GiftCards.Add(card);
            db.GiftCardTransactions.Add(card.Record(GiftCardTransactionType.Issue, 5_000m, host.Clock.GetUtcNow().UtcDateTime, null, null));
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            Payments = [Pay(till, SystemPaymentMethods.GiftCard, Retail, giftCard: "GC9999")],
        }));
        var result = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            Payments = [Pay(till, SystemPaymentMethods.GiftCard, Retail, giftCard: "gc1001")],
        });
        Assert.Equal(Retail, result.Total);
        var tooMuch = await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            Payments = [Pay(till, SystemPaymentMethods.GiftCard, Retail, giftCard: "GC1001")],
        }));
        Assert.Contains("Rs 500", tooMuch.Message, StringComparison.Ordinal);

        await using (var db = host.CreateDbContext())
        {
            var card = await db.GiftCards.SingleAsync();
            Assert.Equal(500m, card.Balance);
            var redeemed = await db.GiftCardTransactions.SingleAsync(t => t.Type == GiftCardTransactionType.Redeem);
            Assert.Equal(result.SaleId, redeemed.SaleId);
        }

        Assert.Equal(Retail, await AccountAsync(host, SystemAccounts.GiftCards));
    }

    // ------------------------------------------------------------------ held bills and cancelling

    [Fact]
    public async Task A_held_bill_keeps_its_pieces_until_it_is_resumed_or_thrown_away()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await SignInAsCashierAsync(host);

        var first = await till.Sales.HoldAsync(new HoldRequest([new HeldLine(till.Variant("1056-BLK-37"), 4, Retail, 0)], 0, null, SalePriceLevel.Retail, "Lady in red"));
        var second = await till.Sales.HoldAsync(new HoldRequest([new HeldLine(till.Variant("1056-BLK-36"), 1, Retail, 0)], 0, null, SalePriceLevel.Retail, null));
        var held = await till.Sales.GetHeldAsync();
        Assert.Equal(["Lady in red", "Bill of 10:00 AM"], held.Select(h => h.Label));
        Assert.Equal((4, 18_000m, "cashier"), (held[0].Pieces, held[0].Total, held[0].HeldBy));

        // The 4 pairs are kept aside: only 1 can be sold meanwhile.
        Assert.Equal(1, (await till.Sales.LookupAsync("1056")).Article!.Variants.Single(v => v.Sku == "1056-BLK-37").Available);
        await Assert.ThrowsAsync<AppValidationException>(() =>
            till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 2)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 9_000m)] }));

        // Resumed: back on the screen, the pieces released, then sold.
        var resumed = await till.Sales.ResumeAsync(first);
        var line = Assert.Single(resumed.Lines);
        Assert.Equal(("1056", "Black / 37", 4, Retail), (line.Article.ArticleNumber, line.Variant.Label, line.Quantity, line.UnitPrice));
        Assert.Empty(resumed.Notes);
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.ResumeAsync(first));
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 4)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 18_000m)] });
        Assert.Equal(1, await OnHandAsync(till, "1056-BLK-37"));

        // A cashier cannot throw a held bill away alone.
        await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => till.Sales.DiscardHeldAsync(second, null));
        await till.Sales.DiscardHeldAsync(second, OwnerApproval());
        Assert.Empty(await till.Sales.GetHeldAsync());
        Assert.Equal(10, (await till.Sales.LookupAsync("1056")).Article!.Variants.Single(v => v.Sku == "1056-BLK-36").Available);

        // Cancelling an unpaid bill on the screen also needs a manager, and is recorded.
        await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => till.Sales.CancelDraftAsync(2, 9_000m, null));
        await till.Sales.CancelDraftAsync(2, 9_000m, OwnerApproval());
        await using var db = host.CreateDbContext();
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.SaleHeld && a.Details!.Contains("Lady in red")));
        Assert.Contains("approved by Shop Owner", (await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.HeldSaleDiscarded)).Details, StringComparison.Ordinal);
        Assert.Contains("Rs 9,000", (await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.SaleDraftCancelled)).Details, StringComparison.Ordinal);
        Assert.Equal(0, await db.InventoryReservations.CountAsync(r => r.ReleasedAtUtc == null));
    }

    [Fact]
    public async Task A_resumed_bill_shows_todays_price_and_leaves_out_items_no_longer_sold()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var held = await till.Sales.HoldAsync(new HoldRequest(
            [new HeldLine(till.Variant("1056-BLK-36"), 1, Retail, 100m), new HeldLine(till.Variant("1056-BLK-37"), 1, Retail, 0)], 0, null, SalePriceLevel.Retail, "Later"));
        await using (var db = host.CreateDbContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ProductVariants\" SET \"SalePrice\" = 500000 WHERE \"Id\" = {till.Variant("1056-BLK-36")}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ProductVariants\" SET \"IsActive\" = 0 WHERE \"Id\" = {till.Variant("1056-BLK-37")}");
        }

        var resumed = await till.Sales.ResumeAsync(held);
        var line = Assert.Single(resumed.Lines);
        Assert.Equal((5_000m, 100m), (line.UnitPrice, line.Discount));
        Assert.Equal(2, resumed.Notes.Count);
        Assert.Contains(resumed.Notes, n => n.Contains("Rs 5,000", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ receipts and history

    [Fact]
    public async Task A_cashier_prints_their_receipt_right_after_the_sale_and_later_copies_need_permission()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await SignInAsCashierAsync(host);
        var sale = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 5_000m)] });
        Assert.Equal(sale.SaleId, await till.Sales.GetLastSaleIdAsync());

        // Right after the sale (also when the first print failed) the cashier may print it.
        var receipt = await till.Sales.GetReceiptAsync(sale.SaleId, again: false);
        Assert.Equal(("DH-000001", "cashier", 1, 500m), (receipt.Number, receipt.Cashier, receipt.Pieces, receipt.Change));
        var line = Assert.Single(receipt.Lines);
        Assert.Equal(("1056", "Ladies Formal Heel", "Black / 36", Retail), (line.ArticleNumber, line.Name, line.Item, line.Total));
        Assert.True((await till.Sales.GetReceiptAsync(sale.SaleId, again: true)).IsReprint);

        // Later it is a reprint: refused without the permission.
        host.Clock.Advance(TimeSpan.FromMinutes(16));
        var refused = await Assert.ThrowsAsync<PermissionDeniedException>(() => till.Sales.GetReceiptAsync(sale.SaleId, again: true));
        Assert.Equal(Permissions.SalesReprint, refused.Permission);

        await SignInAsOwnerAsync(host);
        Assert.True((await till.Sales.GetReceiptAsync(sale.SaleId, again: true)).IsReprint);
        await using var db = host.CreateDbContext();
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.ReceiptPrinted && a.EntityId == sale.SaleId.ToString()));
    }

    [Fact]
    public async Task A_cashier_sees_only_their_own_sales_of_today_without_profit()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var ownerSale = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] });

        await SignInAsCashierAsync(host);
        var mine = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with { Payments = [Pay(till, SystemPaymentMethods.DebitCard, 9_000m, "1234")] });
        var history = await till.Sales.GetSalesAsync(new SaleQuery(From: new DateOnly(2020, 1, 1)));
        var only = Assert.Single(history.Sales);
        Assert.Equal((mine.SaleId, 2, 9_000m, "Debit card", (decimal?)null), (only.Id, only.Pieces, only.Total, only.PaidBy, only.Profit));
        Assert.True(history.OnlyOwnToday);
        Assert.False(history.ShowsProfit);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => till.Sales.GetSaleAsync(ownerSale.SaleId));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => till.Sales.GetReceiptAsync(ownerSale.SaleId, again: true));

        // Tomorrow the cashier's list starts empty.
        host.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Empty((await till.Sales.GetSalesAsync(new SaleQuery())).Sales);

        // The owner sees every sale, with profit (price less the cost recorded at the time of sale).
        await SignInAsOwnerAsync(host);
        var all = await till.Sales.GetSalesAsync(new SaleQuery());
        Assert.Equal((2, false, true), (all.Sales.Count, all.OnlyOwnToday, all.ShowsProfit));
        Assert.Equal(4_000m, all.Sales.Single(s => s.Id == mine.SaleId).Profit);
        Assert.Equal(13_500m, all.Total);
        Assert.Single((await till.Sales.GetSalesAsync(new SaleQuery(Search: "dh-000002"))).Sales);
        Assert.Empty((await till.Sales.GetSalesAsync(new SaleQuery(From: new DateOnly(2026, 12, 14)))).Sales);
        var details = await till.Sales.GetSaleAsync(mine.SaleId);
        Assert.Equal((5_000m, 4_000m), (details.Cost, details.Profit));
    }

    // ------------------------------------------------------------------ permissions

    [Fact]
    public async Task Selling_needs_the_new_sale_permission_and_holding_needs_its_own()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var auditor = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Auditor);
        await host.CreateAndSignInAsync("auditor", auditor);

        await Assert.ThrowsAsync<PermissionDeniedException>(() => till.Sales.GetTillAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => till.Sales.LookupAsync("1056"));
        await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] }));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => till.Sales.GetSalesAsync(new SaleQuery()));

        // A role that may sell but not hold bills.
        await SignInAsOwnerAsync(host);
        await using (var db = host.CreateDbContext())
        {
            var role = new Role("Counter helper", "Sells only", isSystem: false);
            role.Grant(Permissions.SalesCreate);
            db.Roles.Add(role);
            await db.SaveChangesAsync();
            await host.CreateAndSignInAsync("helper", role.Id);
        }

        var info = await till.Sales.GetTillAsync();
        Assert.Equal((false, false, false, false), (info.CanHold, info.CanResume, info.CanDiscount, info.CanReprint));
        await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            till.Sales.HoldAsync(new HoldRequest([new HeldLine(till.Variant("1056-BLK-36"), 1, Retail, 0)], 0, null, SalePriceLevel.Retail, null)));
    }

    [Fact]
    public async Task Card_gift_card_and_customer_credit_are_offered_at_the_till_but_not_for_paying_suppliers()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);

        Assert.Equal(
            [SystemPaymentMethods.Cash, SystemPaymentMethods.DebitCard, SystemPaymentMethods.CreditCard, SystemPaymentMethods.BankTransfer, SystemPaymentMethods.Easypaisa,
             SystemPaymentMethods.JazzCash, SystemPaymentMethods.Raast, SystemPaymentMethods.CustomerCredit, SystemPaymentMethods.GiftCard],
            till.Info.PaymentMethods.Select(m => m.Name));
        var supplierMethods = (await host.Get<SupplierService>().GetPaymentMethodsAsync()).Select(m => m.Name).ToList();
        Assert.Equal(
            [SystemPaymentMethods.Cash, SystemPaymentMethods.BankTransfer, SystemPaymentMethods.Easypaisa, SystemPaymentMethods.JazzCash, SystemPaymentMethods.Raast,
             SystemPaymentMethods.Cheque],
            supplierMethods);
        Assert.Equal(10m, till.Info.Settings.MaxDiscountPercent);
        Assert.Equal("Main Store", till.Info.WarehouseName);
    }
}
