using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Application.Tax;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Tax;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.AccountingTests;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The figures of the reports and the dashboard, checked against numbers worked out by hand and against a plain
/// addition of the stored documents that shares no code with the reports.
/// </summary>
public sealed class CalculationTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time
    private const string Cash = SystemPaymentMethods.Cash;

    private static async Task<ReportTable> RunAsync(TestHost host, ReportId id, DateOnly? from = null, DateOnly? to = null) =>
        (await host.Get<ReportCenterService>().RunAsync(new ReportRequest(id, from ?? Today, to ?? from ?? Today))).Table;

    private static int Column(ReportTable table, string name)
    {
        var index = table.Columns.ToList().FindIndex(c => c.Name == name);
        return index >= 0 ? index : throw new InvalidOperationException($"{table.Title} has no column {name}: {string.Join(", ", table.Columns.Select(c => c.Name))}");
    }

    private static decimal Total(ReportTable table, string column) => Convert.ToDecimal(table.Totals![Column(table, column)], System.Globalization.CultureInfo.InvariantCulture);

    private static decimal Cell(ReportTable table, string row, string column) =>
        Convert.ToDecimal(table.Rows.Single(r => ((string?)r[0])?.Trim() == row)[Column(table, column)] ?? 0m, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Offers_and_membership_are_counted_once_in_the_discounts()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await host.Get<LoyaltyService>().SaveLevelAsync(new SaveLevelRequest(null, "Silver", 0, 10m, 1m));
        var member = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Ayesha Khan", "0300-1234567", JoinMembership: true));
        await host.Get<PromotionService>().SaveAsync(new SavePromotionRequest(null, "Heel 20%", null,
            new PromotionTerms(PromotionType.Article, DiscountType.Percentage, 20, Today, Today.AddDays(9)) { WithMembership = true }, [(PromotionTargetKind.Article, till.Shop.Heel)]));

        // 4,500 − 900 (offer) − 100 (cashier, on the item) − 200 (cashier, on the bill) = 3,300; − 330 (member 10%) = 2,970.
        var sale = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1, discount: 100m)) with
        {
            CustomerId = member.Id, BillDiscount = 200m, Payments = [Pay(till, Cash, 2_970m)],
        });
        Assert.Equal(2_970m, sale.Total);

        Assert.Equal(1_530m, Total(await RunAsync(host, ReportId.InvoiceSales), "Discount"));
        var discounts = await RunAsync(host, ReportId.Discounts);
        Assert.Equal((100m, 900m, 200m, 330m), (Total(discounts, "On items"), Total(discounts, "Offers"), Total(discounts, "On the bill"), Total(discounts, "Membership")));
        Assert.Equal((1_530m, 2_970m), (Total(discounts, "Total discount"), Total(discounts, "Bill total")));
        Assert.Equal(1_530m, Total(await RunAsync(host, ReportId.CustomerPurchases), "Discounts"));
        var profit = await RunAsync(host, ReportId.ProfitAndLoss);
        Assert.Equal((4_500m, -1_530m, 2_970m), (Cell(profit, "Gross sales", "Amount"), Cell(profit, "less discounts", "Amount"), Cell(profit, "Net revenue", "Amount")));
    }

    [Fact]
    public async Task A_supplier_payment_taken_back_is_not_counted_as_paid()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var suppliers = host.Get<SupplierService>();
        var supplier = await suppliers.CreateAsync(new SupplierInput("Stylo Traders", PaymentTermsDays: 30));
        var bank = (await suppliers.GetPaymentMethodsAsync()).Single(m => m.Name == SystemPaymentMethods.BankTransfer).Id;
        await host.Get<PurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, till.Shop.Warehouse, Today, "B-1",
            [new PurchaseLineInput(till.Variant("1056-BLK-37"), 4, 2_500m)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()));
        var wrong = await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 6_000m, Today, bank, "TT-1", Guid.CreateVersion7()));
        await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 2_500m, Today, bank, "TT-2", Guid.CreateVersion7()));
        host.Clock.Advance(TimeSpan.FromDays(1));
        await suppliers.ReversePaymentAsync(wrong.Id, "Wrong amount", Guid.CreateVersion7());
        var next = Today.AddDays(1);

        // Each day shows what happened on it; both days together show what was really paid.
        Assert.Equal(8_500m, Total(await RunAsync(host, ReportId.SupplierPayments), "Amount"));
        Assert.Equal(-6_000m, Total(await RunAsync(host, ReportId.SupplierPayments, next), "Amount"));
        var both = await RunAsync(host, ReportId.SupplierPayments, Today, next);
        Assert.Equal((3, 2_500m), (both.Rows.Count, Total(both, "Amount")));
        Assert.Equal(2_500m, Total(await RunAsync(host, ReportId.SupplierPurchases, Today, next), "Paid in these days"));
        Assert.Equal(2_500m, Total(await RunAsync(host, ReportId.PurchaseHistory, Today, next), "Paid"));
        Assert.Equal(7_500m, Total(await RunAsync(host, ReportId.SupplierPayable, next), "Balance"));
        var money = await host.Get<Application.Expenses.ExpenseReportService>().RunAsync(Application.Expenses.ExpenseReportKind.MoneyOut, Today, next);
        Assert.Equal(2_500m, Cell(money, "Paid to suppliers", "Amount"));
    }

    [Fact]
    public async Task Loyalty_points_given_back_for_a_return_are_shown_and_every_return_adds_up()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await host.Get<LoyaltyService>().SaveSettingsAsync(new LoyaltySettings(true, 100m, 2m, 10, null, 0m)); // 1 point for Rs 100, worth Rs 2
        till = till with { Info = await till.Sales.GetTillAsync() };
        var member = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Ayesha Khan", "0300-1234567", JoinMembership: true));
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with { CustomerId = member.Id, Payments = [Pay(till, Cash, 9_000m)] }); // 90 points
        var second = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            CustomerId = member.Id, Payments = [Pay(till, SystemPaymentMethods.LoyaltyPoints, 100m), Pay(till, Cash, 4_400m)],
        });
        var returns = host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(second.SaleId)).Lines[0].SaleLineId;
        await returns.ReturnAsync(ReturnsTests.Return(till, second.SaleId, line, 1));

        var report = await RunAsync(host, ReportId.ReturnsAndExchanges);
        Assert.Equal((4_500m, 0m, 100m, 4_400m), (Total(report, "Value returned"), Total(report, "Used for new items"), Total(report, "Points given back"), Total(report, "Paid back")));
        var payments = await RunAsync(host, ReportId.PaymentMethods);
        Assert.Equal((13_400m, 4_400m), (Cell(payments, "Cash", "Received"), Cell(payments, "Cash", "Paid back")));
        Assert.Equal((100m, 100m), (Cell(payments, "Loyalty points", "Received"), Cell(payments, "Loyalty points", "Paid back")));
        Assert.Equal(9_000m, Total(payments, "Net")); // the two pairs kept
        var desk = await host.Get<CashReportService>().GetReportAsync(Today, Today);
        Assert.Equal(9_000m, desk.Payments.Sum(p => p.Received - p.Refunded));
    }

    [Fact]
    public async Task Gross_sales_are_the_full_prices_whichever_way_a_discount_is_taxed()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await TaxTests.RegisterForSalesTaxAsync(host);
        var group = await host.Get<TaxService>().AddGroupAsync(new TaxGroupInput("Standard", 18m, PricesIncludeTax: true, IsExempt: false));
        await using (var db = host.CreateDbContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Products\" SET \"TaxCategoryId\" = {group} WHERE \"Id\" = {till.Shop.Heel}");
        }

        // Tax on what is paid: 4,000 holds 610.17 of tax, so 3,389.83 is sales. The full price without tax is 3,813.56.
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1, discount: 500m)) with { Payments = [Pay(till, Cash, 4_000m)] });
        var after = await RunAsync(host, ReportId.ProfitAndLoss);
        Assert.Equal((3_813.56m, -423.73m, 3_389.83m), (Cell(after, "Gross sales", "Amount"), Cell(after, "less discounts", "Amount"), Cell(after, "Net revenue", "Amount")));

        // Tax on the full price: 686.44, so 3,313.56 is sales, and the shop bears the whole 500 of discount.
        host.Clock.Advance(TimeSpan.FromDays(1));
        await host.Get<TaxService>().SaveSettingsAsync(new TaxSettings(TaxRounding.PerLine, DiscountTaxTreatment.OnFullPrice));
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1, discount: 500m)) with { Payments = [Pay(till, Cash, 4_000m)] });
        var full = await RunAsync(host, ReportId.ProfitAndLoss, Today.AddDays(1));
        Assert.Equal((3_813.56m, -500m, 3_313.56m), (Cell(full, "Gross sales", "Amount"), Cell(full, "less discounts", "Amount"), Cell(full, "Net revenue", "Amount")));
    }

    /// <summary>
    /// Two days with everything in them: tax, an item discount, a bill discount, a sale on account, a return, an exchange, a supplier
    /// bill and expenses. Every report must say the same, and the same as a plain addition of the stored lines.
    /// </summary>
    [Fact]
    public async Task Every_report_and_the_dashboard_agree_with_a_plain_addition_of_the_documents()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var (_, boot) = await ArticleAsync(till, "3001", cost: 2_500m, retail: 4_000m, stock: 8);
        await TaxTests.RegisterForSalesTaxAsync(host);
        var group = await host.Get<TaxService>().AddGroupAsync(new TaxGroupInput("Standard", 18m, PricesIncludeTax: true, IsExempt: false));
        await using (var db = host.CreateDbContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Products\" SET \"TaxCategoryId\" = {group} WHERE \"Id\" = {till.Shop.Heel}");
        }

        var customer = await host.Get<CustomerService>().SaveAsync(new SaveCustomerRequest(null, "Ayesha Khan", "0300-1234567", null, null, null, null, IsMember: false,
            Category: Domain.Customers.CustomerCategory.Regular, CreditLimit: 50_000m, Notes: null, AllowsMessages: false));
        var first = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 3, discount: 250m), new SaleLineInput(boot, 1, 4_000m, 0m)) with
        {
            BillDiscount = 777m, Payments = [Pay(till, Cash, 17_000m)],
        });
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 2)) with
        {
            CustomerId = customer, Payments = [Pay(till, SystemPaymentMethods.CustomerCredit, 6_000m), Pay(till, Cash, 3_000m)],
        });
        await SpendAsync(host, "Electricity", 1_234.56m);
        host.Clock.Advance(TimeSpan.FromDays(1));
        var returns = host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(first.SaleId)).Lines[0].SaleLineId;
        await returns.ReturnAsync(ReturnsTests.Return(till, first.SaleId, line, 1));
        await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), first.SaleId, [new Application.Sales.ReturnLineInput(line, 1, ReturnCondition.Damaged, "Sole came off")],
            Bill(new SaleLineInput(boot, 2, 4_000m, 0m)) with { Payments = [Pay(till, Cash, 5_000m)] }, till.Method(Cash), null, null));
        await till.Sales.CompleteAsync(Bill(new SaleLineInput(boot, 1, 4_000m, 0m)) with { Payments = [Pay(till, Cash, 4_000m)] });
        await SpendAsync(host, "Tea and Refreshments", 300m);
        var (from, to) = (Today, Today.AddDays(1));

        // The plain addition: every stored line, one by one.
        decimal sold, back, tax, taxBack, bills, refunds, cost;
        int pieces, piecesBack;
        await using (var db = host.CreateDbContext())
        {
            var lines = await db.SaleLines.AsNoTracking().ToListAsync();
            var backLines = await db.SaleReturnLines.AsNoTracking().ToListAsync();
            (sold, tax, pieces) = (lines.Sum(l => l.NetAmount), lines.Sum(l => l.TaxAmount), lines.Sum(l => l.Quantity));
            (back, taxBack, piecesBack) = (backLines.Sum(l => l.RefundAmount), backLines.Sum(l => l.TaxAmount), backLines.Sum(l => l.Quantity));
            bills = (await db.Sales.AsNoTracking().ToListAsync()).Sum(s => s.GrandTotal);
            refunds = (await db.SaleReturns.AsNoTracking().ToListAsync()).Sum(r => r.RefundTotal);
            cost = -(await db.InventoryTransactions.AsNoTracking().ToListAsync()).Where(t => t.SourceDocumentType is Domain.Common.DocumentType.Sale or Domain.Common.DocumentType.SaleReturn)
                .Sum(t => t.ValueChange);
        }

        Assert.Equal((bills, refunds), (sold, back)); // a bill is the sum of its lines, to the paisa
        Assert.True(tax > 0 && taxBack > 0);
        var net = sold - tax - (back - taxBack);
        foreach (var id in new[] { ReportId.DailySales, ReportId.WeeklySales, ReportId.MonthlySales, ReportId.AnnualSales, ReportId.ArticleSales, ReportId.ProductSales, ReportId.SizeSales,
                     ReportId.ColourSales, ReportId.CategorySales, ReportId.BrandSales, ReportId.CashierSales, ReportId.EmployeeSales, ReportId.GrossProfitMargin })
        {
            var table = await RunAsync(host, id, from, to);
            Assert.True(net == Total(table, "Net sales"), $"{table.Title}: {Total(table, "Net sales")} instead of {net}");
        }

        var daily = await RunAsync(host, ReportId.DailySales, from, to);
        Assert.Equal((pieces, piecesBack, tax - taxBack, sold - back),
            ((int)Total(daily, "Pieces sold"), (int)Total(daily, "Pieces returned"), Total(daily, "Sales tax"), Total(daily, "Net with tax")));
        var taxes = await RunAsync(host, ReportId.Tax, from, to);
        Assert.Equal((net, tax - taxBack), (Total(taxes, "Net sales before tax"), Total(taxes, "Net tax")));
        var invoices = await RunAsync(host, ReportId.InvoiceSales, from, to);
        Assert.Equal((bills, tax), (Total(invoices, "Bill total"), Total(invoices, "Sales tax")));
        var byCustomer = await RunAsync(host, ReportId.CustomerPurchases, from, to);
        Assert.Equal((bills, refunds, bills - refunds), (Total(byCustomer, "Bought"), Total(byCustomer, "Returned"), Total(byCustomer, "Kept")));
        var returned = await RunAsync(host, ReportId.ReturnsAndExchanges, from, to);
        Assert.Equal(refunds, Total(returned, "Value returned"));
        Assert.Equal(refunds, Total(returned, "Used for new items") + Total(returned, "Points given back") + Total(returned, "Paid back"));

        // Money: what came in for the bills less what went out for the returns is the goods the customers kept.
        Assert.Equal(bills - refunds, Total(await RunAsync(host, ReportId.PaymentMethods, from, to), "Net"));
        Assert.Equal(6_000m, Total(await RunAsync(host, ReportId.CreditSales, from, to), "On account"));
        Assert.Equal(6_000m, Total(await RunAsync(host, ReportId.CustomerBalances), "Owes"));

        // Profit: the statement, the reports by article and category, and the dashboard.
        var profit = await RunAsync(host, ReportId.ProfitAndLoss, from, to);
        const decimal spent = 1_534.56m;
        Assert.Equal((net, net - cost), (Cell(profit, "Net revenue", "Amount"), Cell(profit, "Gross profit", "Amount")));
        Assert.Equal(spent, Total(await RunAsync(host, ReportId.ExpenseCategories, from, to), "Amount"));
        Assert.Equal(net - cost - spent, Cell(profit, "Operating profit", "Amount"));
        foreach (var id in new[] { ReportId.ArticleGrossProfit, ReportId.CategoryGrossProfit, ReportId.DailyGrossProfit })
        {
            var table = await RunAsync(host, id, from, to);
            Assert.Equal((net, cost, net - cost), (Total(table, "Net revenue"), Total(table, "Cost of goods sold"), Total(table, "Gross profit")));
        }

        var analysis = await host.Get<DashboardAnalysisService>().GetAsync(new DashboardFilter(from, to));
        Assert.Equal((net, net - cost, spent, pieces - piecesBack), (analysis.Sales!.Value, analysis.GrossProfit!.Value, analysis.Expenses!.Value, analysis.Pieces!.Value));
        Assert.Equal(net, analysis.Categories.Sum(c => c.Amount));
        var today = await RunAsync(host, ReportId.DailySales, to, to);
        var figures = await host.Get<DashboardService>().GetOwnerFiguresAsync();
        Assert.Equal((Total(today, "Net sales"), net), (figures.SalesToday!.Value, figures.SalesThisMonth!.Value));
        Assert.Equal(Total(today, "Net sales"), (await host.Get<DashboardService>().GetSalesByTimeAsync()).Sales);

        // Stock and the books.
        var valuation = await RunAsync(host, ReportId.StockValuation);
        Assert.Equal(Total(valuation, "Stock value"), await AccountAsync(host, SystemAccounts.Inventory));
        Assert.Equal(Total(valuation, "Stock value"), figures.InventoryValue);
        foreach (var id in new[] { ReportId.ArticleInventory, ReportId.SizeStock, ReportId.ColourStock, ReportId.LocationStock })
        {
            var table = await RunAsync(host, id);
            Assert.Equal((Total(valuation, "Good") + Total(valuation, "Damaged"), Total(valuation, "Stock value")), (Total(table, "Total"), Total(table, "Stock value")));
        }

        var trial = await RunAsync(host, ReportId.TrialBalance, to, to);
        Assert.Equal(Total(trial, "Debit"), Total(trial, "Credit"));
        var sheet = await RunAsync(host, ReportId.BalanceSheet, to, to);
        Assert.Equal(Cell(sheet, "Total assets", "Total"), Cell(sheet, "Liabilities and owner's equity", "Total"));
        Assert.Contains("balances", sheet.Note!, StringComparison.Ordinal);
        Assert.DoesNotContain("do not explain", (await RunAsync(host, ReportId.CashFlow, from, to)).Note!, StringComparison.Ordinal);
        Assert.Equal(Total(await RunAsync(host, ReportId.CashBook, from, to), "Balance"), figures.CashInHand);
    }
}
