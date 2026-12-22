using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Accounts;

/// <param name="CanClose">The next month that can be closed, with every open month before it.</param>
/// <param name="CanReopen">The latest closed month of a year that is not closed.</param>
public sealed record PeriodItem(Guid Id, string Name, DateOnly Start, DateOnly End, bool IsClosed, bool HasEnded, bool CanClose, bool CanReopen);

/// <param name="CanClose">The year has ended and no earlier year is open.</param>
public sealed record FiscalYearItem(Guid Id, string Name, DateOnly Start, DateOnly End, bool IsClosed, DateTime? ClosedAtUtc, bool CanClose, IReadOnlyList<PeriodItem> Periods);

/// <summary>One check of the books. A month cannot be closed while a check that <see cref="Blocks"/> fails.</summary>
public sealed record AccountsCheck(string Name, bool IsOk, string Detail, decimal? Books = null, decimal? List = null, bool Blocks = true);

/// <summary>The operations of <see cref="PeriodService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IPeriodService
{
    Task<IReadOnlyList<FiscalYearItem>> GetYearsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AccountsCheck>> CheckAsync(CancellationToken cancellationToken = default);
    Task CloseMonthAsync(Guid periodId, CancellationToken cancellationToken = default);
    Task ReopenMonthAsync(Guid periodId, string? reason, CancellationToken cancellationToken = default);
    Task CloseYearAsync(Guid yearId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Financial years and months: checking the books, closing a month so nothing can change in it, and closing the year,
/// which moves its profit into retained earnings.
/// </summary>
public sealed class PeriodService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<PeriodService> logger) : IPeriodService
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    public async Task<IReadOnlyList<FiscalYearItem>> GetYearsAsync(CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var (years, periods) = await LoadAsync(db, organizationId, tracking: false, cancellationToken);
        var mayClose = userContext.HasPermission(Permissions.AccountsClosePeriod);
        var lastClosed = periods.LastOrDefault(p => p.Status == PeriodStatus.Closed);
        var firstOpenYear = years.FirstOrDefault(y => !y.IsClosed);
        return [.. years.Select(y => new FiscalYearItem(y.Id, y.Name, y.StartDate, y.EndDate, y.IsClosed, y.ClosedAtUtc, mayClose && y == firstOpenYear && y.EndDate < Today,
            [.. periods.Where(p => p.FiscalYearId == y.Id).Select(p => new PeriodItem(p.Id, Name(p), p.StartDate, p.EndDate, p.Status == PeriodStatus.Closed, p.EndDate < Today,
                mayClose && p.Status == PeriodStatus.Open && p.EndDate < Today, mayClose && !y.IsClosed && p == lastClosed))])).OrderByDescending(y => y.Start)];
    }

    /// <summary>Checks that the books balance and agree with the stock, the customers, the suppliers and the gift cards.</summary>
    public async Task<IReadOnlyList<AccountsCheck>> CheckAsync(CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        return await AccountsChecks.RunAsync(db, (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id, null, cancellationToken);
    }

    /// <summary>Closes a month that has ended, and every open month before it. Nothing can be posted on their dates afterwards.</summary>
    public async Task CloseMonthAsync(Guid periodId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsClosePeriod, cancellationToken);
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var (_, periods) = await LoadAsync(db, organizationId, tracking: true, cancellationToken);
        var period = periods.SingleOrDefault(p => p.Id == periodId) ?? throw new NotFoundException("The month no longer exists.");
        if (period.Status == PeriodStatus.Closed)
        {
            return;
        }

        if (period.EndDate >= Today)
        {
            throw new AppValidationException($"{Name(period)} has not ended yet. Close it from {Ledger.Day(period.EndDate.AddDays(1))} on.");
        }

        await DemandChecksAsync(db, organizationId, period.EndDate, cancellationToken);
        var closing = periods.Where(p => p.Status == PeriodStatus.Open && p.EndDate <= period.EndDate).ToList();
        foreach (var p in closing)
        {
            p.Close();
            AuditTrail.Record(db, Now, actor.Session, AuditActions.PeriodClosed, nameof(AccountingPeriod), p.Id.ToString(), $"{Name(p)}.");
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} closed {Count} month(s) up to {Date}", actor.Session.Username, closing.Count, period.EndDate);
    }

    /// <summary>Opens the latest closed month again, with a reason. Not possible once its year is closed.</summary>
    public async Task ReopenMonthAsync(Guid periodId, string? reason, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsClosePeriod, cancellationToken);
        var why = ExpenseService.Text(reason) ?? throw new AppValidationException("Say why the month is opened again.");
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var (years, periods) = await LoadAsync(db, organizationId, tracking: true, cancellationToken);
        var period = periods.SingleOrDefault(p => p.Id == periodId) ?? throw new NotFoundException("The month no longer exists.");
        if (period.Status == PeriodStatus.Open)
        {
            return;
        }

        if (years.Single(y => y.Id == period.FiscalYearId).IsClosed)
        {
            throw new AppValidationException("The financial year is closed, so its months stay closed. Enter a correction in the current month.");
        }

        if (periods.Any(p => p.Status == PeriodStatus.Closed && p.StartDate > period.StartDate))
        {
            throw new AppValidationException("Open the latest closed month first.");
        }

        period.Reopen();
        AuditTrail.Record(db, Now, actor.Session, AuditActions.PeriodReopened, nameof(AccountingPeriod), period.Id.ToString(), $"{Name(period)}: {why}");
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("{User} opened {Month} again", actor.Session.Username, Name(period));
    }

    /// <summary>
    /// Closes a financial year for good: income, expenses and the owner's drawings go to zero against retained earnings
    /// (one entry per branch on the last day), and all its months are closed. Later corrections go into the new year.
    /// </summary>
    public async Task CloseYearAsync(Guid yearId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsClosePeriod, cancellationToken);
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var (years, periods) = await LoadAsync(db, organizationId, tracking: true, cancellationToken);
        var year = years.SingleOrDefault(y => y.Id == yearId) ?? throw new NotFoundException("The financial year no longer exists.");
        if (year.IsClosed)
        {
            return;
        }

        if (year.EndDate >= Today)
        {
            throw new AppValidationException($"{year.Name} has not ended yet. Close it from {Ledger.Day(year.EndDate.AddDays(1))} on.");
        }

        if (years.Any(y => !y.IsClosed && y.StartDate < year.StartDate))
        {
            throw new AppValidationException("Close the earlier financial year first.");
        }

        await DemandChecksAsync(db, organizationId, year.EndDate, cancellationToken);

        // The closing entry is dated on the last day, so that month must be open for a moment (in this transaction only).
        var last = periods.Last(p => p.FiscalYearId == year.Id);
        last.Reopen();
        await db.SaveChangesAsync(cancellationToken);

        var accounts = await Ledger.AccountsAsync(db, organizationId, cancellationToken);
        var retained = (await InventoryJournal.EnsureAccountsAsync(db, organizationId, cancellationToken))[SystemAccounts.RetainedEarnings];
        var totals = await (
            from l in db.JournalEntryLines.AsNoTracking()
            join j in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals j.Id
            where j.Status == DocumentStatus.Posted && j.EntryDate <= year.EndDate
            group l by new { j.BranchId, l.AccountId } into g
            select new { g.Key.BranchId, g.Key.AccountId, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) }).ToListAsync(cancellationToken);
        var numbers = new List<string>();
        foreach (var branch in totals.Where(t => accounts.TryGetValue(t.AccountId, out var a) && (a.IsProfitAndLoss || a.Code == SystemAccounts.OwnersDrawings))
                     .GroupBy(t => t.BranchId))
        {
            var balances = branch.Select(t => (t.AccountId, Net: t.Debit - t.Credit)).Where(t => t.Net != 0).OrderBy(t => accounts[t.AccountId].Code, StringComparer.Ordinal).ToList();
            if (balances.Count == 0)
            {
                continue;
            }

            var entry = Guard.Domain(() =>
            {
                var created = new JournalEntry(branch.Key, year.EndDate, $"Closing of {year.Name}: profit and drawings to retained earnings", DocumentType.YearClosing, year.Id);
                foreach (var (accountId, net) in balances)
                {
                    _ = net > 0 ? created.Credit(accountId, net) : created.Debit(accountId, -net);
                }

                var rest = balances.Sum(b => b.Net);
                if (rest != 0)
                {
                    _ = rest > 0 ? created.Debit(retained, rest) : created.Credit(retained, -rest);
                }

                return created;
            });
            numbers.Add(await InventoryJournal.PostEntryAsync(db, entry, Now, actor.User.Id, cancellationToken));
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var period in periods.Where(p => p.FiscalYearId == year.Id))
        {
            period.Close();
        }

        year.Close(Now);
        await FiscalCalendar.EnsureCoveringAsync(db, organizationId, Today, cancellationToken);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.FiscalYearClosed, nameof(FiscalYear), year.Id.ToString(),
            $"{year.Name}" + (numbers.Count == 0 ? ", nothing to move." : $"; journal {string.Join(", ", numbers)}."));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} closed {Year}", actor.Session.Username, year.Name);
    }

    // ------------------------------------------------------------------ helpers

    private static string Name(AccountingPeriod period) => period.StartDate.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    private static async Task<(List<FiscalYear> Years, List<AccountingPeriod> Periods)> LoadAsync(IAppDbContext db, Guid organizationId, bool tracking,
        CancellationToken cancellationToken)
    {
        var years = db.FiscalYears.Where(y => y.OrganizationId == organizationId).OrderBy(y => y.StartDate);
        var periods = db.AccountingPeriods.Where(p => db.FiscalYears.Any(y => y.Id == p.FiscalYearId && y.OrganizationId == organizationId)).OrderBy(p => p.StartDate);
        return tracking
            ? (await years.ToListAsync(cancellationToken), await periods.ToListAsync(cancellationToken))
            : (await years.AsNoTracking().ToListAsync(cancellationToken), await periods.AsNoTracking().ToListAsync(cancellationToken));
    }

    private static async Task DemandChecksAsync(IAppDbContext db, Guid organizationId, DateOnly until, CancellationToken cancellationToken)
    {
        if ((await AccountsChecks.RunAsync(db, organizationId, until, cancellationToken)).FirstOrDefault(c => c is { IsOk: false, Blocks: true }) is { } failed)
        {
            throw new AppValidationException($"The month cannot be closed yet. {failed.Name}: {failed.Detail}");
        }
    }
}

