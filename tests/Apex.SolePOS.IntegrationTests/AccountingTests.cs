using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.SalesTests;
using ReturnLineInput = Apex.SolePOS.Application.Sales.ReturnLineInput;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The accounts end to end: the profit formulas on real postings, every automatic posting of a business day, vouchers,
/// what customers owe, gift cards, supplier payments taken back, bank statements, closing months and years, who may
/// see what, and that the books always agree with the stock, customers, suppliers and gift cards.
/// </summary>
public sealed class AccountingTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time
    private static readonly DateOnly MonthStart = new(2026, 12, 1);

    private static FinancialReportService Reports(TestHost host) => host.Get<FinancialReportService>();

    private static Task<ProfitFigures> ProfitAsync(TestHost host) => Reports(host).GetProfitAsync(MonthStart, Today);

    private static object? Cell(ReportTable table, string row, string column) =>
        table.Rows.Append(table.Totals ?? []).Single(r => r.Length > 0 && r[0] is string name && name.Trim() == row)[table.Columns.ToList().FindIndex(c => c.Name == column)];

    private static async Task<Guid> AccountIdAsync(TestHost host, string code)
    {
        await using var db = host.CreateDbContext();
        return (await db.Accounts.SingleAsync(a => a.Code == code)).Id;
    }

    /// <summary>The books balance and agree with every list kept beside them.</summary>
    private static async Task AssertEverythingAgreesAsync(TestHost host)
    {
        var checks = await host.Get<PeriodService>().CheckAsync();
        Assert.True(checks.All(c => c.IsOk), string.Join("; ", checks.Where(c => !c.IsOk).Select(c => $"{c.Name}: {c.Detail}")));
        await using var db = host.CreateDbContext();
        var entries = await db.JournalEntries.Include(j => j.Lines).ToListAsync();
        Assert.All(entries, e =>
        {
            Assert.Equal(DocumentStatus.Posted, e.Status);
            Assert.Equal(e.Lines.Sum(l => l.Debit), e.Lines.Sum(l => l.Credit));
        });
        Assert.Contains("equal the credits", (await Reports(host).RunAsync(FinancialReportKind.TrialBalance, Today, Today)).Note!, StringComparison.Ordinal);
        Assert.Contains("assets equal", (await Reports(host).RunAsync(FinancialReportKind.BalanceSheet, Today, Today)).Note!, StringComparison.Ordinal);
        Assert.DoesNotContain("do not explain", (await Reports(host).RunAsync(FinancialReportKind.CashFlow, MonthStart, Today)).Note!, StringComparison.Ordinal);
    }

    /// <summary>An article "3001" of one colour and size, with stock at the given cost.</summary>
    internal static async Task<(Guid Product, Guid Variant)> ArticleAsync(Till till, string number, decimal cost, decimal retail, int stock, decimal? wholesale = null)
    {
        var products = till.Host.Get<ProductService>();
        var category = (await products.GetDetailsAsync(till.Shop.Heel)).CategoryId;
        var product = await products.CreateAsync(new ProductInput(number, $"Article {number}", category, cost, retail, WholesalePrice: wholesale),
            new VariantPlan(SizeSystem.EU, ["Brown"], ["42"]));
        var variant = Assert.Single((await products.GetDetailsAsync(product)).Variants).Id;
        await till.Host.Get<StockService>().PostOpeningStockAsync(new OpeningStockRequest(product, till.Shop.Warehouse, [new OpeningStockLine(variant, stock)]));
        return (product, variant);
    }

    internal static async Task SpendAsync(TestHost host, string category, decimal amount, string paidBy = SystemPaymentMethods.BankTransfer, DateOnly? date = null)
    {
        var expenses = host.Get<ExpenseService>();
        var desk = await expenses.GetDeskAsync();
        var option = desk.PaymentOptions.First(o => o.Name.StartsWith(paidBy, StringComparison.Ordinal));
        await expenses.SaveAsync(new NewExpense(desk.BranchId, date ?? DateOnly.FromDateTime(host.Get<DisplayTimeZone>().ToLocal(host.Clock.GetUtcNow().UtcDateTime)),
            desk.Categories.Single(c => c.Name == category).Id, $"{category} {amount}", amount, Guid.CreateVersion7())
        {
            IsPaid = true,
            PaymentMethodId = option.MethodId,
            CashSource = option.CashSource,
            Reference = option.RequiresReference ? "TT-1" : null,
            AllowDuplicate = true,
        });
    }

    private static Task<VoucherResult> VoucherAsync(TestHost host, VoucherKind kind, Guid? money, params VoucherLineInput[] lines) =>
        host.Get<VoucherService>().PostAsync(new VoucherRequest(Guid.CreateVersion7(), kind, Today, $"Test {kind}", null, null, money, lines));

    private static async Task SignInAsAsync(TestHost host, string role, string username) =>
        await host.CreateAndSignInAsync(username, await ProductCatalogTests.RoleIdAsync(host, role));

    // ------------------------------------------------------------------ the profit

    [Fact]
    public async Task One_shoe_sold_for_4000_with_200_off_that_cost_2500_earns_1300_gross_and_1000_after_300_of_expenses()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var (_, shoe) = await ArticleAsync(till, "3001", cost: 2_500m, retail: 4_000m, stock: 3);

        await till.Sales.CompleteAsync(Bill(new SaleLineInput(shoe, 1, 4_000m, 200m)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 3_800m)] });
        await SpendAsync(host, "Tea and Refreshments", 300m);

        var profit = await ProfitAsync(host);
        Assert.Equal((4_000m, 200m, 0m), (profit.GrossSales, profit.Discounts, profit.Returns));
        Assert.Equal((3_800m, 2_500m, 1_300m), (profit.NetRevenue, profit.CostOfGoodsSold, profit.GrossProfit));
        Assert.Equal((300m, 1_000m, 1_000m), (profit.OperatingExpenses, profit.OperatingProfit, profit.NetProfit));
        Assert.Equal((34.21m, 26.32m), (profit.GrossMargin, profit.NetMargin));

        // The same figures everywhere: the statement, the day, the month, the year and the owner's dashboard.
        var statement = await Reports(host).RunAsync(FinancialReportKind.ProfitAndLoss, MonthStart, Today);
        Assert.Equal((4_000m, -200m, 3_800m), (Cell(statement, "Gross sales", "Amount"), Cell(statement, "less discounts", "Amount"), Cell(statement, "Net revenue", "Amount")));
        Assert.Equal((1_300m, 1_000m, 1_000m), (Cell(statement, "Gross profit", "Amount"), Cell(statement, "Operating profit", "Amount"), Cell(statement, "Net profit", "Amount")));
        Assert.Equal((2_500m, 300m), (Cell(statement, "Footwear cost of sales", "Amount"), Cell(statement, "Tea and refreshments", "Amount")));
        foreach (var kind in new[] { FinancialReportKind.DailyProfit, FinancialReportKind.MonthlyProfit })
        {
            var report = await Reports(host).RunAsync(kind, MonthStart, Today);
            Assert.Equal((3_800m, 1_300m, 1_000m), (Cell(report, "Total", "Net revenue"), Cell(report, "Total", "Gross profit"), Cell(report, "Total", "Operating profit")));
        }

        var year = Assert.Single((await Reports(host).RunAsync(FinancialReportKind.AnnualProfit, Today, Today)).Rows);
        Assert.Equal("FY 2026-27 (so far)", year[0]);
        Assert.Contains(1_000m, year);
        var dashboard = await host.Get<DashboardService>().GetOwnerFiguresAsync();
        Assert.Equal((3_800m, 1_300m, 300m, 1_000m), (dashboard.SalesToday, dashboard.GrossProfitToday, dashboard.ExpensesToday, dashboard.OperatingProfitToday));
        Assert.Equal((1_300m, 1_000m), (dashboard.GrossProfitThisMonth, dashboard.NetProfitThisMonth));
        Assert.Equal((3_800m, -300m), (dashboard.CashInHand, dashboard.BankBalance));
        Assert.Equal((37_500m + 5_000m, 0m, 0m), (dashboard.InventoryValue, dashboard.SupplierPayable, dashboard.CustomerReceivable));
        await AssertEverythingAgreesAsync(host);
    }

    [Fact]
    public async Task Without_sales_there_is_no_margin_and_no_error()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        Assert.Equal(ProfitFigures.Zero, await ProfitAsync(host));
        await SpendAsync(host, "Shop Rent", 50_000m);

        var profit = await ProfitAsync(host);
        Assert.Equal((0m, -50_000m), (profit.NetRevenue, profit.NetProfit));
        Assert.Null(profit.GrossMargin);
        Assert.Null(profit.NetMargin);
        foreach (var report in FinancialReportService.Catalog)
        {
            var table = await Reports(host).RunAsync(report.Kind, MonthStart, Today, await AccountIdAsync(host, SystemAccounts.Bank));
            Assert.NotEmpty(table.Columns);
            Assert.All(table.Rows, r => Assert.Equal(table.Columns.Count, r.Length));
            Assert.True(table.Totals is null || table.Totals.Length == table.Columns.Count, report.Name);
        }
    }

    [Fact]
    public async Task Sales_tax_is_never_revenue_and_its_discount_is_not_counted_twice()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var (product, shoe) = await ArticleAsync(till, "3002", cost: 600m, retail: 1_180m, stock: 5, wholesale: 1_062m);
        await using (var db = host.CreateDbContext())
        {
            var tax = new TaxCategory((await db.Organizations.SingleAsync()).Id, "GST 18%", 18m, pricesIncludeTax: true);
            db.TaxCategories.Add(tax);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Products\" SET \"TaxCategoryId\" = {tax.Id} WHERE \"Id\" = {product}");
        }

        await TaxTests.RegisterForSalesTaxAsync(host); // sales tax is charged only by a business registered for it

        // 1,180 with 118 off: the customer pays 1,062, of which 162 is tax for the government.
        await till.Sales.CompleteAsync(Bill(new SaleLineInput(shoe, 1, 1_180m, 118m)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 1_062m)] });
        var profit = await ProfitAsync(host);
        Assert.Equal((1_000m, 100m, 900m, 300m), (profit.GrossSales, profit.Discounts, profit.NetRevenue, profit.GrossProfit));
        Assert.Equal(-162m, await AccountAsync(host, SystemAccounts.SalesTax));

        // A wholesale sale has its own revenue account.
        await till.Sales.CompleteAsync(Bill(new SaleLineInput(shoe, 2, 1_062m)) with { PriceLevel = SalePriceLevel.Wholesale, Payments = [Pay(till, SystemPaymentMethods.Cash, 2_124m)] });
        Assert.Equal((-900m, -1_800m), (await AccountAsync(host, SystemAccounts.Sales), await AccountAsync(host, SystemAccounts.WholesaleSales)));
        Assert.Contains("1,800", (await Reports(host).RunAsync(FinancialReportKind.ProfitAndLoss, MonthStart, Today)).Note!, StringComparison.Ordinal);
        await AssertEverythingAgreesAsync(host);
    }

    [Fact]
    public async Task The_average_cost_moves_with_purchases_but_the_cost_of_a_sale_and_of_its_return_stays_what_it_was()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var (_, shoe) = await ArticleAsync(till, "3003", cost: 2_000m, retail: 4_000m, stock: 2);
        var sale = await till.Sales.CompleteAsync(Bill(new SaleLineInput(shoe, 1, 4_000m)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 4_000m)] });
        Assert.Equal(2_000m, (await ProfitAsync(host)).CostOfGoodsSold);

        // One left at 2,000; one bought at 3,000: the average is 2,500. Buying stock is not an expense.
        var supplier = await host.Get<SupplierService>().CreateAsync(new SupplierInput("Bata Wholesale"));
        await host.Get<PurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, till.Shop.Warehouse, Today, "B-1",
            [new PurchaseLineInput(shoe, 1, 3_000m, null)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()));
        var profit = await ProfitAsync(host);
        Assert.Equal((2_000m, 0m), (profit.CostOfGoodsSold, profit.OperatingExpenses));
        Assert.Equal(37_500m + 5_000m, await AccountAsync(host, SystemAccounts.Inventory));

        // The next sale costs the new average; the first one keeps its own cost.
        await till.Sales.CompleteAsync(Bill(new SaleLineInput(shoe, 1, 4_000m)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 4_000m)] });
        Assert.Equal(4_500m, (await ProfitAsync(host)).CostOfGoodsSold);

        // The first pair comes back at the 2,000 it was sold at, not at today's 2,500.
        var returns = host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(sale.SaleId)).Lines[0].SaleLineId;
        await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), sale.SaleId, [new ReturnLineInput(line, 1, ReturnCondition.Resellable, "Size")],
            till.Method(SystemPaymentMethods.Cash), null, null, null));
        profit = await ProfitAsync(host);
        Assert.Equal((8_000m, 4_000m, 4_000m, 2_500m, 1_500m), (profit.GrossSales, profit.Returns, profit.NetRevenue, profit.CostOfGoodsSold, profit.GrossProfit));

        var byArticle = await Reports(host).RunAsync(FinancialReportKind.ProfitByArticle, MonthStart, Today);
        Assert.Equal((2, 1, 4_000m, 2_500m, 1_500m), (Cell(byArticle, "3003", "Sold"), Cell(byArticle, "3003", "Returned"), Cell(byArticle, "3003", "Net revenue"),
            Cell(byArticle, "3003", "Cost of goods sold"), Cell(byArticle, "3003", "Gross profit")));
        await AssertEverythingAgreesAsync(host);
    }

    [Fact]
    public async Task Profit_by_article_size_colour_category_and_brand_adds_up_to_the_gross_profit_of_the_statement()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var (socks, pair) = await ArticleAsync(till, "9001", cost: 100m, retail: 250m, stock: 10);

        // Socks are accessories: their cost has its own account.
        var catalog = host.Get<CatalogService>();
        var accessories = (await catalog.GetCategoriesAsync()).Single(c => c.Name == DefaultCategories.Accessories);
        Assert.True(accessories.IsAccessory);
        await using (var db = host.CreateDbContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Products\" SET \"CategoryId\" = {accessories.Id} WHERE \"Id\" = {socks}");
        }

        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1), Line(till, "1056-BLK-37", 1, discount: 500m), new SaleLineInput(pair, 2, 250m)) with
        {
            BillDiscount = 100m,
            Payments = [Pay(till, SystemPaymentMethods.Cash, 8_900m)],
        });
        Assert.Equal((5_000m, 200m), (await AccountAsync(host, SystemAccounts.CostOfGoodsSold), await AccountAsync(host, SystemAccounts.AccessoriesCostOfSales)));
        var profit = await ProfitAsync(host);
        Assert.Equal((9_500m, 600m, 8_900m, 3_700m), (profit.GrossSales, profit.Discounts, profit.NetRevenue, profit.GrossProfit));

        foreach (var (kind, rows) in new[]
                 {
                     (FinancialReportKind.ProfitByArticle, 2), (FinancialReportKind.ProfitBySize, 3), (FinancialReportKind.ProfitByColour, 2),
                     (FinancialReportKind.ProfitByCategory, 2), (FinancialReportKind.ProfitByBrand, 2),
                 })
        {
            var report = await Reports(host).RunAsync(kind, MonthStart, Today);
            Assert.Equal(rows, report.Rows.Count);
            Assert.Equal((8_900m, 5_200m, 3_700m), (Cell(report, "Total", "Net revenue"), Cell(report, "Total", "Cost of goods sold"), Cell(report, "Total", "Gross profit")));

            // Never called net profit: the shop's expenses are not divided among products.
            Assert.DoesNotContain(report.Columns, c => c.Name.Contains("Net profit", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("not net profit", report.Note!, StringComparison.Ordinal);
            Assert.StartsWith("Gross profit", report.Title, StringComparison.Ordinal);
        }

        await AssertEverythingAgreesAsync(host);
    }

    // ------------------------------------------------------------------ a whole day

    [Fact]
    public async Task A_whole_business_day_posts_balanced_entries_and_only_sales_and_expenses_change_the_profit()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bilal = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0333-4445556", 50_000m));

        // Cash, split and credit sales of 4,500 pairs that cost 2,500.
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 9_000m)] });
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with
        {
            CustomerId = bilal.Id,
            Payments = [Pay(till, SystemPaymentMethods.Cash, 2_000m), Pay(till, SystemPaymentMethods.DebitCard, 3_000m), Pay(till, SystemPaymentMethods.CustomerCredit, 4_000m)],
        });
        var sales = await ProfitAsync(host);
        Assert.Equal((18_000m, 10_000m, 8_000m), (sales.NetRevenue, sales.CostOfGoodsSold, sales.GrossProfit));

        // An exchange for another size at the same price changes nothing but the pairs.
        var sold = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] });
        var returns = host.Get<ReturnService>();
        await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), sold.SaleId,
            [new ReturnLineInput((await returns.GetSaleAsync(sold.SaleId)).Lines[0].SaleLineId, 1, ReturnCondition.Resellable, "Size")],
            Bill(Line(till, "1056-BLK-36", 1)), null, null, null));
        Assert.Equal(22_500m, (await ProfitAsync(host)).NetRevenue);

        // Buying, paying the supplier, receiving from the customer, the owner's money, gift cards: no profit, no loss.
        var before = await ProfitAsync(host);
        var suppliers = host.Get<SupplierService>();
        var supplier = await suppliers.CreateAsync(new SupplierInput("Stylo Traders"));
        await host.Get<PurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, till.Shop.Warehouse, Today, "INV-1",
            [new PurchaseLineInput(till.Variant("1056-BLK-38"), 4, 2_500m, null)], 0m, 200m, 0m, 0m, null, null, Guid.CreateVersion7()));
        var bank = (await suppliers.GetPaymentMethodsAsync()).Single(m => m.Name == SystemPaymentMethods.BankTransfer).Id;
        await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 6_000m, Today, bank, "TT-9", Guid.CreateVersion7()));
        var customers = host.Get<CustomerAccountService>();
        await customers.ReceivePaymentAsync(new CustomerPaymentRequest(Guid.CreateVersion7(), bilal.Id, till.Method(SystemPaymentMethods.Cash), 1_500m, Today, null));
        var owner = host.Get<OwnerMoneyService>();
        foreach (var (kind, amount) in new[] { (OwnerMoneyKind.Contribution, 100_000m), (OwnerMoneyKind.Drawing, 15_000m) })
        {
            await owner.SaveAsync(new OwnerMoneyRequest(kind, Today, amount, bank, null, null, "TT-2", Guid.CreateVersion7()));
        }

        await host.Get<GiftCardService>().SellAsync(new SellGiftCardRequest(Guid.CreateVersion7(), null, 3_000m, till.Method(SystemPaymentMethods.Cash), null, null, null));
        Assert.Equal(before, await ProfitAsync(host));
        Assert.Equal((-100_000m, 15_000m, -4_200m), (await AccountAsync(host, SystemAccounts.OwnersCapital), await AccountAsync(host, SystemAccounts.OwnersDrawings),
            await AccountAsync(host, SystemAccounts.Suppliers)));

        // Expenses and lost stock do.
        await SpendAsync(host, "Electricity", 4_000m);
        await host.Get<StockAdjustmentService>().SubmitAsync(new AdjustmentRequest(till.Shop.Warehouse, AdjustmentReason.Lost, [new AdjustmentLineInput(till.Variant("1056-BLK-36"), 1)]));
        var after = await ProfitAsync(host);
        Assert.Equal((before.GrossProfit, 6_500m), (after.GrossProfit, after.OperatingExpenses));

        // The drawer expects the cash the accounts put into it.
        var shift = (await host.Get<ShiftService>().GetDeskAsync()).Shift!.Shift;
        Assert.Equal(OpeningCash + 9_000m + 2_000m + 4_500m + 1_500m + 3_000m, shift.Totals!.Expected);
        Assert.Equal(1_500m + 3_000m, shift.Totals.FromAccounts);
        await AssertEverythingAgreesAsync(host);

        var flow = await Reports(host).RunAsync(FinancialReportKind.CashFlow, MonthStart, Today);
        Assert.Equal((18_500m, 1_500m, -6_000m, -4_000m), (Cell(flow, "Received for sales", "Amount"), Cell(flow, "Received from customers who owed", "Amount"),
            Cell(flow, "Paid to suppliers", "Amount"), Cell(flow, "Paid for expenses", "Amount")));
        Assert.Equal((100_000m, -15_000m), (Cell(flow, "Put in by the owner", "Amount"), Cell(flow, "Taken out by the owner", "Amount")));
        var valuation = await Reports(host).RunAsync(FinancialReportKind.InventoryValuation, Today, Today);
        Assert.Contains("equals the Inventory", valuation.Note!, StringComparison.Ordinal);
        Assert.Equal(await AccountAsync(host, SystemAccounts.Inventory), Cell(valuation, "Total", "Value"));
        var equity = await Reports(host).RunAsync(FinancialReportKind.OwnersEquity, MonthStart, Today);
        Assert.Equal((100_000m, -15_000m, after.NetProfit), (Cell(equity, "Capital put in by the owner", "Amount"), Cell(equity, "Drawings taken by the owner", "Amount"),
            Cell(equity, "Net profit", "Amount")));
    }

    [Fact]
    public async Task No_document_can_have_two_journal_entries_and_posted_entries_never_change()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var request = Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] };
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => till.Sales.CompleteAsync(request)));
        await using var db = host.CreateDbContext();
        var entry = await db.JournalEntries.SingleAsync(j => j.SourceDocumentType == DocumentType.Sale);

        // Not even straight into the database.
        var second = new JournalEntry(entry.BranchId, entry.EntryDate, "Twice", DocumentType.Sale, entry.SourceDocumentId);
        var (cash, sales) = (await AccountIdAsync(host, SystemAccounts.CashInShop), await AccountIdAsync(host, SystemAccounts.Sales));
        second.Debit(cash, 10m);
        second.Credit(sales, 10m);
        db.JournalEntries.Add(second);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"JournalEntries\" SET \"Description\" = 'x';"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"JournalEntries\";"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"JournalEntryLines\" SET \"Debit\" = 1;"));
    }

    // ------------------------------------------------------------------ vouchers

    [Fact]
    public async Task Each_kind_of_voucher_posts_once_and_is_corrected_by_a_reversal()
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var vouchers = host.Get<VoucherService>();
        var (bank, petty, drawer) = (await AccountIdAsync(host, SystemAccounts.Bank), await AccountIdAsync(host, SystemAccounts.PettyCash), await AccountIdAsync(host, SystemAccounts.CashInShop));
        var (assets, loan, income, tax) = (await AccountIdAsync(host, SystemAccounts.FixedAssets), await AccountIdAsync(host, SystemAccounts.OtherLiabilities),
            await AccountIdAsync(host, SystemAccounts.OtherIncome), await AccountIdAsync(host, SystemAccounts.IncomeTaxExpense));

        // Opening: what the shop had and owed, against opening balance equity.
        var opening = await VoucherAsync(host, VoucherKind.Opening, null, new VoucherLineInput(bank, 200_000m, 0), new VoucherLineInput(loan, 0, 50_000m));
        Assert.Equal(-150_000m - 37_500m, await AccountAsync(host, SystemAccounts.OpeningBalanceEquity));

        // Payment: shelves bought, once even when the button is pressed twice.
        var request = new VoucherRequest(Guid.CreateVersion7(), VoucherKind.Payment, Today, "Shelves", "Ali Furniture", "CH-1", bank, [new VoucherLineInput(assets, 30_000m, 0)]);
        var payment = await vouchers.PostAsync(request);
        Assert.Equal("PV-000001", payment.Number);
        Assert.Equal(payment, await vouchers.PostAsync(request));
        Assert.Equal((30_000m, 170_000m), (await AccountAsync(host, SystemAccounts.FixedAssets), await AccountAsync(host, SystemAccounts.Bank)));

        // Receipt: cash goes into the open drawer. Contra: bank to petty cash. Journal: income tax due.
        var receipt = await VoucherAsync(host, VoucherKind.Receipt, drawer, new VoucherLineInput(income, 0, 700m));
        var contra = await VoucherAsync(host, VoucherKind.Contra, null, new VoucherLineInput(bank, 0, 5_000m), new VoucherLineInput(petty, 5_000m, 0));
        var journal = await VoucherAsync(host, VoucherKind.Journal, null, new VoucherLineInput(tax, 9_000m, 0),
            new VoucherLineInput(await AccountIdAsync(host, SystemAccounts.IncomeTaxPayable), 0, 9_000m));
        Assert.Equal(("GV-000001", "RV-000001", "CV-000001", "GV-000002"), (opening.Number, receipt.Number, contra.Number, journal.Number));
        Assert.Equal(OpeningCash + 700m, (await host.Get<ShiftService>().GetDeskAsync()).Shift!.Shift.Totals!.Expected);
        var profit = await ProfitAsync(host);
        Assert.Equal((700m, 700m, 9_000m, -8_300m), (profit.OtherIncome, profit.ProfitBeforeTax, profit.IncomeTax, profit.NetProfit));
        await AssertEverythingAgreesAsync(host);

        // Corrections are reversals, once, and the drawer gives the cash back.
        var key = Guid.CreateVersion7();
        var reversal = await vouchers.ReverseAsync(receipt.Id, "Wrong amount", key);
        Assert.Equal(reversal, await vouchers.ReverseAsync(receipt.Id, "Wrong amount", key));
        await Assert.ThrowsAsync<AppValidationException>(() => vouchers.ReverseAsync(receipt.Id, "Again", Guid.CreateVersion7()));
        await Assert.ThrowsAsync<AppValidationException>(() => vouchers.ReverseAsync(reversal.Id, "Back", Guid.CreateVersion7()));
        await Assert.ThrowsAsync<AppValidationException>(() => vouchers.ReverseAsync(payment.Id, " ", Guid.CreateVersion7()));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.OtherIncome));
        Assert.Equal(OpeningCash, (await host.Get<ShiftService>().GetDeskAsync()).Shift!.Shift.Totals!.Expected);
        var list = await vouchers.GetListAsync(MonthStart, Today);
        Assert.Equal(6, list.Count);
        Assert.True(list.Single(v => v.Id == receipt.Id).IsReversed);
        Assert.True(list.Single(v => v.Id == reversal.Id).IsReversal);
        var details = await vouchers.GetAsync(payment.Id);
        Assert.Equal(("Ali Furniture", 30_000m, 2), (details.Item.Party, details.Item.Amount, details.Lines.Count));
        await AssertEverythingAgreesAsync(host);

        await using var db = host.CreateDbContext();
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"AccountVouchers\" SET \"Amount\" = 1;"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AccountVouchers\";"));
        Assert.Equal((5, 1), (await db.AuditLogs.CountAsync(a => a.Action == AuditActions.VoucherPosted), await db.AuditLogs.CountAsync(a => a.Action == AuditActions.VoucherReversed)));
    }

    [Fact]
    public async Task Vouchers_that_would_make_the_books_wrong_are_refused()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var vouchers = host.Get<VoucherService>();
        async Task<Guid> Id(string code) => await AccountIdAsync(host, code);
        async Task RefusedAsync(string expected, VoucherKind kind, Guid? money, params VoucherLineInput[] lines)
        {
            var refused = await Assert.ThrowsAsync<AppValidationException>(() => VoucherAsync(host, kind, money, lines));
            Assert.Contains(expected, refused.Message, StringComparison.Ordinal);
        }

        var (bank, petty, drawer, loan) = (await Id(SystemAccounts.Bank), await Id(SystemAccounts.PettyCash), await Id(SystemAccounts.CashInShop), await Id(SystemAccounts.OtherLiabilities));
        await RefusedAsync("must be equal", VoucherKind.Journal, null, new VoucherLineInput(bank, 100m, 0), new VoucherLineInput(loan, 0, 90m));
        await RefusedAsync("Choose an account", VoucherKind.Journal, null);
        await RefusedAsync("debit or a credit", VoucherKind.Journal, null, new VoucherLineInput(bank, 100m, 100m));
        await RefusedAsync("debit or a credit", VoucherKind.Journal, null, new VoucherLineInput(bank, -100m, 0), new VoucherLineInput(loan, 0, -100m));

        // Accounts that follow a list kept elsewhere.
        foreach (var code in new[]
                 {
                     SystemAccounts.Customers, SystemAccounts.Inventory, SystemAccounts.GoodsInTransit, SystemAccounts.Suppliers, SystemAccounts.SupplierAdvances,
                     SystemAccounts.GoodsReceivedNotBilled, SystemAccounts.GiftCards, SystemAccounts.ExpensesPayable, SystemAccounts.CustomerAdvances, SystemAccounts.ExchangeCredit,
                 })
        {
            await RefusedAsync("cannot be used here", VoucherKind.Journal, null, new VoucherLineInput(await Id(code), 100m, 0), new VoucherLineInput(bank, 0, 100m));
        }

        // Money has its own pages: drawer cash, petty cash that is not there, the owner's money and everyday expenses.
        await RefusedAsync("Cash and Shifts", VoucherKind.Payment, drawer, new VoucherLineInput(loan, 100m, 0));
        await RefusedAsync("petty cash", VoucherKind.Payment, petty, new VoucherLineInput(loan, 100m, 0));
        await RefusedAsync("Owner's money", VoucherKind.Payment, bank, new VoucherLineInput(await Id(SystemAccounts.OwnersDrawings), 100m, 0));
        await RefusedAsync("Expenses page", VoucherKind.Payment, bank, new VoucherLineInput(await Id(SystemAccounts.ShopRent), 100m, 0));
        await RefusedAsync("contra voucher", VoucherKind.Payment, bank, new VoucherLineInput(petty, 100m, 0));
        await RefusedAsync("No shift is open", VoucherKind.Receipt, drawer, new VoucherLineInput(loan, 0, 100m));
        await RefusedAsync("two different accounts", VoucherKind.Contra, null, new VoucherLineInput(bank, 0, 100m), new VoucherLineInput(bank, 100m, 0));
        await RefusedAsync("own cash", VoucherKind.Contra, null, new VoucherLineInput(bank, 0, 100m), new VoucherLineInput(loan, 100m, 0));
        await RefusedAsync("not income or expenses", VoucherKind.Opening, null, new VoucherLineInput(await Id(SystemAccounts.Sales), 0, 100m));
        await Assert.ThrowsAsync<AppValidationException>(() => vouchers.PostAsync(new VoucherRequest(Guid.CreateVersion7(), VoucherKind.Contra, Today.AddDays(1), "Later", null, null, null,
            [new VoucherLineInput(bank, 0, 100m), new VoucherLineInput(petty, 100m, 0)])));

        // What the screens offer follows the same rules.
        var forPayment = await vouchers.GetAccountsAsync(VoucherKind.Payment);
        Assert.DoesNotContain(forPayment.Money, a => a.Code == SystemAccounts.CashInShop);
        Assert.DoesNotContain(forPayment.Accounts, a => a.Code is SystemAccounts.Suppliers or SystemAccounts.ShopRent or SystemAccounts.OwnersDrawings);
        await using var db = host.CreateDbContext();
        Assert.Equal(0, await db.AccountVouchers.CountAsync());
        Assert.Equal(0, await db.JournalEntries.CountAsync());
    }

    // ------------------------------------------------------------------ customers

    [Fact]
    public async Task A_customer_payment_settles_the_account_is_not_a_second_sale_and_can_be_taken_back_once()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bilal = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0333-4445556", 50_000m));
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with { CustomerId = bilal.Id, Payments = [Pay(till, SystemPaymentMethods.CustomerCredit, 9_000m)] });
        var customers = host.Get<CustomerAccountService>();
        Assert.Equal(9_000m, Assert.Single(await customers.GetListAsync()).Balance);

        var cash = new CustomerPaymentRequest(Guid.CreateVersion7(), bilal.Id, till.Method(SystemPaymentMethods.Cash), 4_000m, Today, null);
        var first = await customers.ReceivePaymentAsync(cash);
        Assert.Equal((4_000m, 5_000m, false), (first.Amount, first.Balance, first.AlreadyRecorded));
        Assert.True((await customers.ReceivePaymentAsync(cash)).AlreadyRecorded);
        Assert.Equal((5_000m, 9_000m), (await AccountAsync(host, SystemAccounts.Customers), (await ProfitAsync(host)).NetRevenue));

        // By bank it needs a reference; more than is owed becomes credit in hand, shown as an advance in the balance sheet.
        var bank = cash with { IdempotencyKey = Guid.CreateVersion7(), PaymentMethodId = till.Method(SystemPaymentMethods.BankTransfer), Amount = 6_000m };
        await Assert.ThrowsAsync<AppValidationException>(() => customers.ReceivePaymentAsync(bank));
        await Assert.ThrowsAsync<AppValidationException>(() => customers.ReceivePaymentAsync(bank with { Reference = "TT-5", Date = Today.AddDays(1) }));
        await Assert.ThrowsAsync<AppValidationException>(() => customers.ReceivePaymentAsync(cash with { IdempotencyKey = Guid.CreateVersion7(), Date = Today.AddDays(-1) }));
        var second = await customers.ReceivePaymentAsync(bank with { Reference = "TT-5" });
        Assert.Equal(-1_000m, second.Balance);
        var sheet = await Reports(host).RunAsync(FinancialReportKind.BalanceSheet, Today, Today);
        Assert.Equal(1_000m, Cell(sheet, "Customer advances (credit in hand)", "Amount"));
        Assert.DoesNotContain(sheet.Rows, r => ((string)r[0]!).Contains("amounts owed on credit", StringComparison.Ordinal));
        await AssertEverythingAgreesAsync(host);

        // The bank payment was entered by mistake.
        var key = Guid.CreateVersion7();
        await Assert.ThrowsAsync<AppValidationException>(() => customers.ReversePaymentAsync(second.Id, null, key));
        var journal = await customers.ReversePaymentAsync(second.Id, "Wrong customer", key);
        Assert.Equal(journal, await customers.ReversePaymentAsync(second.Id, "Wrong customer", key));
        await Assert.ThrowsAsync<AppValidationException>(() => customers.ReversePaymentAsync(second.Id, "Again", Guid.CreateVersion7()));
        var statement = await customers.GetStatementAsync(bilal.Id, MonthStart, Today);
        Assert.Equal([9_000m, 5_000m, -1_000m, 5_000m], statement.Lines.Select(l => l.Balance));
        Assert.Equal([null, first.Id, null, null], statement.Lines.Select(l => l.PaymentId)); // only the first payment can still be taken back
        Assert.Equal(5_000m, Assert.Single(await customers.GetAgeingAsync()).Days30);

        // Taking the cash payment back takes the cash out of the drawer.
        await customers.ReversePaymentAsync(first.Id, "Given back", Guid.CreateVersion7());
        Assert.Equal(OpeningCash, (await host.Get<ShiftService>().GetDeskAsync()).Shift!.Shift.Totals!.Expected);
        Assert.Equal((9_000m, 9_000m), await customers.ReconcileAsync());
        await AssertEverythingAgreesAsync(host);
    }

    [Fact]
    public async Task Old_balances_are_entered_once_age_by_date_and_bad_debts_are_an_expense()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var ayesha = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Ayesha Khan", "0300-1112223", 50_000m));
        var customers = host.Get<CustomerAccountService>();

        await customers.SetOpeningBalanceAsync(ayesha.Id, 8_000m, Today.AddDays(-100), Guid.CreateVersion7());
        await Assert.ThrowsAsync<AppValidationException>(() => customers.SetOpeningBalanceAsync(ayesha.Id, 1_000m, Today, Guid.CreateVersion7()));
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { CustomerId = ayesha.Id, Payments = [Pay(till, SystemPaymentMethods.CustomerCredit, 4_500m)] });
        await customers.ReceivePaymentAsync(new CustomerPaymentRequest(Guid.CreateVersion7(), ayesha.Id, till.Method(SystemPaymentMethods.Cash), 5_000m, Today, null));
        var ageing = Assert.Single(await customers.GetAgeingAsync());
        Assert.Equal((4_500m, 0m, 0m, 3_000m, 7_500m), (ageing.Days30, ageing.Days60, ageing.Days90, ageing.Older, ageing.Owed));

        // The old 3,000 will never be paid: a bad debt, not a smaller sale.
        await Assert.ThrowsAsync<AppValidationException>(() => customers.WriteOffAsync(ayesha.Id, 7_501m, "Moved away", Guid.CreateVersion7()));
        await Assert.ThrowsAsync<AppValidationException>(() => customers.WriteOffAsync(ayesha.Id, 3_000m, " ", Guid.CreateVersion7()));
        await customers.WriteOffAsync(ayesha.Id, 3_000m, "Moved away", Guid.CreateVersion7());
        var profit = await ProfitAsync(host);
        Assert.Equal((4_500m, 3_000m), (profit.NetRevenue, profit.OperatingExpenses));
        Assert.Equal((4_500m, 3_000m), (await AccountAsync(host, SystemAccounts.Customers), await AccountAsync(host, SystemAccounts.BadDebts)));
        Assert.Equal(4_500m, (await till.Sales.SearchCustomersAsync("Ayesha")).Single().Balance); // the till sees the same balance
        await AssertEverythingAgreesAsync(host);
    }

    // ------------------------------------------------------------------ gift cards

    [Fact]
    public async Task A_gift_card_is_owed_to_its_holder_until_it_is_used_and_only_an_expired_rest_is_income()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var cards = host.Get<GiftCardService>();
        var request = new SellGiftCardRequest(Guid.CreateVersion7(), "xmas-001", 10_000m, till.Method(SystemPaymentMethods.Cash), null, Today.AddDays(10), null);
        var card = await cards.SellAsync(request);
        Assert.Equal(("XMAS-001", 10_000m), (card.CardNumber, card.Balance));
        Assert.Equal(card, await cards.SellAsync(request));
        await Assert.ThrowsAsync<AppValidationException>(() => cards.SellAsync(request with { IdempotencyKey = Guid.CreateVersion7() })); // the number is taken
        Assert.Equal((0m, -10_000m), ((await ProfitAsync(host)).NetRevenue, await AccountAsync(host, SystemAccounts.GiftCards)));

        // Used at the till it becomes a sale; topping up is again only money held.
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.GiftCard, Retail, giftCard: "XMAS-001")] });
        Assert.Equal(7_500m, (await cards.TopUpAsync(new TopUpGiftCardRequest(Guid.CreateVersion7(), card.CardId, 2_000m, till.Method(SystemPaymentMethods.Cash), null))).Balance);
        Assert.Equal((Retail, 0m), ((await ProfitAsync(host)).NetRevenue, (await ProfitAsync(host)).OtherIncome));
        Assert.Equal((7_500m, 7_500m), await cards.ReconcileAsync());

        // While it is valid the rest belongs to the holder; once expired the shop may keep it.
        var end = new EndGiftCardRequest(Guid.CreateVersion7(), card.CardId, "Not used", null, null, null);
        await Assert.ThrowsAsync<AppValidationException>(() => cards.EndAsync(end));
        host.Clock.Advance(TimeSpan.FromDays(11));
        await Assert.ThrowsAsync<AppValidationException>(() => cards.TopUpAsync(new TopUpGiftCardRequest(Guid.CreateVersion7(), card.CardId, 100m, till.Method(SystemPaymentMethods.Cash), null)));
        Assert.Equal(0m, (await cards.EndAsync(end)).Balance);
        Assert.Equal((0m, -7_500m), (await AccountAsync(host, SystemAccounts.GiftCards), await AccountAsync(host, SystemAccounts.OtherIncome)));
        await Assert.ThrowsAsync<AppValidationException>(() => cards.EndAsync(end with { IdempotencyKey = Guid.CreateVersion7() }));

        // A card without an end date is paid back.
        var second = await cards.SellAsync(new SellGiftCardRequest(Guid.CreateVersion7(), null, 1_000m, till.Method(SystemPaymentMethods.Cash), null, null, null));
        Assert.StartsWith("GC-", second.CardNumber, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() => cards.EndAsync(new EndGiftCardRequest(Guid.CreateVersion7(), second.CardId, "Holder asked", null, null, null)));
        var bank = (await cards.GetPayBackOptionsAsync()).Single(o => o.Name == SystemPaymentMethods.BankTransfer);
        await cards.EndAsync(new EndGiftCardRequest(Guid.CreateVersion7(), second.CardId, "Holder asked", bank.MethodId, bank.CashSource, "TT-7"));
        Assert.Equal((-7_500m, -1_000m), (await AccountAsync(host, SystemAccounts.OtherIncome), await AccountAsync(host, SystemAccounts.Bank)));
        Assert.Equal((0m, 0m), await cards.ReconcileAsync());
    }

    // ------------------------------------------------------------------ suppliers

    [Fact]
    public async Task Cash_paid_to_a_supplier_leaves_the_drawer_and_a_payment_taken_back_is_owed_again()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var suppliers = host.Get<SupplierService>();
        var supplier = await suppliers.CreateAsync(new SupplierInput("Stylo Traders"));
        await host.Get<PurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, till.Shop.Warehouse, Today, "INV-1",
            [new PurchaseLineInput(till.Variant("1056-BLK-38"), 4, 2_500m, null)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()));
        var cash = till.Method(SystemPaymentMethods.Cash);
        await Assert.ThrowsAsync<AppValidationException>(() =>
            suppliers.PayAsync(new SupplierPaymentRequest(supplier, OpeningCash + 1, Today, cash, null, Guid.CreateVersion7()))); // not that much in the drawer
        var paid = await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 6_000m, Today, cash, null, Guid.CreateVersion7()));
        var totals = (await host.Get<ShiftService>().GetDeskAsync()).Shift!.Shift.Totals!;
        Assert.Equal((6_000m, OpeningCash - 6_000m), (totals.SupplierPayments, totals.Expected));
        Assert.Equal((0m, 0m), ((await ProfitAsync(host)).OperatingExpenses, (await ProfitAsync(host)).CostOfGoodsSold)); // paying is not an expense

        var key = Guid.CreateVersion7();
        var journal = await suppliers.ReversePaymentAsync(paid.Id, "Wrong supplier", key);
        Assert.Equal(journal, await suppliers.ReversePaymentAsync(paid.Id, "Wrong supplier", key));
        await Assert.ThrowsAsync<AppValidationException>(() => suppliers.ReversePaymentAsync(paid.Id, "Again", Guid.CreateVersion7()));
        Assert.Equal((-10_000m, 0m), (await AccountAsync(host, SystemAccounts.Suppliers), await AccountAsync(host, SystemAccounts.CashInShop)));
        Assert.Equal(OpeningCash, (await host.Get<ShiftService>().GetDeskAsync()).Shift!.Shift.Totals!.Expected);
        Assert.Equal(10_000m, Assert.Single(await suppliers.GetOpenBillsAsync(supplier)).Open);
        Assert.True(Assert.Single(await suppliers.GetPaymentsAsync()).IsTakenBack);
        Assert.Equal((0m, 10_000m), ((await suppliers.GetAsync(supplier)).Totals!.Payments, (await suppliers.GetAsync(supplier)).Totals!.Payable));

        // An advance is something the supplier owes the shop: an asset, not a smaller debt.
        var other = await suppliers.CreateAsync(new SupplierInput("Bata Wholesale"));
        await suppliers.PayAsync(new SupplierPaymentRequest(other, 3_000m, Today, till.Method(SystemPaymentMethods.BankTransfer), "TT-1", Guid.CreateVersion7()));
        var sheet = await Reports(host).RunAsync(FinancialReportKind.BalanceSheet, Today, Today);
        Assert.Equal((3_000m, 10_000m), (Cell(sheet, "Supplier advances", "Amount"), Cell(sheet, "Suppliers (accounts payable)", "Amount")));
        await AssertEverythingAgreesAsync(host);
    }

    // ------------------------------------------------------------------ banks

    [Fact]
    public async Task A_bank_statement_is_matched_only_when_it_agrees_to_the_rupee()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var banks = host.Get<BankService>();
        await banks.AddAsync(new NewBankAccount("Meezan Bank", "D House of Super Steps", "0123456789", 50_000m, Today.AddDays(-5)));
        await banks.AddAsync(new NewBankAccount("HBL", "D House of Super Steps", "9876543210", 0m, Today));
        await Assert.ThrowsAsync<AppValidationException>(() => banks.AddAsync(new NewBankAccount("HBL", "D House of Super Steps", "9876543210", 0m, Today)));
        var accounts = await banks.GetAccountsAsync();
        Assert.Equal([SystemAccounts.Bank, "1101", SystemAccounts.MobileWallets], accounts.Select(a => a.Code));
        Assert.Equal((50_000m, 0m), (accounts[0].Balance, accounts[1].Balance));
        Assert.DoesNotContain("0123456789", accounts[0].ToString(), StringComparison.Ordinal);

        // Card sales go to HBL from now on.
        var card = (await banks.GetPaymentMethodsAsync()).Single(m => m.Name == SystemPaymentMethods.DebitCard);
        await banks.SetPaymentMethodAccountAsync(card.MethodId, accounts[1].AccountId);
        await Assert.ThrowsAsync<AppValidationException>(async () => await banks.SetPaymentMethodAccountAsync(card.MethodId, await AccountIdAsync(host, SystemAccounts.CashInShop)));
        Assert.Equal(accounts[1].AccountId, (await banks.GetPaymentMethodsAsync()).Single(m => m.MethodId == card.MethodId).AccountId);

        await SpendAsync(host, "Electricity", 12_000m);
        await SpendAsync(host, "Internet", 3_000m);
        var bank = accounts[0].AccountId;
        var sheet = await banks.GetSheetAsync(bank, Today);
        Assert.Equal((0m, 35_000m, 3), (sheet.MatchedBalance, sheet.BookBalance, sheet.Entries.Count));

        // The internet bill is not on the statement yet, and the bank took 500 of charges the books do not know.
        var onStatement = sheet.Entries.Where(e => e.Amount != -3_000m).Select(e => e.LineId).ToList();
        var request = new FinishReconciliationRequest(bank, Today, 37_500m, onStatement, "December");
        var difference = await Assert.ThrowsAsync<AppValidationException>(() => banks.FinishAsync(request));
        Assert.Contains("500", difference.Message, StringComparison.Ordinal);
        await SpendAsync(host, "Bank Charges", 500m);
        var charges = (await banks.GetSheetAsync(bank, Today)).Entries.Single(e => e.Amount == -500m).LineId;
        await banks.FinishAsync(request with { LineIds = [.. onStatement, charges] });

        var history = Assert.Single(await banks.GetHistoryAsync(bank));
        Assert.Equal((37_500m, 34_500m, 3, true), (history.StatementBalance, history.BookBalance, history.Entries, history.CanUndo));
        Assert.Equal(-3_000m, Assert.Single((await banks.GetSheetAsync(bank, Today)).Entries).Amount);
        Assert.Equal(Today, (await banks.GetAccountsAsync())[0].MatchedUntil);
        await Assert.ThrowsAsync<AppValidationException>(() => banks.FinishAsync(request)); // already matched

        await banks.UndoLastAsync(bank);
        Assert.Empty(await banks.GetHistoryAsync(bank));
        Assert.Equal(4, (await banks.GetSheetAsync(bank, Today)).Entries.Count);
        await AssertEverythingAgreesAsync(host);
    }

    // ------------------------------------------------------------------ closing

    [Fact]
    public async Task A_closed_month_accepts_nothing_and_only_the_latest_can_be_opened_again()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] });
        var periods = host.Get<PeriodService>();
        var year = Assert.Single(await periods.GetYearsAsync());
        Assert.Equal(("FY 2026-27", 12, false), (year.Name, year.Periods.Count, year.CanClose));
        var december = year.Periods.Single(p => p.Name == "December 2026");
        Assert.False(december.CanClose);
        await Assert.ThrowsAsync<AppValidationException>(() => periods.CloseMonthAsync(december.Id)); // not over yet

        host.Clock.Advance(TimeSpan.FromDays(25)); // 7 January 2027
        var open = await Assert.ThrowsAsync<AppValidationException>(() => periods.CloseMonthAsync(december.Id));
        Assert.Contains("shift", open.Message, StringComparison.OrdinalIgnoreCase);
        var shifts = host.Get<ShiftService>();
        await shifts.CloseShiftAsync(new CloseShiftRequest((await shifts.GetDeskAsync()).Shift!.Shift.Id, CashCountInput.Total(OpeningCash + Retail)));
        await periods.CloseMonthAsync(december.Id);
        var months = Assert.Single(await periods.GetYearsAsync()).Periods;
        Assert.Equal(6, months.Count(p => p.IsClosed)); // July to December
        Assert.Equal("December 2026", months.Single(p => p.CanReopen).Name);

        // Nothing gets into a closed month: not a voucher, not an expense, not straight into the database.
        var (bank, petty) = (await AccountIdAsync(host, SystemAccounts.Bank), await AccountIdAsync(host, SystemAccounts.PettyCash));
        var refused = await Assert.ThrowsAsync<AppValidationException>(() => VoucherAsync(host, VoucherKind.Contra, null, new VoucherLineInput(bank, 0, 100m), new VoucherLineInput(petty, 100m, 0)));
        Assert.Contains("December 2026 are closed", refused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() => SpendAsync(host, "Electricity", 100m, date: Today));
        await using (var db = host.CreateDbContext())
        {
            var entry = new JournalEntry((await db.Branches.SingleAsync()).Id, Today, "Into a closed month", DocumentType.JournalVoucher, Guid.CreateVersion7());
            entry.Debit(petty, 1m);
            entry.Credit(bank, 1m);
            db.JournalEntries.Add(entry);
            await db.SaveChangesAsync();
            entry.Post("X-1", host.Clock.GetUtcNow().UtcDateTime, null);
            await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());
        }

        await SpendAsync(host, "Electricity", 100m); // January is open

        var november = months.Single(p => p.Name == "November 2026");
        await Assert.ThrowsAsync<AppValidationException>(() => periods.ReopenMonthAsync(november.Id, "Bill found"));
        await Assert.ThrowsAsync<AppValidationException>(() => periods.ReopenMonthAsync(december.Id, " "));
        await periods.ReopenMonthAsync(december.Id, "Bill found");
        await SpendAsync(host, "Electricity", 100m, date: Today);
        await using var after = host.CreateDbContext();
        Assert.Equal((6, 1), (await after.AuditLogs.CountAsync(a => a.Action == AuditActions.PeriodClosed), await after.AuditLogs.CountAsync(a => a.Action == AuditActions.PeriodReopened)));
    }

    [Fact]
    public async Task Closing_the_year_moves_profit_and_drawings_to_retained_earnings_and_keeps_the_reports()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 9_000m)] });
        await SpendAsync(host, "Shop Rent", 1_500m);
        var bank = till.Method(SystemPaymentMethods.BankTransfer);
        await host.Get<OwnerMoneyService>().SaveAsync(new OwnerMoneyRequest(OwnerMoneyKind.Drawing, Today, 1_000m, bank, null, null, "TT-2", Guid.CreateVersion7()));
        var shifts = host.Get<ShiftService>();
        await shifts.CloseShiftAsync(new CloseShiftRequest((await shifts.GetDeskAsync()).Shift!.Shift.Id, CashCountInput.Total(OpeningCash + 9_000m)));
        var periods = host.Get<PeriodService>();
        var year = Assert.Single(await periods.GetYearsAsync());
        await Assert.ThrowsAsync<AppValidationException>(() => periods.CloseYearAsync(year.Id));
        var before = await ProfitAsync(host);
        Assert.Equal(2_500m, before.NetProfit);

        host.Clock.Advance(TimeSpan.FromDays(210)); // 11 July 2027
        var end = new DateOnly(2027, 6, 30);
        var sheetBefore = await Reports(host).RunAsync(FinancialReportKind.BalanceSheet, end, end);
        await periods.CloseMonthAsync(year.Periods[^1].Id);
        await periods.CloseYearAsync(year.Id);
        await periods.CloseYearAsync(year.Id); // a second click does nothing

        Assert.Equal((-1_500m, 0m, 0m, 0m), (await AccountAsync(host, SystemAccounts.RetainedEarnings), await AccountAsync(host, SystemAccounts.Sales),
            await AccountAsync(host, SystemAccounts.ShopRent), await AccountAsync(host, SystemAccounts.OwnersDrawings)));
        Assert.Equal(before, await Reports(host).GetProfitAsync(year.Start, end)); // the closing entry itself is not profit or loss
        Assert.Equal(0m, Cell(await Reports(host).RunAsync(FinancialReportKind.ProfitAndLoss, new DateOnly(2027, 6, 1), end), "Net profit", "Amount")); // nor a loss of June
        var sheet = await Reports(host).RunAsync(FinancialReportKind.BalanceSheet, end, end);
        Assert.Equal((0m, Cell(sheetBefore, "Total owner's equity", "Total")), (Cell(sheet, "Profit of years not closed yet", "Total"), Cell(sheet, "Total owner's equity", "Total")));
        Assert.Contains("assets equal", sheet.Note!, StringComparison.Ordinal);

        var years = await periods.GetYearsAsync();
        Assert.Equal(["FY 2027-28", "FY 2026-27"], years.Select(y => y.Name)); // the new year is there
        Assert.True(years[1] is { IsClosed: true, CanClose: false } && years[1].Periods.All(p => p is { IsClosed: true, CanReopen: false }));
        await Assert.ThrowsAsync<AppValidationException>(() => periods.ReopenMonthAsync(years[1].Periods[^1].Id, "Too late"));
        await Assert.ThrowsAsync<AppValidationException>(() => SpendAsync(host, "Electricity", 100m, date: end));
        await SpendAsync(host, "Electricity", 100m);
        Assert.Equal(-100m, (await Reports(host).GetProfitAsync(new DateOnly(2027, 7, 1), new DateOnly(2027, 7, 11))).NetProfit);
        await using var db = host.CreateDbContext();
        Assert.Single(await db.JournalEntries.Where(j => j.SourceDocumentType == DocumentType.YearClosing).ToListAsync());
    }

    // ------------------------------------------------------------------ books, chart and permissions

    [Fact]
    public async Task The_books_show_every_entry_with_running_balances()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] });
        await SpendAsync(host, "Internet", 2_000m);

        var cash = await Reports(host).RunAsync(FinancialReportKind.CashBook, Today, Today);
        Assert.Equal(2, cash.Rows.Count); // the balance before, and the sale
        Assert.Equal((Retail, Retail), (cash.Totals![5], cash.Totals[7]));
        var bank = await Reports(host).RunAsync(FinancialReportKind.BankBook, Today, Today, await AccountIdAsync(host, SystemAccounts.Bank));
        Assert.Equal((2_000m, -2_000m), (bank.Totals![6], bank.Totals[7]));
        var ledger = await Reports(host).RunAsync(FinancialReportKind.GeneralLedger, Today, Today, await AccountIdAsync(host, SystemAccounts.Sales));
        Assert.Equal("4,500.00 Cr", ledger.Totals![6]);
        await Assert.ThrowsAsync<AppValidationException>(() => Reports(host).RunAsync(FinancialReportKind.GeneralLedger, Today, Today));
        await Assert.ThrowsAsync<AppValidationException>(() => Reports(host).RunAsync(FinancialReportKind.Journal, Today, Today.AddDays(-1)));
        var journal = await Reports(host).RunAsync(FinancialReportKind.Journal, Today, Today);
        Assert.Equal(journal.Totals![3], journal.Totals[4]);

        using var file = new MemoryStream();
        await Reports(host).ExportAsync(FinancialReportKind.ProfitAndLoss, MonthStart, Today, null, file);
        Assert.True(file.Length > 1_000);
    }

    [Fact]
    public async Task The_shop_can_add_accounts_but_not_remove_the_ones_the_application_needs()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var chart = host.Get<ChartOfAccountsService>();
        Assert.Equal("1610", await chart.CreateAsync(AccountGroup.FixedAssets, "Air conditioners"));
        Assert.Equal("1611", await chart.CreateAsync(AccountGroup.FixedAssets, "Computers"));
        await Assert.ThrowsAsync<AppValidationException>(() => chart.CreateAsync(AccountGroup.FixedAssets, "computers"));
        await Assert.ThrowsAsync<AppValidationException>(() => chart.CreateAsync(AccountGroup.Sales, "More sales"));

        var all = await chart.GetAsync();
        var coolers = all.Single(a => a.Code == "1610");
        Assert.True(coolers is { CanRename: true, CanSwitchOff: true, IsActive: true, GroupName: "Fixed assets" });
        var bank = all.Single(a => a.Code == SystemAccounts.Bank);
        await Assert.ThrowsAsync<AppValidationException>(() => chart.SetActiveAsync(bank.Id, false));
        await Assert.ThrowsAsync<AppValidationException>(() => chart.RenameAsync(all.Single(a => a.Code == SystemAccounts.ShopRent).Id, "Rent")); // belongs to its category
        await chart.RenameAsync(coolers.Id, "Air conditioners and fans");

        await VoucherAsync(host, VoucherKind.Payment, bank.Id, new VoucherLineInput(coolers.Id, 90_000m, 0));
        await Assert.ThrowsAsync<AppValidationException>(() => chart.SetActiveAsync(coolers.Id, false)); // it has a balance
        Assert.Equal(90_000m, (await chart.GetAsync()).Single(a => a.Id == coolers.Id).Balance);
        await chart.SetActiveAsync(all.Single(a => a.Code == "1611").Id, false);
        Assert.DoesNotContain((await host.Get<VoucherService>().GetAccountsAsync(VoucherKind.Journal)).Accounts, a => a.Code == "1611");
    }

    [Fact]
    public async Task Every_account_the_owner_asked_for_is_in_the_chart_in_the_right_group()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var chart = (await host.Get<ChartOfAccountsService>().GetAsync()).ToDictionary(a => a.Code, a => a.Group);
        foreach (var (group, codes) in new Dictionary<AccountGroup, string[]>
                 {
                     [AccountGroup.CashAndBank] = [SystemAccounts.CashInShop, SystemAccounts.PettyCash, SystemAccounts.Bank],
                     [AccountGroup.Receivables] = [SystemAccounts.Customers],
                     [AccountGroup.Stock] = [SystemAccounts.Inventory],
                     [AccountGroup.OtherCurrentAssets] = [SystemAccounts.SupplierAdvances, SystemAccounts.RecoverableTax],
                     [AccountGroup.FixedAssets] = [SystemAccounts.FixedAssets],
                     [AccountGroup.Payables] = [SystemAccounts.Suppliers, SystemAccounts.ExpensesPayable, SystemAccounts.GoodsReceivedNotBilled],
                     [AccountGroup.TaxPayable] = [SystemAccounts.SalesTax, SystemAccounts.IncomeTaxPayable],
                     [AccountGroup.OtherLiabilities] = [SystemAccounts.GiftCards, SystemAccounts.CustomerAdvances, SystemAccounts.OtherLiabilities],
                     [AccountGroup.Equity] = [SystemAccounts.OwnersCapital, SystemAccounts.OwnersDrawings, SystemAccounts.RetainedEarnings],
                     [AccountGroup.Sales] = [SystemAccounts.Sales, SystemAccounts.WholesaleSales, SystemAccounts.SalesReturns],
                     [AccountGroup.OtherIncome] = [SystemAccounts.OtherIncome],
                     [AccountGroup.CostOfSales] = [SystemAccounts.CostOfGoodsSold, SystemAccounts.AccessoriesCostOfSales],
                     [AccountGroup.OperatingExpenses] = [SystemAccounts.ShopRent, SystemAccounts.EmployeeSalaries, SystemAccounts.InventoryAdjustments],
                     [AccountGroup.IncomeTax] = [SystemAccounts.IncomeTaxExpense],
                 })
        {
            Assert.All(codes, c => Assert.Equal(group, chart[c]));
        }
    }

    [Fact]
    public async Task Costs_and_results_are_hidden_from_people_without_the_permission()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] });
        await SpendAsync(host, "Employee Salaries", 40_000m);
        await SpendAsync(host, "Electricity", 2_000m);
        var salaries = await AccountIdAsync(host, SystemAccounts.EmployeeSalaries);
        var dashboard = host.Get<DashboardService>();

        // An auditor reads everything except salaries, and changes nothing.
        await SignInAsAsync(host, SystemRoles.Auditor, "auditor");
        foreach (var report in FinancialReportService.Catalog.Where(r => !r.NeedsAccount))
        {
            var table = await Reports(host).RunAsync(report.Kind, MonthStart, Today);
            Assert.DoesNotContain(table.Rows, r => r.OfType<string>().Any(t => t.Contains("salar", StringComparison.OrdinalIgnoreCase) && t.Trim() != AccountsAccessName));
        }

        Assert.Equal(40_000m, Cell(await Reports(host).RunAsync(FinancialReportKind.ProfitAndLoss, MonthStart, Today), AccountsAccessName, "Amount"));
        await Assert.ThrowsAsync<AppValidationException>(() => Reports(host).RunAsync(FinancialReportKind.GeneralLedger, MonthStart, Today, salaries));
        Assert.Null((await host.Get<ChartOfAccountsService>().GetAsync()).Single(a => a.Id == salaries).Balance);
        Assert.DoesNotContain(await Reports(host).GetLedgerAccountsAsync(), a => a.Id == salaries);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<VoucherService>().GetAccountsAsync(VoucherKind.Journal));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => VoucherAsync(host, VoucherKind.Journal, null));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<ChartOfAccountsService>().CreateAsync(AccountGroup.FixedAssets, "Car"));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<PeriodService>().CloseMonthAsync(Guid.CreateVersion7()));

        // A manager sees sales, not what the shop earns.
        await SignInAsOwnerAsync(host);
        await SignInAsAsync(host, SystemRoles.Manager, "manager");
        var figures = await dashboard.GetOwnerFiguresAsync();
        Assert.Equal(Retail, figures.SalesToday);
        Assert.Equal((null, null, null, null, null, null), (figures.GrossProfitToday, figures.ExpensesToday, figures.OperatingProfitToday, figures.NetProfitThisMonth, figures.CashInHand, figures.InventoryValue));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Reports(host).RunAsync(FinancialReportKind.ProfitByArticle, MonthStart, Today));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Reports(host).GetProfitAsync(MonthStart, Today));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<PeriodService>().CheckAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<BankService>().GetAccountsAsync());
        Assert.Empty(await host.Get<CustomerAccountService>().GetListAsync()); // may receive customer payments
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<CustomerAccountService>().WriteOffAsync(Guid.CreateVersion7(), 1m, "x", Guid.CreateVersion7()));

        // A cashier sees none of it.
        await SignInAsOwnerAsync(host);
        await SignInAsCashierAsync(host);
        Assert.False((await dashboard.GetOwnerFiguresAsync()).Any);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<CustomerAccountService>().GetListAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<GiftCardService>().GetListAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<VoucherService>().GetListAsync(MonthStart, Today));
    }

    private const string AccountsAccessName = "Private expenses (salaries and similar)";
}
