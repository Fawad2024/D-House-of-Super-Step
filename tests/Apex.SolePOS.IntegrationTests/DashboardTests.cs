using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.AccountingTests;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The dashboard: its figures equal the accounts and the stock page, for every period and branch; the rankings and the
/// article advice; the alerts; and what a cashier, a manager and a stock keeper may and may not see.
/// </summary>
public sealed class DashboardTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time: a Sunday
    private const string Cash = SystemPaymentMethods.Cash;

    private static DashboardService Dashboard(TestHost host) => host.Get<DashboardService>();

    private static Task<DashboardAnalysis> AnalysisAsync(TestHost host, DateOnly from, DateOnly to, Guid? branch = null) =>
        host.Get<DashboardAnalysisService>().GetAsync(new DashboardFilter(from, to, branch));

    private static Task<SaleResult> SellAsync(Till till, string sku, int quantity, decimal discount = 0) =>
        till.Sales.CompleteAsync(Bill(Line(till, sku, quantity)) with { BillDiscount = discount, Payments = [Pay(till, Cash, (quantity * Retail) - discount)] });

    private static async Task ReturnAsync(Till till, Guid saleId, int quantity)
    {
        var returns = till.Host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(saleId)).Lines[0].SaleLineId;
        await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), saleId, [new Application.Sales.ReturnLineInput(line, quantity, ReturnCondition.Resellable, "Too small")], till.Method(Cash), null, null, null));
    }

    private static async Task SignInAsAsync(TestHost host, string role, string username) =>
        await host.CreateAndSignInAsync(username, await ProductCatalogTests.RoleIdAsync(host, role));

    private static async Task<Guid> SecondBranchAsync(TestHost host)
    {
        await using var db = host.CreateDbContext();
        var branch = new Branch((await db.Organizations.SingleAsync()).Id, "JIN",
            new Domain.Settings.BusinessDetails("D House of Super Steps", "Jinnah Road", "Jinnah Road, Quetta", InvoicePrefix: "JR-"), isDefault: false);
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch.Id;
    }

    [Fact]
    public async Task The_cards_and_charts_equal_the_accounts_for_every_period()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var (_, boot) = await ArticleAsync(till, "3001", cost: 2_500m, retail: 4_000m, stock: 5);
        var first = await SellAsync(till, "1056-BLK-36", 3, discount: 500m);
        await SpendAsync(host, "Electricity", 1_200m);
        host.Clock.Advance(TimeSpan.FromDays(1)); // Monday the 14th
        await SellAsync(till, "1056-BLK-37", 1);
        await till.Sales.CompleteAsync(Bill(new SaleLineInput(boot, 2, 4_000m, 0m)) with { Payments = [Pay(till, Cash, 10_000m)] }); // 2,000 change
        await ReturnAsync(till, first.SaleId, 1);
        await SpendAsync(host, "Tea and Refreshments", 300m);

        var monday = Today.AddDays(1);
        var reports = host.Get<FinancialReportService>();
        foreach (var (from, to) in new[] { (Today, Today), (monday, monday), (new DateOnly(2026, 12, 1), monday), (new DateOnly(2026, 1, 1), monday) })
        {
            var books = await reports.GetProfitAsync(from, to);
            var a = await AnalysisAsync(host, from, to);
            Assert.Equal((books.NetRevenue, books.GrossProfit, books.OperatingExpenses, books.NetProfit), (a.Sales, a.GrossProfit, a.Expenses, a.NetProfit));
            Assert.Equal(books.OperatingExpenses, a.ExpenseBreakdown.Sum(e => e.Amount));
            foreach (var ranking in new[] { a.Categories, a.Brands })
            {
                Assert.Equal(books.NetRevenue, ranking.Sum(r => r.Amount));
            }

            Assert.Equal(books.GrossProfit, a.Articles.Sum(r => r.GrossProfit));
            Assert.Equal(books.NetRevenue, a.Articles.Sum(r => r.Sales));
        }

        var month = await AnalysisAsync(host, new DateOnly(2026, 12, 1), monday);
        Assert.Equal((14, 8, 6), (month.Trend!.Days.Count, month.Trend.Weeks.Count, month.Trend.Months.Count));
        foreach (var points in new[] { month.Trend.Days, month.Trend.Weeks, month.Trend.Months })
        {
            Assert.Equal((month.Sales, month.GrossProfit, month.Expenses, month.NetProfit),
                (points.Sum(p => p.Sales), points.Sum(p => p.GrossProfit), points.Sum(p => p.Expenses), points.Sum(p => p.NetProfit)));
        }

        Assert.Equal((13_000m, 1_200m), (month.Trend.Days[^2].Sales, month.Trend.Days[^2].Expenses));
        Assert.Equal(13_000m, month.Trend.Weeks[^2].Sales); // Sunday ends its week

        Assert.Equal(5, month.Pieces);
        Assert.Equal(["1056", "3001"], month.BestArticles.Select(b => b.Name));
        Assert.Equal((3, 2), (month.BestArticles[0].Count, month.BestArticles[1].Count));
        Assert.Equal(("36", 2), (month.Sizes.Single(s => s.Name == "36").Name, month.Sizes.Single(s => s.Name == "36").Count));
        Assert.Equal(("Black", 3), (month.Colours[0].Name, month.Colours[0].Count));
        Assert.Equal(("Cash", (int?)3, 13_000m + 4_500m + 8_000m), (month.Payments.Single().Name, month.Payments.Single().Count, month.Payments.Single().Amount));
        Assert.Equal(("1056", "On 2 bills"), (month.MostFrequent!.ArticleNumber, month.MostFrequent.Text));
        Assert.Equal("1056", month.HighestProfit!.ArticleNumber);

        var cards = await Dashboard(host).GetOwnerFiguresAsync();
        var day = await reports.GetProfitAsync(monday, monday);
        Assert.Equal((day.NetRevenue, day.GrossProfit, day.OperatingExpenses, day.OperatingProfit), (cards.SalesToday, cards.GrossProfitToday, cards.ExpensesToday, cards.OperatingProfitToday));
        Assert.Equal((month.Sales, month.GrossProfit, month.NetProfit), (cards.SalesThisMonth, cards.GrossProfitThisMonth, cards.NetProfitThisMonth));
        Assert.Equal((2, 20 - 5), (cards.PairsSoldToday, cards.AvailablePairs)); // three sold, one back
    }

    [Fact]
    public async Task Article_advice_names_the_demanded_and_missing_sizes_and_orders_as_the_stock_page_does()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await ArticleAsync(till, "9001", cost: 1_000m, retail: 2_000m, stock: 8); // never sells
        host.Clock.Advance(TimeSpan.FromDays(50));
        await OpenShiftIfNeededAsync(host);
        await SellAsync(till, "1056-BLK-37", 5); // finished
        await SellAsync(till, "1056-BLK-36", 3);
        var day = Today.AddDays(50);

        var a = await AnalysisAsync(host, day, day);
        var heel = a.Articles[0];
        Assert.Equal(("1056", (int?)8, (int?)7, "37 (5)", "Black 37"), (heel.ArticleNumber, heel.Sold, heel.Available, heel.DemandedSize, heel.MissingSizes));
        var alerts = await host.Get<StockAlertService>().GetAlertsAsync();
        var order = alerts.Items.Where(i => i.Kind == StockAlertKind.Reorder && i.ArticleNumber == "1056").Sum(i => i.Suggested ?? 0);
        Assert.Equal(order, heel.ReorderPieces);
        Assert.Contains("5 × Black 37", heel.Reorder, StringComparison.Ordinal);
        Assert.Equal(("9001", "8 pairs not sold for 45 days or more"), (a.SlowMoving!.ArticleNumber, a.SlowMoving.Text));

        var cards = await Dashboard(host).GetOwnerFiguresAsync();
        Assert.Equal(alerts.Count(StockAlertKind.OutOfStock), cards.OutOfStockVariants);
        Assert.Equal(alerts.Items.Where(i => i.Kind == StockAlertKind.LowStock).Select(i => i.ProductId).Distinct().Count(), cards.LowStockArticles);
        var stock = await Dashboard(host).GetAlertsAsync();
        Assert.Contains("1 size is finished", stock.Single(s => s.Kind == DashboardAlertKind.OutOfStock).Detail, StringComparison.Ordinal);
        Assert.Contains("1 article has not sold", stock.Single(s => s.Kind == DashboardAlertKind.SlowMoving).Detail, StringComparison.Ordinal);

        await SellAsync(till, "1056-BLK-36", 6); // one left
        Assert.Equal(1, (await Dashboard(host).GetOwnerFiguresAsync()).LowStockArticles);
        Assert.Contains("1 size of 1 article is nearly finished", (await Dashboard(host).GetAlertsAsync()).Single(s => s.Kind == DashboardAlertKind.LowStock).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Todays_sales_by_time_equal_the_sales_figure_and_name_the_newest_bills()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        int Hour() => host.Get<DisplayTimeZone>().ToLocal(host.Clock.GetUtcNow().UtcDateTime).Hour;
        var empty = await Dashboard(host).GetSalesByTimeAsync();
        Assert.Equal((Today, 0m, 0), (empty.Date, empty.Sales, empty.Bills));
        Assert.True(empty.Hours.Count >= SalesByTime.MinimumHours);

        var early = Hour();
        var first = await SellAsync(till, "1056-BLK-36", 2, discount: 500m);
        await SellAsync(till, "1056-BLK-37", 1);
        host.Clock.Advance(TimeSpan.FromHours(1));
        await SellAsync(till, "1056-BLK-37", 2);
        host.Clock.Advance(TimeSpan.FromHours(1));
        await ReturnAsync(till, first.SaleId, 1);
        var day = await Dashboard(host).GetSalesByTimeAsync();

        Assert.Equal((3, 1, early + 2), (day.Bills, day.Returns, Hour()));
        Assert.Equal(((3 * Retail) - 500m, 2), (day.Hours.Single(h => h.Hour == early).Sales, day.Hours.Single(h => h.Hour == early).Bills));
        Assert.Equal((2 * Retail, 1), (day.Hours.Single(h => h.Hour == early + 1).Sales, day.Hours.Single(h => h.Hour == early + 1).Bills));
        Assert.True(day.Hours.Single(h => h.Hour == early + 2).Sales < 0); // only something brought back
        Assert.Equal((await Dashboard(host).GetOwnerFiguresAsync()).SalesToday, day.Sales);
        Assert.Equal([2 * Retail, Retail, (2 * Retail) - 500m], day.Latest.Select(s => s.Total));
        Assert.Equal([2, 1, 2], day.Latest.Select(s => s.Pieces));

        var other = await SecondBranchAsync(host);
        Assert.Equal(0, (await Dashboard(host).GetSalesByTimeAsync(other)).Bills);
        host.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, (await Dashboard(host).GetSalesByTimeAsync()).Bills); // a new day begins empty

        await SignInAsAsync(host, SystemRoles.Cashier, "till2");
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Dashboard(host).GetSalesByTimeAsync());
    }

    private static async Task OpenShiftIfNeededAsync(TestHost host)
    {
        if ((await host.Get<ShiftService>().GetDeskAsync()).Shift is null)
        {
            await OpenShiftAsync(host);
        }
    }

    [Fact]
    public async Task Alerts_tell_about_money_owed_cash_differences_and_backups_and_go_away_when_dealt_with()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        async Task<DashboardAlert?> AlertAsync(DashboardAlertKind kind) => (await Dashboard(host).GetAlertsAsync()).SingleOrDefault(a => a.Kind == kind);

        // Backups: none yet, then a failed one, then a good one.
        Assert.True((await AlertAsync(DashboardAlertKind.BackupMissing))!.IsUrgent);
        var blocked = Path.Combine(host.Directory, "not-a-folder");
        await File.WriteAllTextAsync(blocked, "x");
        await Assert.ThrowsAnyAsync<Exception>(() => host.Get<BackupService>().CreateBackupAsync(blocked));
        Assert.True((await AlertAsync(DashboardAlertKind.BackupFailed))!.IsUrgent);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await host.Get<BackupService>().CreateBackupAsync(host.BackupFolder);
        Assert.Null(await AlertAsync(DashboardAlertKind.BackupFailed));
        Assert.Null(await AlertAsync(DashboardAlertKind.BackupMissing));

        // A supplier's bill: quiet, then due soon, then late, then paid.
        var suppliers = host.Get<SupplierService>();
        var supplier = await suppliers.CreateAsync(new SupplierInput("Stylo Traders"));
        await host.Get<PurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, till.Shop.Warehouse, Today, "INV-1",
            [new PurchaseLineInput(till.Variant("1056-BLK-38"), 4, 2_500m, null)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()) { DueDate = Today.AddDays(20) });
        Assert.Null(await AlertAsync(DashboardAlertKind.SupplierPaymentDue));

        // A customer who already owed money before the shop began.
        var customer = (await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0333-4445556", 50_000m))).Id;
        await host.Get<CustomerAccountService>().SetOpeningBalanceAsync(customer, 7_000m, Today, Guid.CreateVersion7());
        Assert.Null(await AlertAsync(DashboardAlertKind.CustomerOverdue));

        // Rs 250 missing from the drawer at closing.
        var shift = (await host.Get<ShiftService>().GetDeskAsync()).Shift!.Shift.Id;
        await host.Get<ShiftService>().CloseShiftAsync(new CloseShiftRequest(shift, CashCountInput.Total(OpeningCash - 250m), "Small change"));
        var difference = (await AlertAsync(DashboardAlertKind.CashDifference))!;
        Assert.Contains("250 missing in 1 shift", difference.Detail, StringComparison.Ordinal);

        host.Clock.Advance(TimeSpan.FromDays(14));
        var due = (await AlertAsync(DashboardAlertKind.SupplierPaymentDue))!;
        Assert.False(due.IsUrgent);
        Assert.Contains("10,000", due.Detail, StringComparison.Ordinal);
        Assert.Contains("Stylo Traders", due.Detail, StringComparison.Ordinal);
        Assert.Null(await AlertAsync(DashboardAlertKind.CashDifference)); // older than a week
        Assert.False((await AlertAsync(DashboardAlertKind.BackupMissing))!.IsUrgent);

        host.Clock.Advance(TimeSpan.FromDays(20));
        Assert.True((await AlertAsync(DashboardAlertKind.SupplierPaymentDue))!.IsUrgent);
        Assert.Contains("7,000", (await AlertAsync(DashboardAlertKind.CustomerOverdue))!.Detail, StringComparison.Ordinal);

        var bank = (await suppliers.GetPaymentMethodsAsync()).Single(m => m.Name == SystemPaymentMethods.BankTransfer).Id;
        await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 10_000m, Today.AddDays(34), bank, "TT-9", Guid.CreateVersion7()));
        Assert.Null(await AlertAsync(DashboardAlertKind.SupplierPaymentDue));
    }

    [Fact]
    public async Task A_cashier_sees_only_their_own_sales_and_never_cost_profit_or_balances()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await SellAsync(till, "1056-BLK-36", 2);
        await SignInAsCashierAsync(host);

        var cards = await Dashboard(host).GetOwnerFiguresAsync();
        Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null, (decimal?)null, (decimal?)null, (decimal?)null, (int?)null),
            (cards.SalesToday, cards.GrossProfitToday, cards.ExpensesToday, cards.OperatingProfitToday, cards.NetProfitThisMonth, cards.InventoryValue, cards.PairsSoldToday));
        Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null, (decimal?)null), (cards.CashInHand, cards.BankBalance, cards.SupplierPayable, cards.CustomerReceivable));
        var a = await AnalysisAsync(host, Today, Today);
        Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null, (decimal?)null, (int?)null), (a.Sales, a.GrossProfit, a.Expenses, a.NetProfit, a.Pieces));
        Assert.Null(a.Trend);
        Assert.Null(a.HighestProfit);
        Assert.Null(a.MostFrequent);
        Assert.Empty(a.BestArticles.Concat(a.Payments).Concat(a.Employees).Concat(a.ExpenseBreakdown).Concat(a.Sizes));
        Assert.All(a.Articles, r => Assert.Equal(((int?)null, (decimal?)null, (decimal?)null), (r.Sold, r.Sales, r.GrossProfit)));
        Assert.All(await Dashboard(host).GetAlertsAsync(), alert => Assert.Contains(alert.Kind, new[] { DashboardAlertKind.LowStock, DashboardAlertKind.OutOfStock, DashboardAlertKind.SlowMoving }));
        Assert.DoesNotContain(typeof(CashierFigures).GetProperties(), p => p.Name.Contains("Cost", StringComparison.Ordinal) || p.Name.Contains("Profit", StringComparison.Ordinal));

        Assert.Equal(new CashierFigures(0, 0, 0m, 0, 0m, false), await Dashboard(host).GetCashierFiguresAsync()); // the owner's sale is not theirs
        await SignInAsOwnerAsync(host);
        Assert.Equal(new CashierFigures(1, 2, 9_000m, 0, 0m, true), await Dashboard(host).GetCashierFiguresAsync());

        // Someone who does not sell has no till figures at all.
        await SignInAsAsync(host, SystemRoles.InventoryManager, "stock");
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Dashboard(host).GetCashierFiguresAsync());
        var keeper = await Dashboard(host).GetOwnerFiguresAsync();
        Assert.Equal((13, (decimal?)null, (decimal?)null), (keeper.AvailablePairs, keeper.SalesToday, keeper.InventoryValue));
    }

    [Fact]
    public async Task A_manager_sees_sales_but_no_profit_and_the_expense_list_hides_salaries_from_those_who_may_not_see_them()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await SellAsync(till, "1056-BLK-36", 1);
        await SpendAsync(host, "Employee Salaries", 20_000m);
        Assert.Contains((await AnalysisAsync(host, Today, Today)).ExpenseBreakdown, e => e.Name.Contains("alar", StringComparison.Ordinal));

        await SignInAsAsync(host, SystemRoles.Manager, "manager");
        var a = await AnalysisAsync(host, Today, Today);
        Assert.Equal((4_500m, (decimal?)null, (decimal?)null, (decimal?)null), (a.Sales, a.GrossProfit, a.Expenses, a.NetProfit));
        Assert.Empty(a.ExpenseBreakdown);
        Assert.Null(a.HighestProfit);
        Assert.All(a.Trend!.Days, p => Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null), (p.GrossProfit, p.Expenses, p.NetProfit)));
        Assert.All(a.Articles, r => Assert.Null(r.GrossProfit));

        await SignInAsOwnerAsync(host);
        await SignInAsAsync(host, SystemRoles.Auditor, "auditor");
        Assert.Equal(("Private expenses (salaries and similar)", 20_000m), (await AnalysisAsync(host, Today, Today)).ExpenseBreakdown.Select(e => (e.Name, e.Amount)).Single());
    }

    [Fact]
    public async Task The_branch_filter_separates_the_branches_and_refuses_a_branch_the_person_does_not_work_in()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await SellAsync(till, "1056-BLK-36", 2);
        var main = (await Dashboard(host).GetBranchesAsync()).Single().Id;
        var other = await SecondBranchAsync(host);
        Assert.Equal(2, (await Dashboard(host).GetBranchesAsync()).Count);

        var (all, here, there) = (await Dashboard(host).GetOwnerFiguresAsync(), await Dashboard(host).GetOwnerFiguresAsync(main), await Dashboard(host).GetOwnerFiguresAsync(other));
        Assert.Equal(all, here);
        Assert.Equal((9_000m, 2, 13), (here.SalesToday, here.PairsSoldToday, here.AvailablePairs));
        Assert.Equal((0m, 0, 0, 0m, 0m), (there.SalesToday, there.PairsSoldToday, there.AvailablePairs, there.CashInHand, there.InventoryValue));
        Assert.Equal(9_000m, (await AnalysisAsync(host, Today, Today, main)).Sales);
        var empty = await AnalysisAsync(host, Today, Today, other);
        Assert.Equal((0m, 0), (empty.Sales, empty.Articles.Count));
        Assert.Empty(empty.BestArticles);

        var role = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Manager);
        var manager = await host.CreateAndSignInAsync("manager", role);
        await SignInAsOwnerAsync(host);
        await host.Get<UserManagementService>().SetBranchesAsync(manager.UserId, [new BranchAssignment(other, null)], other);
        await host.SignInAsync("manager", "Staff12345");
        Assert.Equal(other, (await Dashboard(host).GetBranchesAsync()).Single().Id);
        Assert.Equal(0m, (await Dashboard(host).GetOwnerFiguresAsync()).SalesToday); // "all" means theirs
        Assert.Equal(0m, (await AnalysisAsync(host, Today, Today)).Sales);
        await Assert.ThrowsAsync<AppValidationException>(() => Dashboard(host).GetOwnerFiguresAsync(main));
        await Assert.ThrowsAsync<AppValidationException>(() => Dashboard(host).GetAlertsAsync(main));
        await Assert.ThrowsAsync<AppValidationException>(() => AnalysisAsync(host, Today, Today, main));
    }

    [Fact]
    public async Task An_empty_shop_has_zeros_and_empty_charts_and_a_wrong_period_is_refused()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cards = await Dashboard(host).GetOwnerFiguresAsync();
        Assert.Equal((0m, 0m, 0, 0, 0), (cards.SalesToday, cards.NetProfitThisMonth, cards.PairsSoldToday, cards.AvailablePairs, cards.OutOfStockVariants));
        var a = await AnalysisAsync(host, Today, Today);
        Assert.Equal((0m, 0m), (a.Sales, a.NetProfit));
        Assert.Equal(14, a.Trend!.Days.Count);
        Assert.Empty(a.Articles);
        Assert.Null(a.MostFrequent ?? a.HighestProfit ?? a.SlowMoving);
        await Assert.ThrowsAsync<AppValidationException>(() => AnalysisAsync(host, Today, Today.AddDays(-1)));
        await Assert.ThrowsAsync<AppValidationException>(() => AnalysisAsync(host, Today.AddDays(-400), Today));
    }
}
