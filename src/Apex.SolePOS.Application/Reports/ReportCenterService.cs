using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Reports;

/// <summary>The operations of <see cref="ReportCenterService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IReportCenterService
{
    IReadOnlyList<ReportDefinition> GetCatalog();
    bool CanExport { get; }
    Task<ReportChoices> GetChoicesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportOption>> GetPartiesAsync(ReportId id, CancellationToken cancellationToken = default);
    Task<ReportResult> RunAsync(ReportRequest request, CancellationToken cancellationToken = default);
    Task ExportAsync(ReportResult report, ReportTable shown, ReportFileFormat format, Stream destination, ReportBranding branding,
            CancellationToken cancellationToken = default);
    Task AuthorizeFileAsync(ReportResult report, ReportFileFormat format, int rows, CancellationToken cancellationToken = default);
    Task RecordPrintAsync(ReportResult report, int rows, CancellationToken cancellationToken = default);
}

/// <summary>
/// The Reports page: one catalog of every report. Reports that existed on other pages are read from their own
/// services (so the figures are the same everywhere); the others are built here. Every report checks the permissions
/// of its catalog entry; saving a report to a file also needs "Export business data" and is written in the activity log.
/// </summary>
public sealed class ReportCenterService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    IReportExporter exporter,
    StockReportService stockReports,
    StockAlertService stockAlerts,
    StockService stock,
    PurchaseService purchases,
    SupplierService suppliers,
    CustomerReportService customerReports,
    CustomerAccountService customerAccounts,
    CustomerService customers,
    ExpenseReportService expenseReports,
    FinancialReportService financialReports,
    ILogger<ReportCenterService> logger) : IReportCenterService
{
    /// <summary>The longest period of most reports.</summary>
    public const int MaxDays = 366;

    /// <summary>The longest period of the weekly, monthly and annual sales.</summary>
    public const int MaxLongDays = 3_660;

    /// <summary>The most rows a list report reads; a note says when there were more.</summary>
    public const int MaxRows = 20_000;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    /// <summary>The reports this person may open.</summary>
    public IReadOnlyList<ReportDefinition> GetCatalog()
    {
        userContext.DemandAuthenticated();
        return ReportCatalog.For(userContext.HasPermission);
    }

    public bool CanExport => userContext.HasPermission(Permissions.DataExport);

    /// <summary>The branches, categories and stock locations to filter by.</summary>
    public async Task<ReportChoices> GetChoicesAsync(CancellationToken cancellationToken = default)
    {
        var user = userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        var scope = await DashboardScope.FindAsync(db, user.UserId, null, cancellationToken);
        var branches = scope?.Branches.Select(b => new ReportOption(b.Id, b.Name)).ToList() ?? [];
        var categories = await db.Categories.AsNoTracking().OrderBy(c => c.Name).Select(c => new ReportOption(c.Id, c.Name)).ToListAsync(cancellationToken);
        var locations = userContext.HasPermission(Permissions.InventoryViewStock)
            ? (await stock.GetWarehousesAsync(cancellationToken)).Select(w => new ReportOption(w.Id, w.Name)).ToList()
            : [];
        return new ReportChoices(branches, categories, locations);
    }

    /// <summary>The customers or accounts a report about one of them can show.</summary>
    public async Task<IReadOnlyList<ReportOption>> GetPartiesAsync(ReportId id, CancellationToken cancellationToken = default)
    {
        var definition = Demand(id);
        if (definition.Has(ReportFilters.Customer))
        {
            return [.. (await customers.GetListAsync(cancellationToken: cancellationToken)).Select(c => new ReportOption(c.Id, $"{c.Name} · {c.Phone ?? c.Code}"))];
        }

        return definition.Has(ReportFilters.Account)
            ? [.. (await financialReports.GetLedgerAccountsAsync(cancellationToken)).Select(a => new ReportOption(a.Id, $"{a.Code} {a.Name}"))]
            : [];
    }

    public async Task<ReportResult> RunAsync(ReportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var definition = Demand(request.Id);
        var (from, to) = Dates(definition, request.From, request.To);
        if ((definition.Has(ReportFilters.Customer) && !definition.Has(ReportFilters.ChoiceOptional) || definition.Has(ReportFilters.Account)) && request.ChoiceId is null)
        {
            throw new AppValidationException(definition.Has(ReportFilters.Account) ? "Choose the account." : "Choose the customer.");
        }

        var user = userContext.CurrentUser!;
        var filter = new ItemFilter(definition.Has(ReportFilters.Article) ? Clean(request.Article) : null,
            definition.Has(ReportFilters.Category) ? request.CategoryId : null);
        var (table, filters) = await BuildAsync(definition, request with { From = from, To = to }, filter, cancellationToken);
        var now = Now;
        return new ReportResult(definition, table, PeriodText(definition, from, to), filters, string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName,
            now, displayTimeZone.Format(now, "dd-MMM-yyyy hh:mm tt"));
    }

    /// <summary>
    /// Checks that this person may save the report, and writes it in the activity log. <paramref name="shown"/> is the
    /// table as the screen shows it (searched, sorted, grouped): exactly that is saved, so a file has the screen's totals.
    /// </summary>
    public async Task ExportAsync(ReportResult report, ReportTable shown, ReportFileFormat format, Stream destination, ReportBranding branding,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(branding);
        await AuthorizeFileAsync(report, format, shown.Rows.Count, cancellationToken);
        switch (format)
        {
            case ReportFileFormat.Excel:
                exporter.Write(shown, destination, branding.Heading(report), branding.Footer);
                break;
            case ReportFileFormat.Csv:
                ReportShaping.WriteCsv(shown, branding.Heading(report), destination, branding.Footer);
                break;
            default:
                throw new AppValidationException("A PDF is made by the screen; ask for it with AuthorizeFileAsync.");
        }
    }

    /// <summary>Checks that this person may save the report to a file (or print it) and writes it in the activity log.</summary>
    public async Task AuthorizeFileAsync(ReportResult report, ReportFileFormat format, int rows, CancellationToken cancellationToken = default) =>
        await RecordAsync(report, AuditActions.ReportExported, $"{report.Table.Title} · {report.PeriodText} · {format} · {rows} rows", Permissions.DataExport,
            cancellationToken);

    /// <summary>Checks that this person may still see the report and writes the printing in the activity log.</summary>
    public async Task RecordPrintAsync(ReportResult report, int rows, CancellationToken cancellationToken = default) =>
        await RecordAsync(report, AuditActions.ReportPrinted, $"{report.Table.Title} · {report.PeriodText} · {rows} rows", null, cancellationToken);

    private async Task RecordAsync(ReportResult report, string action, string details, string? permission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        Demand(report.Definition.Id);
        var user = permission is null ? userContext.DemandAuthenticated() : userContext.Demand(permission);
        await using var db = dbFactory.CreateDbContext();
        AuditTrail.Record(db, Now, user, action, "Report", report.Definition.Id.ToString(), details);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("{User}: {Action} {Report} ({Rows})", user.Username, action, report.Table.Title, details);
    }

    // ------------------------------------------------------------------ dates

    private ReportDefinition Demand(ReportId id)
    {
        var definition = ReportCatalog.Get(id);
        foreach (var permission in definition.Needs)
        {
            userContext.Demand(permission);
        }

        return definition;
    }

    /// <summary>The first and last day of the report.</summary>
    internal (DateOnly From, DateOnly To) Dates(ReportDefinition definition, DateOnly from, DateOnly to)
    {
        switch (definition.Period)
        {
            case ReportPeriod.Now:
                return (Today, Today);
            case ReportPeriod.AsOf:
                return (to, to);
            case ReportPeriod.Month:
                var month = new DateOnly(from.Year, from.Month, 1);
                return (month, month.AddMonths(1).AddDays(-1));
            case ReportPeriod.Year:
                return (new DateOnly(from.Year, 1, 1), new DateOnly(from.Year, 12, 31));
            case ReportPeriod.FinancialYear:
                return (from, from);
        }

        if (to < from)
        {
            throw new AppValidationException("The last day must be on or after the first day.");
        }

        var longest = definition.Id is ReportId.WeeklySales or ReportId.MonthlySales or ReportId.AnnualSales ? MaxLongDays : MaxDays;
        if (to.DayNumber - from.DayNumber >= longest)
        {
            throw new AppValidationException(longest == MaxDays ? "Choose at most one year." : "Choose at most ten years.");
        }

        return (from, to);
    }

    private static string PeriodText(ReportDefinition definition, DateOnly from, DateOnly to) => definition.Period switch
    {
        ReportPeriod.Now => "As at " + from.ToString("dd-MMM-yyyy", Invariant),
        ReportPeriod.AsOf => "As at the end of " + to.ToString("dd-MMM-yyyy", Invariant),
        ReportPeriod.Month => from.ToString("MMMM yyyy", Invariant),
        ReportPeriod.Year => from.Year.ToString(Invariant),
        ReportPeriod.FinancialYear => "The financial year that includes " + from.ToString("dd-MMM-yyyy", Invariant),
        _ when from == to => from.ToString("dd-MMM-yyyy", Invariant),
        _ => $"{from.ToString("dd-MMM-yyyy", Invariant)} to {to.ToString("dd-MMM-yyyy", Invariant)}",
    };

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // ------------------------------------------------------------------ building

    private async Task<(ReportTable Table, string? Filters)> BuildAsync(ReportDefinition definition, ReportRequest request, ItemFilter items,
        CancellationToken cancellationToken)
    {
        var (from, to) = (request.From, request.To);
        var filters = new List<string>();
        await using var db = dbFactory.CreateDbContext();
        DashboardScope? scope = null;
        if (definition.Has(ReportFilters.Branch))
        {
            scope = await DashboardScope.FindAsync(db, userContext.CurrentUser!.UserId, request.BranchId, cancellationToken)
                ?? throw new AppValidationException("Finish the first-time setup first.");
            filters.Add(request.BranchId is { } branch ? "Branch: " + scope.Branches.First(b => b.Id == branch).Name : "All branches");
        }

        if (items.Article is { } article)
        {
            filters.Add("Article " + article);
        }

        if (items.CategoryId is { } category)
        {
            filters.Add("Category: " + (await db.Categories.IgnoreQueryFilters().Where(c => c.Id == category).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken) ?? "?"));
        }

        if (definition.Has(ReportFilters.Location) && request.LocationId is { } location)
        {
            filters.Add("Location: " + (await db.Warehouses.IgnoreQueryFilters().Where(w => w.Id == location).Select(w => w.Name).FirstOrDefaultAsync(cancellationToken) ?? "?"));
        }

        if (request.ChoiceId is { } choice && definition.Has(ReportFilters.Customer))
        {
            filters.Add("Customer: " + (await db.Customers.IgnoreQueryFilters().Where(c => c.Id == choice).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken) ?? "?"));
        }

        var canSeeCost = userContext.HasPermission(Permissions.DashboardPurchaseCosts);
        var table = definition.Id switch
        {
            ReportId.DailySales => await SalesReports.PeriodsAsync(db, scope!, from, to, SalesStep.Day, cancellationToken),
            ReportId.WeeklySales => await SalesReports.PeriodsAsync(db, scope!, from, to, SalesStep.Week, cancellationToken),
            ReportId.MonthlySales => await SalesReports.PeriodsAsync(db, scope!, from, to, SalesStep.Month, cancellationToken),
            ReportId.AnnualSales => await SalesReports.PeriodsAsync(db, scope!, from, to, SalesStep.Year, cancellationToken),
            ReportId.InvoiceSales => await SalesReports.InvoicesAsync(db, scope!, from, to, displayTimeZone, cancellationToken),
            ReportId.ArticleSales or ReportId.ProductSales or ReportId.SizeSales or ReportId.ColourSales or ReportId.CategorySales or ReportId.BrandSales =>
                await SalesReports.ItemsAsync(db, scope!, from, to, items, definition, cancellationToken),
            ReportId.CashierSales => await SalesReports.CashiersAsync(db, scope!, from, to, cancellationToken),
            ReportId.EmployeeSales => await SalesReports.EmployeesAsync(db, scope!, from, to, cancellationToken),
            ReportId.PaymentMethods => await SalesReports.PaymentsAsync(db, scope!, from, to, cancellationToken),
            ReportId.Discounts => await SalesReports.DiscountsAsync(db, scope!, from, to, displayTimeZone, cancellationToken),
            ReportId.ReturnsAndExchanges => await SalesReports.ReturnsAsync(db, scope!, from, to, displayTimeZone, cancellationToken),
            ReportId.Tax => await SalesReports.TaxAsync(db, scope!, from, to, cancellationToken),
            ReportId.CreditSales => await SalesReports.CreditSalesAsync(db, scope!, from, to, displayTimeZone, cancellationToken),

            ReportId.AvailableStock => await InventoryReports.AvailableAsync(db, request.LocationId, Now, displayTimeZone, cancellationToken),
            ReportId.SizeColourMatrix => await InventoryReports.MatrixAsync(db, request.LocationId, Now, displayTimeZone, cancellationToken),
            ReportId.ArticleInventory => await Stock(StockReportKind.ArticleStock),
            ReportId.StockMovements => await Stock(StockReportKind.Movements),
            ReportId.StockValuation => await Stock(StockReportKind.Valuation),
            ReportId.StockAgeing => await Stock(StockReportKind.Ageing),
            ReportId.DamagedStock => await Stock(StockReportKind.DamagedStock),
            ReportId.Reorder => await Stock(StockReportKind.Reorder),
            ReportId.SizeStock => await Stock(StockReportKind.SizeStock),
            ReportId.ColourStock => await Stock(StockReportKind.ColourStock),
            ReportId.LocationStock => await Stock(StockReportKind.WarehouseStock),
            ReportId.StockReconciliation => await Stock(StockReportKind.Reconciliation),
            ReportId.DeadStock => Alerts(definition, await stockAlerts.GetAlertsAsync(request.LocationId, cancellationToken: cancellationToken), StockAlertKind.DeadStock),
            ReportId.SlowMovingStock => Alerts(definition, await stockAlerts.GetAlertsAsync(request.LocationId, cancellationToken: cancellationToken),
                StockAlertKind.SlowMoving, StockAlertKind.DeadStock),
            ReportId.LowStock => Alerts(definition, await stockAlerts.GetAlertsAsync(request.LocationId, cancellationToken: cancellationToken), StockAlertKind.LowStock),
            ReportId.OutOfStock => Alerts(definition, await stockAlerts.GetAlertsAsync(request.LocationId, cancellationToken: cancellationToken), StockAlertKind.OutOfStock),
            ReportId.FastMovingStock => await InventoryReports.FastMovingAsync(db, request.LocationId, from, to, items, cancellationToken),
            ReportId.CountDiscrepancies => await InventoryReports.CountsAsync(db, request.LocationId, from, to, items, canSeeCost, displayTimeZone, cancellationToken),

            ReportId.PurchaseHistory => PurchaseReports.History(await purchases.GetPurchasesAsync(from: from, to: to, take: MaxRows + 1, cancellationToken: cancellationToken), from, to),
            ReportId.ArticlePurchases => await PurchaseReports.ArticlesAsync(db, from, to, items, cancellationToken),
            ReportId.SupplierPurchases => await PurchaseReports.SuppliersAsync(db, from, to, cancellationToken),
            ReportId.PurchaseReturns => PurchaseReports.Returns(await purchases.GetReturnsAsync(take: MaxRows + 1, cancellationToken: cancellationToken), from, to),
            ReportId.SupplierPayments => PurchaseReports.Payments(await suppliers.GetPaymentsAsync(null, from, to, MaxRows + 1, cancellationToken), from, to),
            ReportId.OutstandingOrders => PurchaseReports.Orders(await purchases.GetOrdersAsync(openOnly: true, take: MaxRows + 1, cancellationToken: cancellationToken)),
            ReportId.SupplierPayable => PurchaseReports.Payable(await suppliers.GetListAsync(cancellationToken: cancellationToken)),
            ReportId.SupplierAgeing => PurchaseReports.Ageing(await suppliers.GetAgeingAsync(cancellationToken)),

            ReportId.CustomerPurchases => await customerReports.RunAsync(CustomerReportKind.Purchases, from, to, null, cancellationToken),
            ReportId.CustomerLedger => await customerReports.RunAsync(CustomerReportKind.Ledger, from, to, request.ChoiceId, cancellationToken),
            ReportId.CustomerBalances => await customerReports.RunAsync(CustomerReportKind.Outstanding, from, to, null, cancellationToken),
            ReportId.LoyaltyHistory => await customerReports.RunAsync(CustomerReportKind.LoyaltyTransactions, from, to, request.ChoiceId, cancellationToken),
            ReportId.CustomerAgeing => PurchaseReports.CustomerAgeing(await customerAccounts.GetAgeingAsync(cancellationToken)),

            ReportId.DailyExpenses => await expenseReports.RunAsync(ExpenseReportKind.Daily, from, to, cancellationToken),
            ReportId.MonthlyExpenses => await expenseReports.RunAsync(ExpenseReportKind.Monthly, from, to, cancellationToken),
            ReportId.AnnualExpenses => await expenseReports.RunAsync(ExpenseReportKind.Annual, from, to, cancellationToken),
            ReportId.ExpenseCategories => await expenseReports.RunAsync(ExpenseReportKind.Categories, from, to, cancellationToken),
            ReportId.ExpensePaymentMethods => await expenseReports.RunAsync(ExpenseReportKind.PaymentMethods, from, to, cancellationToken),
            ReportId.BudgetComparison => await expenseReports.RunAsync(ExpenseReportKind.BudgetVersusActual, from, to, cancellationToken),

            ReportId.DailyGrossProfit => await Books(FinancialReportKind.DailyProfit),
            ReportId.MonthlyProfitAndLoss => await Books(FinancialReportKind.MonthlyProfit),
            ReportId.AnnualProfitAndLoss => await Books(FinancialReportKind.AnnualProfit),
            ReportId.ProfitAndLoss => await Books(FinancialReportKind.ProfitAndLoss),
            ReportId.ArticleGrossProfit => await Books(FinancialReportKind.ProfitByArticle),
            ReportId.CategoryGrossProfit => await Books(FinancialReportKind.ProfitByCategory),
            ReportId.BalanceSheet => await Books(FinancialReportKind.BalanceSheet),
            ReportId.TrialBalance => await Books(FinancialReportKind.TrialBalance),
            ReportId.CashFlow => await Books(FinancialReportKind.CashFlow),
            ReportId.GeneralLedger => await Books(FinancialReportKind.GeneralLedger),
            ReportId.CashBook => await Books(FinancialReportKind.CashBook),
            ReportId.BankBook => await Books(FinancialReportKind.BankBook),
            ReportId.OwnerCapital => await Books(FinancialReportKind.OwnersEquity),
            ReportId.GrossProfitMargin or ReportId.NetProfitMargin => await MarginsAsync(definition, from, to, cancellationToken),

            ReportId.UserActivity => await AdminReports.UserActivityAsync(db, displayTimeZone, from, to, cancellationToken),
            ReportId.LoginHistory => await AdminReports.LogAsync(db, displayTimeZone, from, to, AdminReports.LoginActions, "Login history", cancellationToken),
            ReportId.AuditHistory => await AdminReports.LogAsync(db, displayTimeZone, from, to, null, "Audit history", cancellationToken),
            ReportId.BackupHistory => await AdminReports.LogAsync(db, displayTimeZone, from, to, AdminReports.BackupActions, "Backup history", cancellationToken),
            ReportId.ManagerApprovals => await AdminReports.ApprovalsAsync(db, displayTimeZone, from, to, cancellationToken),
            ReportId.CashierShifts => await AdminReports.ShiftsAsync(db, displayTimeZone, from, to, cancellationToken),
            _ => throw new AppValidationException("Choose a report."),
        };

        // Every report has the name of the catalog, whatever its own service calls it.
        return (table with { Title = definition.Name }, filters.Count == 0 ? null : string.Join(" · ", filters));

        Task<ReportTable> Stock(StockReportKind kind) =>
            stockReports.RunAsync(new StockReportQuery(kind, request.LocationId, from, to), cancellationToken);

        Task<ReportTable> Books(FinancialReportKind kind) => financialReports.RunAsync(kind, from, to, request.ChoiceId, cancellationToken);
    }

    /// <summary>The stock alerts of some kinds as a report.</summary>
    private static ReportTable Alerts(ReportDefinition definition, StockAlerts alerts, params StockAlertKind[] kinds)
    {
        var items = alerts.Items.Where(a => kinds.Contains(a.Kind)).OrderBy(a => Array.IndexOf(kinds, a.Kind)).ThenByDescending(a => a.DaysWithoutSale ?? 0)
            .ThenBy(a => a.ArticleNumber, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Item).ToList();
        var withDays = kinds.Any(k => k is StockAlertKind.SlowMoving or StockAlertKind.DeadStock);
        var withValue = withDays && alerts.CanSeeCost;
        List<ReportColumn> columns =
        [
            new("Article"), new("Name"), new("Size and colour"), new("Pieces", ReportColumnKind.Number),
            .. kinds.Length > 1 ? [new ReportColumn("State")] : Array.Empty<ReportColumn>(),
            .. withDays ? new[] { new ReportColumn("Days without a sale", ReportColumnKind.Number) } : [new ReportColumn("Low at", ReportColumnKind.Number), new ReportColumn("Order", ReportColumnKind.Number)],
            .. withValue ? [new ReportColumn("Value at cost", ReportColumnKind.Money)] : Array.Empty<ReportColumn>(),
        ];
        var rows = items.Select(a => (object?[])
        [
            a.ArticleNumber, a.ProductName, a.Item, a.Quantity,
            .. kinds.Length > 1 ? [a.KindText] : Array.Empty<object?>(),
            .. withDays ? new object?[] { a.DaysWithoutSale } : [a.Limit, a.Suggested],
            .. withValue ? [a.Value] : Array.Empty<object?>(),
        ]).ToList();
        object?[] totals = [$"{rows.Count} sizes", null, null, items.Sum(a => a.Quantity), .. Enumerable.Repeat<object?>(null, columns.Count - 4)];
        if (withValue)
        {
            totals[^1] = items.Sum(a => a.Value ?? 0m);
        }

        var days = definition.Id == ReportId.DeadStock ? alerts.Settings.DeadStockDays : alerts.Settings.SlowMovingDays;
        return new ReportTable(definition.Name, "All locations of this branch, as now", columns, rows, totals,
            withDays ? $"Counted from the last sale, or from when the stock arrived if it never sold. Limit: {days} days." : null);
    }

    /// <summary>Gross or net profit as a share of the sales, for each month of the period and the whole period.</summary>
    private async Task<ReportTable> MarginsAsync(ReportDefinition definition, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var net = definition.Id == ReportId.NetProfitMargin;
        var rows = new List<object?[]>();
        var start = from;
        while (start <= to)
        {
            var end = new DateOnly(start.Year, start.Month, 1).AddMonths(1).AddDays(-1);
            end = end > to ? to : end;
            var wholeMonth = start.Day == 1 && end.AddDays(1).Day == 1;
            rows.Add(Row(wholeMonth ? start.ToString("MMMM yyyy", Invariant) : $"{start.ToString("dd-MMM-yyyy", Invariant)} to {end.ToString("dd-MMM-yyyy", Invariant)}",
                await financialReports.GetProfitAsync(start, end, cancellationToken)));
            start = end.AddDays(1);
        }

        var whole = await financialReports.GetProfitAsync(from, to, cancellationToken);
        var totals = Row("Whole period", whole);
        return new ReportTable(definition.Name, $"{from.ToString("dd-MMM-yyyy", Invariant)} to {to.ToString("dd-MMM-yyyy", Invariant)}",
            [new("Month"), new("Net sales", ReportColumnKind.Money), new(net ? "Net profit" : "Gross profit", ReportColumnKind.Money), new("Margin", ReportColumnKind.Percent)],
            rows, totals, "Net sales are after discounts and returns, without sales tax. The margin is the profit divided by the net sales.");

        object?[] Row(string label, Domain.Finance.ProfitFigures p)
        {
            var profit = net ? p.NetProfit : p.GrossProfit;
            return [label, p.NetRevenue, profit, net ? p.NetMargin : p.GrossMargin];
        }
    }
}

/// <summary>An article number and a category, used by the reports about items.</summary>
internal sealed record ItemFilter(string? Article, Guid? CategoryId)
{
    public string? NormalizedArticle => Article is null ? null : Domain.Catalog.ArticleNumber.Normalize(Article);
}
