using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Services;

public sealed record SystemStatus(
    string? BusinessName,
    int ActiveUsers,
    int TotalUsers,
    DateTime? LastBackupUtc,
    string DatabaseLocation,
    long? DatabaseSizeBytes)
{
    /// <summary>The backup schedule, next automatic backup, last failure and protection.</summary>
    public BackupStatus? Backup { get; init; }
}

/// <summary>
/// The owner's figures. A figure is null when the signed-in person may not see it, so a screen cannot show it by
/// mistake. Sales and expenses are what the accounts say, so they agree with the profit and loss statement.
/// </summary>
public sealed record OwnerFigures(
    DateOnly Today,
    string Month,
    decimal? SalesToday,
    decimal? SalesThisMonth,
    decimal? GrossProfitToday,
    decimal? ExpensesToday,
    decimal? OperatingProfitToday,
    decimal? GrossProfitThisMonth,
    decimal? ExpensesThisMonth,
    decimal? NetProfitThisMonth,
    decimal? CashInHand,
    decimal? BankBalance,
    decimal? InventoryValue,
    decimal? SupplierPayable,
    decimal? CustomerReceivable)
{
    /// <summary>Pairs sold today less pairs brought back; other goods are not counted.</summary>
    public int? PairsSoldToday { get; init; }

    /// <summary>Pairs that can be sold now; other goods are not counted.</summary>
    public int? AvailablePairs { get; init; }

    /// <summary>Articles with at least one size that is low.</summary>
    public int? LowStockArticles { get; init; }

    /// <summary>Sizes and colours that are finished.</summary>
    public int? OutOfStockVariants { get; init; }

    /// <summary>Whether there is any amount of money this person may see.</summary>
    public bool Any => SalesToday is not null || GrossProfitToday is not null || OperatingProfitToday is not null || CashInHand is not null || InventoryValue is not null;
}

/// <summary>The operations of <see cref="DashboardService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IDashboardService
{
    Task<IReadOnlyList<DashboardBranch>> GetBranchesAsync(CancellationToken cancellationToken = default);
    Task<OwnerFigures> GetOwnerFiguresAsync(Guid? branchId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DashboardAlert>> GetAlertsAsync(Guid? branchId = null, CancellationToken cancellationToken = default);
    Task<SalesByTime> GetSalesByTimeAsync(Guid? branchId = null, CancellationToken cancellationToken = default);
    Task<CashierFigures> GetCashierFiguresAsync(CancellationToken cancellationToken = default);
    Task<SystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default);
}

