using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Sales;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.AccountingTests;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The owner's acceptance list (docs/PRODUCTION_READINESS.md): the accounting example worked out by hand, and one shop
/// that goes through every daily operation in a row, with no device connected. The books must agree after each part.
/// </summary>
public sealed class AcceptanceTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time
    private const string Cash = SystemPaymentMethods.Cash;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<ProfitFigures> ProfitAsync(TestHost host) => host.Get<FinancialReportService>().GetProfitAsync(Today, Today, cancellationToken: Ct);

    /// <summary>Every entry balances, the trial balance balances, and the books agree with stock, customers and suppliers.</summary>
    private static async Task AssertBooksAsync(TestHost host)
    {
        var checks = await host.Get<PeriodService>().CheckAsync(Ct);
        Assert.True(checks.All(c => c.IsOk), string.Join("; ", checks.Where(c => !c.IsOk).Select(c => $"{c.Name}: {c.Detail}")));
        await AssertStockAgreesAsync(host);
        await using var db = host.CreateDbContext();
        var entries = await db.JournalEntries.Include(j => j.Lines).ToListAsync(Ct);
        Assert.All(entries, e => Assert.Equal(e.Lines.Sum(l => l.Debit), e.Lines.Sum(l => l.Credit)));
        var trial = await host.Get<FinancialReportService>().RunAsync(FinancialReportKind.TrialBalance, Today, Today, cancellationToken: Ct);
        Assert.Contains("equal the credits", trial.Note!, StringComparison.Ordinal);
    }

    private static async Task<(int Pairs, decimal Value)> StockAsync(TestHost host, Guid variant)
    {
        await using var db = host.CreateDbContext();
        var balance = await db.InventoryBalances.AsNoTracking().SingleAsync(b => b.ProductVariantId == variant, Ct);
        var ledger = await db.InventoryTransactions.AsNoTracking().Where(t => t.ProductVariantId == variant).ToListAsync(Ct);
        Assert.Equal(balance.StockValue, ledger.Sum(t => t.ValueChange)); // the inventory ledger explains the balance
        Assert.Equal(balance.QuantityOnHand, ledger.Where(t => t.State == StockState.Good).Sum(t => t.QuantityChange));
        return (balance.QuantityOnHand, balance.StockValue);
    }

    [Fact]
    public async Task One_hundred_pairs_bought_ten_sold_one_returned_give_exactly_the_figures_worked_out_by_hand()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var category = (await host.Get<CatalogService>().GetCategoriesAsync(Ct))[0].Id;
        var article = await products.CreateAsync(new ProductInput("2001", "Formal Shoe", category, 2_000m, 3_500m), new VariantPlan(SizeSystem.EU, ["Black"], ["42"]), cancellationToken: Ct);
        var shoe = Assert.Single((await products.GetDetailsAsync(article, Ct)).Variants).Id;
        var warehouse = Assert.Single(await host.Get<StockService>().GetWarehousesAsync()).Id;
        await using (var db = host.CreateDbContext())
        {
            Assert.Equal(0, await db.InventoryBalances.SumAsync(b => b.QuantityOnHand, Ct)); // opening stock: none
        }

        var suppliers = host.Get<SupplierService>();
        var supplier = await suppliers.CreateAsync(new SupplierInput("Shoe Factory"), Ct);
        await host.Get<PurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, warehouse, Today, "B-1",
            [new PurchaseLineInput(shoe, 100, 2_000m, null)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()), Ct);
        Assert.Equal((100, 200_000m), await StockAsync(host, shoe));

        await OpenShiftAsync(host, 0m);
        var sales = host.Get<SaleService>();
        var till = await sales.GetTillAsync(Ct);
        var cash = till.PaymentMethods.Single(m => m.Name == Cash).Id;
        var sale = await sales.CompleteAsync(Bill(new SaleLineInput(shoe, 10, 3_500m, 0m)) with { Payments = [new SalePaymentInput(cash, 35_000m, null, null)] }, Ct);

        var sold = await ProfitAsync(host);
        Assert.Equal((35_000m, 20_000m, 15_000m), (sold.NetRevenue, sold.CostOfGoodsSold, sold.GrossProfit));
        Assert.Equal((90, 180_000m), await StockAsync(host, shoe));

        await SpendAsync(host, "Tea and Refreshments", 3_000m, paidBy: Cash);
        Assert.Equal(12_000m, (await ProfitAsync(host)).OperatingProfit);
        await AssertBooksAsync(host);

        var returns = host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(sale.SaleId, Ct)).Lines[0].SaleLineId;
        var back = await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), sale.SaleId,
            [new Application.Sales.ReturnLineInput(line, 1, ReturnCondition.Resellable, "Too small")], cash, null, null, null), Ct);
        Assert.Equal(3_500m, back.RefundPaid);

        var final = await ProfitAsync(host);
        Assert.Equal((31_500m, 18_000m, 13_500m, 10_500m, 10_500m),
            (final.NetRevenue, final.CostOfGoodsSold, final.GrossProfit, final.OperatingProfit, final.NetProfit));
        Assert.Equal((91, 182_000m), await StockAsync(host, shoe));
        Assert.Equal(182_000m, await AccountAsync(host, SystemAccounts.Inventory));
        Assert.Equal(-200_000m, await AccountAsync(host, SystemAccounts.Suppliers));

        // Cash: 35,000 in, 3,000 and 3,500 out; the drawer expects what the cash account holds.
        Assert.Equal(28_500m, await AccountAsync(host, SystemAccounts.CashInShop));
        Assert.Equal(28_500m, (await host.Get<ShiftService>().GetDeskAsync()).Shift!.Shift.Totals!.Expected);
        await AssertBooksAsync(host);
    }

    [Fact]
    public async Task A_shop_without_any_device_goes_through_every_daily_operation_and_the_books_agree()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        // 1-2: article 1056 with opening stock; the till is ready with a shift. No printer, scanner or drawer is set up.
        var till = await TillAsync(host);
        var devices = await host.Get<SystemSettingsService>().GetHardwareAsync(Ct);
        Assert.Null(devices.ReceiptPrinter);
        Assert.False(devices.BarcodeScanner || devices.CashDrawer);
        var heel = till.Variant("1056-BLK-36");

        // 3: more stock from a supplier.
        var suppliers = host.Get<SupplierService>();
        var supplier = await suppliers.CreateAsync(new SupplierInput("Stylo Traders"), Ct);
        await host.Get<PurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, till.Shop.Warehouse, Today, "INV-7",
            [new PurchaseLineInput(heel, 10, 2_500m, null)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()), Ct);
        Assert.Equal(20, await OnHandAsync(till, "1056-BLK-36"));

        // 4, 7, 8: found by its article number, sold for cash with change, no printer.
        var found = (await till.Sales.LookupAsync("1056", Ct)).Article!;
        var first = await till.Sales.CompleteAsync(Bill(new SaleLineInput(found.Variants.Single(v => v.Sku == "1056-BLK-36").VariantId, 1, Retail, 0m)) with
        {
            Payments = [Pay(till, Cash, 5_000m)],
        }, Ct);
        Assert.Equal(500m, first.Change);

        // 5, 6: several items with a discount.
        var second = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2), Line(till, "1056-BLK-37", 1)) with
        {
            BillDiscount = 500m,
            Payments = [Pay(till, Cash, 13_000m)],
        }, Ct);
        Assert.Equal((13_000m, 0m), (second.Total, second.Change));

        // 9, 10: the receipt, and the copy marked as one.
        Assert.False((await till.Sales.GetReceiptAsync(first.SaleId, again: false, Ct)).IsReprint);
        Assert.True((await till.Sales.GetReceiptAsync(first.SaleId, again: true, Ct)).IsReprint);

        // 11: held, resumed, sold.
        var held = await till.Sales.HoldAsync(new HoldRequest([new HeldLine(heel, 1, Retail, 0m)], 0m, null, SalePriceLevel.Retail, "Waiting"), Ct);
        var resumed = Assert.Single((await till.Sales.ResumeAsync(held, Ct)).Lines);
        await till.Sales.CompleteAsync(Bill(new SaleLineInput(resumed.Variant.VariantId, resumed.Quantity, resumed.UnitPrice, 0m)) with { Payments = [Pay(till, Cash, Retail)] }, Ct);

        // 12: another size for the first pair.
        var returns = host.Get<ReturnService>();
        var exchange = await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), first.SaleId,
            [new Application.Sales.ReturnLineInput((await returns.GetSaleAsync(first.SaleId, Ct)).Lines[0].SaleLineId, 1, ReturnCondition.Resellable, "Size")],
            Bill(Line(till, "1056-BLK-37", 1)), null, null, null), Ct);
        Assert.Equal((0m, 0m), (exchange.RefundPaid, exchange.CustomerPaid));

        // 13, 14: one of the two pairs of the second bill comes back; the refund is its share of what was paid.
        var refund = await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), second.SaleId,
            [new Application.Sales.ReturnLineInput((await returns.GetSaleAsync(second.SaleId, Ct)).Lines[0].SaleLineId, 1, ReturnCondition.Resellable, "Too tight")],
            till.Method(Cash), null, null, null), Ct);
        Assert.InRange(refund.RefundPaid, 4_333.33m, 4_333.34m); // 4,500 less its third of the 500 discount

        // 15, 16: a damaged pair, and a lost one.
        var stock = host.Get<StockAdjustmentService>();
        await stock.SubmitAsync(new AdjustmentRequest(till.Shop.Warehouse, AdjustmentReason.Damaged, [new AdjustmentLineInput(heel, 1)], "Torn"), Ct);
        await stock.SubmitAsync(new AdjustmentRequest(till.Shop.Warehouse, AdjustmentReason.Lost, [new AdjustmentLineInput(heel, 1)]), Ct);
        Assert.Equal(16, await OnHandAsync(till, "1056-BLK-36")); // 20 − 1 − 2 − 1, two came back, one damaged, one lost

        // 17: the supplier is paid in part.
        var bank = (await suppliers.GetPaymentMethodsAsync(Ct)).Single(m => m.Name == SystemPaymentMethods.BankTransfer).Id;
        await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 15_000m, Today, bank, "TT-1", Guid.CreateVersion7()), Ct);
        Assert.Equal(-10_000m, await AccountAsync(host, SystemAccounts.Suppliers));

        // 18, 19: sold on credit, then paid in part.
        var customer = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0333-4445556", 20_000m), Ct);
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            CustomerId = customer.Id,
            Payments = [Pay(till, SystemPaymentMethods.CustomerCredit, Retail)],
        }, Ct);
        await host.Get<CustomerAccountService>().ReceivePaymentAsync(new CustomerPaymentRequest(Guid.CreateVersion7(), customer.Id, till.Method(Cash), 2_000m, Today, null), Ct);
        Assert.Equal(2_500m, await AccountAsync(host, SystemAccounts.Customers));

        // 20-23: an expense, and the three profits.
        await SpendAsync(host, "Electricity", 1_000m, paidBy: Cash);
        var profit = await ProfitAsync(host);
        Assert.Equal(profit.NetRevenue - profit.CostOfGoodsSold, profit.GrossProfit);
        Assert.Equal((profit.GrossProfit - 1_000m - 2_500m, profit.OperatingProfit), (profit.OperatingProfit, profit.NetProfit)); // expense and the lost pair

        // 24: the drawer agrees with the cash account (which has no opening money in it); counted exactly, closed without a manager's note.
        var shifts = host.Get<ShiftService>();
        var shift = (await shifts.GetDeskAsync(Ct)).Shift!.Shift;
        Assert.Equal(await AccountAsync(host, SystemAccounts.CashInShop) + OpeningCash, shift.Totals!.Expected);
        var closed = await shifts.CloseShiftAsync(new CloseShiftRequest(shift.Id, CashCountInput.Total(shift.Totals.Expected)), Ct);
        Assert.Equal((ShiftStatus.Closed, (decimal?)0m), (closed.Shift.Status, closed.Shift.Difference));

        // 25-27: the reports, saved to Excel. (PDF needs the desktop's drawing and is checked there.)
        var reports = host.Get<ReportCenterService>();
        var branding = new ReportBranding(ReportBranding.DefaultShopName, ReportBranding.DefaultShopAddress, ReportBranding.DeveloperLines);
        foreach (var id in new[] { ReportId.AvailableStock, ReportId.ProfitAndLoss })
        {
            var report = await reports.RunAsync(new ReportRequest(id, Today, Today), Ct);
            Assert.NotEmpty(report.Table.Rows);
            using var file = new MemoryStream();
            await reports.ExportAsync(report, report.Table, ReportFileFormat.Excel, file, branding, Ct);
            Assert.True(file.Length > 1_000);
        }

        await AssertBooksAsync(host);

        // 28, 29: an employee's account with the cashier's permissions, then switched off.
        var cashier = await host.CreateAndSignInAsync("sana", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Cashier));
        Assert.True(host.Session.CurrentUser!.HasPermission(Permissions.SalesCreate));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => ProfitAsync(host));
        await SignInAsOwnerAsync(host);
        await host.Get<UserManagementService>().SetActiveAsync(cashier.UserId, false, Ct);
        Assert.Equal(LoginStatus.Inactive, (await host.Get<AuthenticationService>().LoginAsync("sana", "Staff12345", Ct)).Status);

        // 30: a backup, one more change, and the backup restored.
        var backup = await host.Get<BackupService>().CreateBackupAsync(host.BackupFolder, Ct);
        await suppliers.CreateAsync(new SupplierInput("Entered after the backup"), Ct);
        await host.Get<Application.Backups.RestoreService>().RestoreAsync(
            new Application.Backups.RestoreRequest(backup, null, TestHost.AdminPassword, Application.Backups.RestoreService.ConfirmationWord), Ct);
        await using (var db = host.CreateDbContext())
        {
            Assert.Equal(["Stylo Traders"], await db.Suppliers.Select(s => s.Name).ToListAsync(Ct));
        }

        Assert.Equal(profit, await ProfitAsync(host));
        await AssertBooksAsync(host);
    }

    [Fact]
    public async Task A_payment_a_refund_and_an_expense_sent_twice_at_once_are_recorded_once()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var customer = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0333-4445556", 20_000m), Ct);
        var sale = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with
        {
            CustomerId = customer.Id,
            Payments = [Pay(till, Cash, Retail), Pay(till, SystemPaymentMethods.CustomerCredit, Retail)],
        }, Ct);
        var returns = host.Get<ReturnService>();
        var payment = new CustomerPaymentRequest(Guid.CreateVersion7(), customer.Id, till.Method(Cash), 1_000m, Today, null);
        var refund = new ReturnRequest(Guid.CreateVersion7(), sale.SaleId,
            [new Application.Sales.ReturnLineInput((await returns.GetSaleAsync(sale.SaleId, Ct)).Lines[0].SaleLineId, 1, ReturnCondition.Resellable, "Size")],
            till.Method(Cash), null, null, null);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => host.Get<CustomerAccountService>().ReceivePaymentAsync(payment, Ct)));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => returns.ReturnAsync(refund, Ct)));

        await using var db = host.CreateDbContext();
        Assert.Equal((1, 1), (await db.CustomerPayments.CountAsync(Ct), await db.SaleReturns.CountAsync(Ct)));
        Assert.Equal(9, await OnHandAsync(till, "1056-BLK-36"));
        await AssertBooksAsync(host);
    }

    [Fact]
    public async Task A_sale_cut_off_before_its_last_step_leaves_nothing_behind()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bill = Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, Cash, Retail)] };

        // The accounts are written last; the disk "fails" exactly there.
        await using (var db = host.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER test_failure BEFORE INSERT ON JournalEntryLines BEGIN SELECT RAISE(ABORT, 'disk I/O error'); END;", Ct);
        }

        await Assert.ThrowsAnyAsync<Exception>(() => till.Sales.CompleteAsync(bill, Ct));
        await using (var db = host.CreateDbContext())
        {
            Assert.Equal((0, 0, 0), (await db.Sales.CountAsync(Ct), await db.SalePayments.CountAsync(Ct), await db.JournalEntries.CountAsync(j => j.SourceDocumentType == DocumentType.Sale, Ct)));
            Assert.Equal(10, await OnHandAsync(till, "1056-BLK-36"));
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER test_failure;", Ct);
        }

        // Pressing Complete again records it once, with the first invoice number.
        Assert.Equal("DH-000001", (await till.Sales.CompleteAsync(bill, Ct)).Number);
        await AssertBooksAsync(host);
        SqliteConnection.ClearAllPools();
    }
}
