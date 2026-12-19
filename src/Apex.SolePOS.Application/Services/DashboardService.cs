using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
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
    long? DatabaseSizeBytes);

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
    /// <summary>Whether there is anything this person may see.</summary>
    public bool Any => SalesToday is not null || GrossProfitToday is not null || OperatingProfitToday is not null || CashInHand is not null || InventoryValue is not null;
}

public sealed class DashboardService(
    IAppDbContextFactory dbFactory,
    IDatabaseBackup databaseBackup,
    BackupService backupService,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext)
{
    /// <summary>The figures of the shop for today, this month and now, each only with its own permission.</summary>
    public async Task<OwnerFigures> GetOwnerFiguresAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.DashboardView);
        bool May(string permission) => userContext.HasPermission(permission);
        var (sales, gross, net, balances, costs) = (May(Permissions.DashboardSales), May(Permissions.DashboardGrossProfit), May(Permissions.DashboardNetProfit),
            May(Permissions.DashboardFinancialBalances), May(Permissions.DashboardPurchaseCosts));
        var today = DateOnly.FromDateTime(displayTimeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime));
        var empty = new OwnerFigures(today, today.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture), null, null, null, null, null, null, null, null, null,
            null, null, null, null);
        await using var db = dbFactory.CreateDbContext();
        if (!(sales || gross || net || balances || costs) || await BranchContext.FindAsync(db, tracking: false, cancellationToken) is not { } context)
        {
            return empty;
        }

        var accounts = await Ledger.AccountsAsync(db, context.Organization.Id, cancellationToken);
        if (sales || gross || net)
        {
            var days = await Ledger.ProfitByDayAsync(db, accounts, new DateOnly(today.Year, today.Month, 1), today, cancellationToken);
            var (day, month) = (days.GetValueOrDefault(today) ?? ProfitFigures.Zero, Ledger.Sum(days.Values));
            empty = empty with
            {
                SalesToday = sales ? day.NetRevenue : null,
                SalesThisMonth = sales ? month.NetRevenue : null,
                GrossProfitToday = gross ? day.GrossProfit : null,
                GrossProfitThisMonth = gross ? month.GrossProfit : null,
                ExpensesToday = net ? day.OperatingExpenses : null,
                ExpensesThisMonth = net ? month.OperatingExpenses : null,
                OperatingProfitToday = net ? day.OperatingProfit : null,
                NetProfitThisMonth = net ? month.NetProfit : null,
            };
        }

        if (!balances && !costs)
        {
            return empty;
        }

        var totals = await Ledger.BalancesAsync(db, null, cancellationToken);
        decimal Net(params string[] codes) => accounts.Values.Where(a => codes.Contains(a.Code)).Sum(a => totals.GetValueOrDefault(a.Id));
        return empty with
        {
            CashInHand = balances ? Net(SystemAccounts.CashInShop, SystemAccounts.PettyCash) : null,
            BankBalance = balances ? accounts.Values.Where(a => a.HasStatements).Sum(a => totals.GetValueOrDefault(a.Id)) : null,
            SupplierPayable = balances ? -Net(SystemAccounts.Suppliers) : null,
            CustomerReceivable = balances ? Net(SystemAccounts.Customers) : null,
            InventoryValue = costs ? Net(SystemAccounts.Inventory, SystemAccounts.GoodsInTransit) : null,
        };
    }

    public async Task<SystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.DashboardView);
        await using var db = dbFactory.CreateDbContext();
        var businessName = (await BranchContext.FindAsync(db, tracking: false, cancellationToken))?.Organization.Name;
        var totalUsers = await db.Users.CountAsync(cancellationToken);
        var activeUsers = await db.Users.CountAsync(u => u.IsActive, cancellationToken);
        var backup = await backupService.GetLastBackupAsync(cancellationToken);

        return new SystemStatus(businessName, activeUsers, totalUsers, backup.LastBackupUtc,
            databaseBackup.DatabaseLocation, databaseBackup.GetDatabaseSize());
    }
}