public sealed class DashboardService(
    IAppDbContextFactory dbFactory,
    IDatabaseBackup databaseBackup,
    BackupService backupService,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext) : IDashboardService
{
    /// <summary>An unpaid supplier bill is announced this many days before it is due.</summary>
    public const int SupplierDueDays = 7;

    /// <summary>A customer is overdue when something bought longer ago than this is not paid.</summary>
    public const int CustomerOverdueDays = 30;

    /// <summary>Cash differences of shifts closed in the last days are announced.</summary>
    public const int CashDifferenceDays = 7;

    /// <summary>The newest bills shown with their time.</summary>
    public const int LatestSales = 6;

    /// <summary>A backup older than this is announced.</summary>
    public const int BackupDays = 3;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    /// <summary>The branches of the filter: those the person works in.</summary>
    public async Task<IReadOnlyList<DashboardBranch>> GetBranchesAsync(CancellationToken cancellationToken = default)
    {
        var user = userContext.Demand(Permissions.DashboardView);
        await using var db = dbFactory.CreateDbContext();
        return await DashboardScope.FindAsync(db, user.UserId, null, cancellationToken) is { } scope ? [.. scope.Branches.Select(b => new DashboardBranch(b.Id, b.Name))] : [];
    }

    /// <summary>The figures of the shop for today, this month and now, each only with its own permission.</summary>
    /// <param name="branchId">One branch, or null for every branch the person works in.</param>
    public async Task<OwnerFigures> GetOwnerFiguresAsync(Guid? branchId = null, CancellationToken cancellationToken = default)
    {
        var user = userContext.Demand(Permissions.DashboardView);
        var (sales, gross, net, balances, costs) = (user.HasPermission(Permissions.DashboardSales), user.HasPermission(Permissions.DashboardGrossProfit),
            user.HasPermission(Permissions.DashboardNetProfit), user.HasPermission(Permissions.DashboardFinancialBalances), user.HasPermission(Permissions.DashboardPurchaseCosts));
        var stock = user.HasPermission(Permissions.InventoryViewStock);
        var today = Today;
        var figures = new OwnerFigures(today, today.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture), null, null, null, null, null, null, null, null, null,
            null, null, null, null);
        await using var db = dbFactory.CreateDbContext();
        if (await DashboardScope.FindAsync(db, user.UserId, branchId, cancellationToken) is not { } scope)
        {
            return figures;
        }

        var accounts = await Ledger.AccountsAsync(db, scope.Context.Organization.Id, cancellationToken);
        if (sales || gross || net)
        {
            var movements = await Ledger.ProfitMovementsAsync(db, new DateOnly(today.Year, today.Month, 1), today, scope.BranchIds, cancellationToken);
            var (day, month) = (Ledger.Profit(movements.Where(m => m.Date == today), accounts, 0m), Ledger.Profit(movements, accounts, 0m));
            figures = figures with
            {
                SalesToday = sales ? day.NetRevenue : null,
                SalesThisMonth = sales ? month.NetRevenue : null,
                GrossProfitToday = gross ? day.GrossProfit : null,
                GrossProfitThisMonth = gross ? month.GrossProfit : null,
                ExpensesToday = net ? day.OperatingExpenses : null,
                ExpensesThisMonth = net ? month.OperatingExpenses : null,
                OperatingProfitToday = net ? day.OperatingProfit : null,
                NetProfitThisMonth = net ? month.NetProfit : null,
                PairsSoldToday = sales ? await PairsSoldAsync(db, scope, today, cancellationToken) : null,
            };
        }

        if (balances || costs)
        {
            var totals = await Ledger.BalancesAsync(db, null, scope.BranchIds, cancellationToken);
            decimal Net(params string[] codes) => accounts.Values.Where(a => codes.Contains(a.Code)).Sum(a => totals.GetValueOrDefault(a.Id));
            figures = figures with
            {
                CashInHand = balances ? Net(SystemAccounts.CashInShop, SystemAccounts.PettyCash) : null,
                BankBalance = balances ? accounts.Values.Where(a => a.HasStatements).Sum(a => totals.GetValueOrDefault(a.Id)) : null,
                SupplierPayable = balances ? -Net(SystemAccounts.Suppliers) : null,
                CustomerReceivable = balances ? Net(SystemAccounts.Customers) : null,
                InventoryValue = costs ? Net(SystemAccounts.Inventory, SystemAccounts.GoodsInTransit) : null,
            };
        }

        if (!stock)
        {
            return figures;
        }

        var (_, low, finished) = await StockCountsAsync(db, scope, cancellationToken);
        return figures with
        {
            AvailablePairs = await (
                from b in scope.Balances(db)
                join v in db.ProductVariants.IgnoreQueryFilters() on b.ProductVariantId equals v.Id
                join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
                where p.Unit == StockUnit.Pair
                select b.QuantityOnHand - b.QuantityReserved).SumAsync(cancellationToken),
            LowStockArticles = low,
            OutOfStockVariants = finished,
        };
    }

    private static async Task<int> PairsSoldAsync(IAppDbContext db, DashboardScope scope, DateOnly day, CancellationToken cancellationToken)
    {
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in db.Sales.AsNoTracking().InBranches(scope.BranchIds) on l.SaleId equals s.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where s.Status == DocumentStatus.Posted && s.BusinessDate == day && p.Unit == StockUnit.Pair
            select l.Quantity).SumAsync(cancellationToken);
        return sold - await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in db.SaleReturns.AsNoTracking().InBranches(scope.BranchIds) on l.SaleReturnId equals r.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where r.Status == DocumentStatus.Posted && r.BusinessDate == day && p.Unit == StockUnit.Pair
            select l.Quantity).SumAsync(cancellationToken);
    }

    /// <summary>How many sizes are low, in how many articles, and how many sizes are finished.</summary>
    private static async Task<(int LowSizes, int LowArticles, int Finished)> StockCountsAsync(IAppDbContext db, DashboardScope scope, CancellationToken cancellationToken)
    {
        // One question for the three numbers: only the few sizes that are low or finished come back.
        var few = await DashboardStock.Variants(db, scope).Where(v => v.Available <= 0 || v.Available <= v.LowAt).Select(v => new { v.ProductId, v.Available }).ToListAsync(cancellationToken);
        var low = few.Where(v => v.Available > 0).ToList();
        return (low.Count, low.Select(v => v.ProductId).Distinct().Count(), few.Count - low.Count);
    }

    /// <summary>
    /// What needs attention now, urgent first. Each alert is worked out only for people who may see what it is about.
    /// Supplier and customer accounts belong to the whole business, so these two do not follow the branch.
    /// </summary>
    public async Task<IReadOnlyList<DashboardAlert>> GetAlertsAsync(Guid? branchId = null, CancellationToken cancellationToken = default)
    {
        var user = userContext.Demand(Permissions.DashboardView);
        await using var db = dbFactory.CreateDbContext();
        if (await DashboardScope.FindAsync(db, user.UserId, branchId, cancellationToken) is not { } scope)
        {
            return [];
        }

        var alerts = new List<DashboardAlert>();
        if (user.HasPermission(Permissions.BackupCreate))
        {
            await AddBackupAsync(alerts, cancellationToken);
        }

        if (user.HasPermission(Permissions.SalesCashReports))
        {
            var since = Today.AddDays(1 - CashDifferenceDays);
            var shifts = (await db.CashierShifts.AsNoTracking().Where(s => s.BusinessDate >= since && s.CashDifference != null && s.CashDifference != 0m)
                .Select(s => new { s.BranchId, s.Number, s.CashDifference }).ToListAsync(cancellationToken))
                .Where(s => scope.BranchIds is null || scope.BranchIds.Contains(s.BranchId)).ToList();
            if (shifts.Count > 0)
            {
                var (missing, extra) = (-shifts.Where(s => s.CashDifference < 0).Sum(s => s.CashDifference!.Value), shifts.Where(s => s.CashDifference > 0).Sum(s => s.CashDifference!.Value));
                var amounts = string.Join(" and ", new[] { missing > 0 ? $"{Ledger.Rs(missing)} missing" : null, extra > 0 ? $"{Ledger.Rs(extra)} too much" : null }.OfType<string>());
                alerts.Add(new DashboardAlert(DashboardAlertKind.CashDifference, missing > 0, "Cash did not match at closing",
                    $"{amounts} in {Count(shifts.Count, "shift", "shifts")} of the last {CashDifferenceDays} days ({string.Join(", ", shifts.Take(3).Select(s => s.Number))}{(shifts.Count > 3 ? "…" : string.Empty)}).",
                    ModuleKeys.Cash));
            }
        }

        if (user.HasPermission(Permissions.PurchasingView) && (user.HasPermission(Permissions.PurchasingSupplierPayment) || user.HasPermission(Permissions.PurchasingViewSupplierCost)))
        {
            await AddSuppliersAsync(db, alerts, cancellationToken);
        }

        if (user.HasPermission(Permissions.AccountsReceivePayments) || user.HasPermission(Permissions.DashboardFinancialBalances))
        {
            var late = (await CustomerAccountService.AgeingAsync(db, Today, cancellationToken)).Select(c => (c.Name, Late: c.Owed - c.Days30)).Where(c => c.Late > 0).OrderByDescending(c => c.Late).ToList();
            if (late.Count > 0)
            {
                alerts.Add(new DashboardAlert(DashboardAlertKind.CustomerOverdue, true, "Customer payments overdue",
                    $"{Ledger.Rs(late.Sum(c => c.Late))} bought more than {CustomerOverdueDays} days ago is not paid, by {Names([.. late.Select(c => c.Name)])}.", ModuleKeys.Customers));
            }
        }

        if (user.HasPermission(Permissions.InventoryViewStock))
        {
            await AddStockAsync(db, scope, alerts, cancellationToken);
        }

        return [.. alerts.OrderByDescending(a => a.IsUrgent).ThenBy(a => a.Kind)];
    }

    private async Task AddBackupAsync(List<DashboardAlert> alerts, CancellationToken cancellationToken)
    {
        var status = await backupService.GetStatusAsync(cancellationToken);
        if (status is { LastAttemptFailed: true, LastFailureUtc: { } failed })
        {
            alerts.Add(new DashboardAlert(DashboardAlertKind.BackupFailed, true, "The last backup failed",
                $"It was tried on {displayTimeZone.Format(failed)} ({status.LastFailure}). Check that the backup folder, USB drive or network folder is there, then make a backup now.",
                ModuleKeys.Backup));
        }

        var good = status.LastSuccessUtc;
        if (good is null || (Now - good.Value).TotalDays > BackupDays)
        {
            alerts.Add(new DashboardAlert(DashboardAlertKind.BackupMissing, good is null, good is null ? "No backup has been made yet" : $"The last backup is {(int)(Now - good.Value).TotalDays} days old",
                "Make a backup now and keep a copy on a USB drive, so the shop's data is safe if this computer fails.", ModuleKeys.Backup));
        }
    }

    private async Task AddSuppliersAsync(IAppDbContext db, List<DashboardAlert> alerts, CancellationToken cancellationToken)
    {
        // Only suppliers who are owed something; their bills say what is due.
        var totals = await db.SupplierLedgerEntries.AsNoTracking().GroupBy(e => e.SupplierId).Select(g => new { g.Key, Credit = g.Sum(e => e.Credit), Debit = g.Sum(e => e.Debit) })
            .ToListAsync(cancellationToken);
        var owed = totals.Where(t => t.Credit > t.Debit).Select(t => t.Key).ToList();
        if (owed.Count == 0)
        {
            return;
        }

        var (today, soon) = (Today, Today.AddDays(SupplierDueDays));
        var bills = (await SupplierService.AllocateAsync(db, owed, cancellationToken)).SelectMany(a => a.Value.Credits.Where(c => c.Open > 0 && c.Due <= soon).Select(c => (Supplier: a.Key, c.Due, c.Open))).ToList();
        if (bills.Count == 0)
        {
            return;
        }

        var late = bills.Where(b => b.Due < today).Sum(b => b.Open);
        var coming = bills.Where(b => b.Due >= today).Sum(b => b.Open);
        var ids = bills.GroupBy(b => b.Supplier).OrderByDescending(g => g.Sum(b => b.Open)).Select(g => g.Key).ToList();
        var names = await db.Suppliers.IgnoreQueryFilters().AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken);
        var amounts = string.Join(" and ", new[] { late > 0 ? $"{Ledger.Rs(late)} is late" : null, coming > 0 ? $"{Ledger.Rs(coming)} is due within {SupplierDueDays} days" : null }.OfType<string>());
        alerts.Add(new DashboardAlert(DashboardAlertKind.SupplierPaymentDue, late > 0, "Supplier payments due", $"{amounts}: {Names([.. ids.Select(id => names[id])])}.", ModuleKeys.Suppliers));
    }

    private async Task AddStockAsync(IAppDbContext db, DashboardScope scope, List<DashboardAlert> alerts, CancellationToken cancellationToken)
    {
        var (lowSizes, lowArticles, finished) = await StockCountsAsync(db, scope, cancellationToken);
        if (finished > 0)
        {
            alerts.Add(new DashboardAlert(DashboardAlertKind.OutOfStock, false, "Out of stock", $"{Count(finished, "size is", "sizes are")} finished.", ModuleKeys.Inventory));
        }

        if (lowSizes > 0)
        {
            alerts.Add(new DashboardAlert(DashboardAlertKind.LowStock, false, "Low stock",
                $"{Count(lowSizes, "size", "sizes")} of {Count(lowArticles, "article", "articles")} {(lowSizes == 1 ? "is" : "are")} nearly finished.", ModuleKeys.Inventory));
        }

        var days = StockAlertSettings.Default.SlowMovingDays;
        var slow = DashboardStock.Slow(db, scope, Now.AddDays(-days));
        if (await slow.CountAsync(cancellationToken) is var articles and > 0)
        {
            alerts.Add(new DashboardAlert(DashboardAlertKind.SlowMoving, false, "Slow-moving stock",
                $"{Count(articles, "article has", "articles have")} not sold for {days} days or more ({await slow.SumAsync(s => s.Pieces, cancellationToken):N0} pieces).", ModuleKeys.Inventory));
        }
    }

    private static string Count(int count, string one, string many) => $"{count:N0} {(count == 1 ? one : many)}";

    private static string Names(IReadOnlyList<string> names) => names.Count <= 3
        ? string.Join(", ", names)
        : $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more";

    /// <summary>Today's sales by the hour and the newest bills. Only today's bills are read, so the page can ask every minute.</summary>
    /// <param name="branchId">One branch, or null for every branch the person works in.</param>
    public async Task<SalesByTime> GetSalesByTimeAsync(Guid? branchId = null, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.DashboardView);
        var user = userContext.Demand(Permissions.DashboardSales);
        var (today, now) = (Today, displayTimeZone.ToLocal(Now).Hour);
        await using var db = dbFactory.CreateDbContext();
        if (await DashboardScope.FindAsync(db, user.UserId, branchId, cancellationToken) is not { } scope)
        {
            return new SalesByTime(today, [], [], 0, 0);
        }

        // Always by branch and day: that is the index of the bills.
        IReadOnlyList<Guid> branches = scope.BranchIds ?? [.. scope.Branches.Select(b => b.Id)];
        var sales = await (
            from s in db.Sales.AsNoTracking().InBranches(branches)
            join l in db.SaleLines.AsNoTracking() on s.Id equals l.SaleId
            where s.Status == DocumentStatus.Posted && s.BusinessDate == today
            group l by new { s.Id, s.Number, s.PostedAtUtc, s.GrandTotal } into g
            select new { g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.NetAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);
        var returns = await (
            from r in db.SaleReturns.AsNoTracking().InBranches(branches)
            join l in db.SaleReturnLines.AsNoTracking() on r.Id equals l.SaleReturnId
            where r.Status == DocumentStatus.Posted && r.BusinessDate == today
            group l by new { r.Id, r.PostedAtUtc } into g
            select new { g.Key, Amount = g.Sum(l => l.RefundAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);

        int Hour(DateTime? postedUtc) => displayTimeZone.ToLocal(postedUtc!.Value).Hour;
        var sold = sales.ToLookup(s => Hour(s.Key.PostedAtUtc), s => s.Amount - s.Tax);
        var back = returns.ToLookup(r => Hour(r.Key.PostedAtUtc), r => r.Amount - r.Tax);
        var (first, last) = SalesByTime.Span([.. sold.Select(h => h.Key), .. back.Select(h => h.Key)], now);
        return new SalesByTime(today,
            [.. Enumerable.Range(first, last - first + 1).Select(h => new HourSales(h, sold[h].Sum() - back[h].Sum(), sold[h].Count()))],
            [.. sales.OrderByDescending(s => s.Key.PostedAtUtc).ThenByDescending(s => s.Key.Number).Take(LatestSales)
                .Select(s => new RecentSale(s.Key.Number!, s.Key.PostedAtUtc!.Value, s.Pieces, s.Key.GrandTotal))],
            sales.Count, returns.Count);
    }

    /// <summary>
    /// What the signed-in person sold today at the till, after discounts and with sales tax, as on the receipts. With "View
    /// all sales" it is the whole branch. There is no cost or profit in it.
    /// </summary>
    public async Task<CashierFigures> GetCashierFiguresAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.DashboardView);
        var user = userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        var (branch, today, all) = ((await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch.Id, Today, user.HasPermission(Permissions.SalesViewAll));
        var sales = db.Sales.AsNoTracking().Where(s => s.Status == DocumentStatus.Posted && s.BranchId == branch && s.BusinessDate == today && (all || s.CashierUserId == user.UserId));
        var returns = db.SaleReturns.AsNoTracking()
            .Where(r => r.Status == DocumentStatus.Posted && r.BranchId == branch && r.BusinessDate == today && (all || r.CashierUserId == user.UserId));
        return new CashierFigures(await sales.CountAsync(cancellationToken), await sales.Join(db.SaleLines, s => s.Id, l => l.SaleId, (_, l) => l).SumAsync(l => l.Quantity, cancellationToken),
            await sales.SumAsync(s => s.GrandTotal, cancellationToken), await returns.CountAsync(cancellationToken), await returns.SumAsync(r => r.RefundTotal, cancellationToken), all);
    }

    public async Task<SystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.DashboardView);
        await using var db = dbFactory.CreateDbContext();
        var businessName = (await BranchContext.FindAsync(db, tracking: false, cancellationToken))?.Organization.Name;
        var totalUsers = await db.Users.CountAsync(cancellationToken);
        var activeUsers = await db.Users.CountAsync(u => u.IsActive, cancellationToken);
        var backup = await backupService.GetStatusAsync(cancellationToken);

        return new SystemStatus(businessName, activeUsers, totalUsers, backup.LastSuccessUtc,
            databaseBackup.DatabaseLocation, databaseBackup.GetDatabaseSize()) { Backup = backup };
    }
}