/// <summary>Compares the books with the lists kept elsewhere. Every difference means something is wrong.</summary>
internal static class AccountsChecks
{
    /// <param name="until">When closing: the last day to close, for the checks that depend on it.</param>
    public static async Task<List<AccountsCheck>> RunAsync(IAppDbContext db, Guid organizationId, DateOnly? until, CancellationToken cancellationToken)
    {
        var accounts = await Ledger.AccountsAsync(db, organizationId, cancellationToken);
        var balances = await Ledger.BalancesAsync(db, null, cancellationToken);
        decimal Net(string code) => balances.GetValueOrDefault(Ledger.ByCode(accounts, code).Id);
        static AccountsCheck Compare(string name, decimal books, decimal list, string ok) => new(name, books == list,
            books == list ? ok : $"the books say {Ledger.Rs(books)}, the list says {Ledger.Rs(list)}: a difference of {Ledger.Rs(Math.Abs(books - list))}. Call support.", books, list);

        var (debits, credits) = (balances.Values.Where(b => b > 0).Sum(), -balances.Values.Where(b => b < 0).Sum());
        var stock = await StockReportService.ReconcileAsync(db, cancellationToken);
        var supplierLedger = await db.SupplierLedgerEntries.SumAsync(e => e.Credit, cancellationToken) - await db.SupplierLedgerEntries.SumAsync(e => e.Debit, cancellationToken);
        var customers = (await CustomerAccountService.EventsAsync(db, null, cancellationToken)).Sum(e => e.Change);
        var unpaid = await UnpaidExpensesAsync(db, cancellationToken);
        var checks = new List<AccountsCheck>
        {
            new("Trial balance", debits == credits, debits == credits ? "All debits equal all credits." : $"debits {Ledger.Rs(debits)}, credits {Ledger.Rs(credits)}. Call support.",
                debits, credits),
            Compare("Stock", stock.AccountsInventory, stock.StockValue, "The Inventory account equals the value of all stock."),
            Compare("Stock on the way", stock.AccountsInTransit, stock.InTransitValue, "Goods in transit equals the value of stock between locations."),
            Compare("Customers", Net(SystemAccounts.Customers), customers, "The Customers account equals what all customers owe."),
            Compare("Suppliers", -Net(SystemAccounts.Suppliers), supplierLedger, "The Suppliers account equals what is owed to all suppliers."),
            Compare("Gift cards", -Net(SystemAccounts.GiftCards), await db.GiftCards.IgnoreQueryFilters().SumAsync(g => g.Balance, cancellationToken),
                "The Gift cards account equals the money on all cards."),
            Compare("Loyalty points", -Net(SystemAccounts.LoyaltyPoints),
                await db.Customers.IgnoreQueryFilters().Where(c => c.OrganizationId == organizationId).SumAsync(c => c.PointsBalance, cancellationToken)
                * (await LoyaltyPosting.ReadAsync(db, cancellationToken)).PointValue, "The Loyalty points account equals the value of all members' points."),
            Compare("Unpaid expenses", -Net(SystemAccounts.ExpensesPayable), unpaid, "Expenses payable equals all unpaid bills."),
            new("Exchanges", Net(SystemAccounts.ExchangeCredit) == 0, Net(SystemAccounts.ExchangeCredit) == 0 ? "Every exchange is settled." : "an exchange is not settled. Call support.",
                Net(SystemAccounts.ExchangeCredit), 0m),
        };
        if (stock.Issues.Count > 0 && stock.AccountsInventory == stock.StockValue)
        {
            checks.Add(new AccountsCheck("Stock movements", false, $"{stock.Issues.Count} item(s) do not agree with their movements. Open Reports, Stock check on the Inventory page."));
        }

        var open = await db.CashierShifts.AsNoTracking().Where(s => s.Status == ShiftStatus.Open && (until == null || s.BusinessDate <= until)).Select(s => s.Number)
            .ToListAsync(cancellationToken);
        if (until is not null)
        {
            checks.Add(new AccountsCheck("Shifts", open.Count == 0, open.Count == 0 ? "All shifts are closed." : $"shift {string.Join(", ", open)} is still open. Count the cash and close it."));
            var waiting = await db.Expenses.CountAsync(e => e.Status == DocumentStatus.Draft && e.ExpenseDate <= until, cancellationToken);
            checks.Add(new AccountsCheck("Expenses waiting", waiting == 0,
                waiting == 0 ? "No expense waits for approval." : $"{waiting} expense(s) of this time still wait for approval on the Expenses page."));
        }

        return checks;
    }

    private static async Task<decimal> UnpaidExpensesAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        // A bill entered as not paid counts until it is paid; a reversal of an unpaid bill takes it off again.
        var rows = await db.Expenses.AsNoTracking().Where(e => e.Status == DocumentStatus.Posted && !db.ExpensePayments.Any(p => p.ExpenseId == e.Id))
            .Select(e => new { e.Amount, Reversal = e.ReversesExpenseId != null }).ToListAsync(cancellationToken);
        return rows.Sum(r => r.Reversal ? -r.Amount : r.Amount);
    }
}
