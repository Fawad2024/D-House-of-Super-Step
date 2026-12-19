using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Accounts;

/// <summary>
/// Financial years and their months. They are calendar data, not transactions: a year is created by itself (from the
/// month the shop's financial year starts in, July unless changed) the first time something happens in it.
/// </summary>
public static class FiscalCalendar
{
    /// <summary>The month (period) of <paramref name="date"/>, creating its financial year when there is none yet.</summary>
    internal static async Task<AccountingPeriod> PeriodOfAsync(IAppDbContext db, Guid organizationId, DateOnly date, CancellationToken cancellationToken)
    {
        if (await FindAsync(db, organizationId, date, cancellationToken) is { } found)
        {
            return found;
        }

        await AddYearAsync(db, organizationId, date, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await FindAsync(db, organizationId, date, cancellationToken)
            ?? throw new InvalidOperationException($"No accounting month covers {date:yyyy-MM-dd}.");
    }

    /// <summary>
    /// Makes sure every day from the first accounts entry to <paramref name="today"/> belongs to a financial year, also
    /// in a database from before this module. Saves. Returns how many years were added.
    /// </summary>
    public static async Task<int> EnsureCoveringAsync(IAppDbContext db, Guid organizationId, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var first = await db.JournalEntries.AsNoTracking().MinAsync(j => (DateOnly?)j.EntryDate, cancellationToken) ?? today;
        var last = await db.JournalEntries.AsNoTracking().MaxAsync(j => (DateOnly?)j.EntryDate, cancellationToken) ?? today;
        var (date, to) = (first < today ? first : today, last > today ? last : today);
        var added = 0;
        while (true)
        {
            var year = await db.FiscalYears.AsNoTracking()
                .FirstOrDefaultAsync(y => y.OrganizationId == organizationId && y.StartDate <= date && y.EndDate >= date, cancellationToken);
            if (year is null)
            {
                year = await AddYearAsync(db, organizationId, date, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                added++;
            }

            if (year.EndDate >= to)
            {
                return added;
            }

            date = year.EndDate.AddDays(1);
        }
    }

    private static Task<AccountingPeriod?> FindAsync(IAppDbContext db, Guid organizationId, DateOnly date, CancellationToken cancellationToken) =>
        db.AccountingPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.StartDate <= date && p.EndDate >= date
            && db.FiscalYears.Any(y => y.Id == p.FiscalYearId && y.OrganizationId == organizationId), cancellationToken);

    private static async Task<FiscalYear> AddYearAsync(IAppDbContext db, Guid organizationId, DateOnly date, CancellationToken cancellationToken)
    {
        var startMonth = await db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.FinancialYearStartMonth).SingleAsync(cancellationToken);
        var years = await db.FiscalYears.AsNoTracking().Where(y => y.OrganizationId == organizationId).ToListAsync(cancellationToken);
        var (start, end) = YearOf(date, startMonth);

        // When the shop changed its starting month, the new year fits between the years that already exist.
        if (years.Where(y => y.EndDate < date).Select(y => (DateOnly?)y.EndDate).Max() is { } before && before >= start)
        {
            start = before.AddDays(1);
        }

        if (years.Where(y => y.StartDate > date).Select(y => (DateOnly?)y.StartDate).Min() is { } after && after <= end)
        {
            end = after.AddDays(-1);
        }

        var name = NameOf(start, end);
        for (var i = 2; years.Any(y => y.Name == name); i++)
        {
            name = $"{NameOf(start, end)} ({i})";
        }

        var year = Guard.Domain(() => new FiscalYear(organizationId, name, start, end));
        db.FiscalYears.Add(year);
        db.AccountingPeriods.AddRange(year.CreateMonthlyPeriods());
        return year;
    }

    /// <summary>The twelve months starting in <paramref name="startMonth"/> that contain the date.</summary>
    public static (DateOnly Start, DateOnly End) YearOf(DateOnly date, int startMonth)
    {
        var start = new DateOnly(date.Month >= startMonth ? date.Year : date.Year - 1, startMonth, 1);
        return (start, start.AddYears(1).AddDays(-1));
    }

    private static string NameOf(DateOnly start, DateOnly end) => start.Year == end.Year
        ? string.Create(CultureInfo.InvariantCulture, $"FY {start.Year}")
        : string.Create(CultureInfo.InvariantCulture, $"FY {start.Year}-{end.Year % 100:00}");
}

/// <summary>
/// The accounts of the shop's bank accounts, and the opening cash and bank balances entered at setup: each gets one
/// journal entry against Opening balance equity (also, once, in a database set up before this module).
/// </summary>
public static class OpeningMoneyAccounts
{
    /// <summary>
    /// Gives each bank account its own account in the chart: the first one "Bank accounts" (1100), the others the next
    /// free code up to 1119. The caller saves.
    /// </summary>
    public static async Task LinkBankAccountsAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var banks = await db.BankAccounts.IgnoreQueryFilters().Where(b => b.OrganizationId == organizationId).OrderBy(b => b.CreatedAtUtc).ThenBy(b => b.Id)
            .ToListAsync(cancellationToken);
        banks.AddRange([.. db.BankAccounts.Local.Where(b => b.OrganizationId == organizationId && !banks.Contains(b))]);
        if (banks.All(b => b.LedgerAccountId is not null))
        {
            return;
        }

        var accounts = await InventoryJournal.EnsureAccountsAsync(db, organizationId, cancellationToken);
        foreach (var bank in banks.Where(b => b.LedgerAccountId is null))
        {
            bank.LinkLedgerAccount(banks.Any(b => b.LedgerAccountId == accounts[SystemAccounts.Bank])
                ? await NewBankLedgerAsync(db, organizationId, bank, cancellationToken)
                : accounts[SystemAccounts.Bank]);
        }
    }

    internal static async Task<Guid> NewBankLedgerAsync(IAppDbContext db, Guid organizationId, BankAccount bank, CancellationToken cancellationToken)
    {
        var used = (await db.Accounts.IgnoreQueryFilters().AsNoTracking().Where(a => a.OrganizationId == organizationId).Select(a => a.Code).ToListAsync(cancellationToken))
            .Concat(db.Accounts.Local.Select(a => a.Code)).ToHashSet(StringComparer.Ordinal);
        var code = Enumerable.Range(1101, 19).Concat(Enumerable.Range(1130, 70)).Select(c => c.ToString(CultureInfo.InvariantCulture))
            .FirstOrDefault(c => !used.Contains(c)) ?? throw new AppValidationException("There is no free account number left for another bank account.");
        var account = Guard.Domain(() => new Account(organizationId, code, $"{bank.BankName} {bank.MaskedNumber}", AccountType.Asset, null, isPostable: true));
        account.MarkSystem();
        db.Accounts.Add(account);
        return account.Id;
    }

    /// <summary>Adds and posts the missing entries (the caller saves and commits). Returns how many were posted.</summary>
    public static async Task<int> PostMissingAsync(IAppDbContext db, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var withEntry = db.JournalEntries.Where(j => j.SourceDocumentType == DocumentType.OpeningBalance && j.SourceDocumentId != null)
            .Select(j => j.SourceDocumentId!.Value);
        var balances = (await db.OpeningBalances.AsNoTracking().Where(o => !withEntry.Contains(o.Id)).ToListAsync(cancellationToken)).Where(o => o.Amount > 0).ToList();
        foreach (var balance in balances)
        {
            var organizationId = await db.Branches.IgnoreQueryFilters().Where(b => b.Id == balance.BranchId).Select(b => b.OrganizationId).SingleAsync(cancellationToken);
            var accounts = await InventoryJournal.EnsureAccountsAsync(db, organizationId, cancellationToken);
            var bank = balance.BankAccountId is { } bankId ? await db.BankAccounts.IgnoreQueryFilters().SingleAsync(b => b.Id == bankId, cancellationToken) : null;
            var account = bank is null ? accounts[SystemAccounts.CashInShop] : bank.LedgerAccountId ?? accounts[SystemAccounts.Bank];
            var description = bank is null ? "Opening cash in the shop" : $"Opening balance of {bank.BankName} {bank.MaskedNumber}";
            var number = await InventoryJournal.PostToAccountsAsync(db, balance.BranchId, balance.AsOfDate, description, DocumentType.OpeningBalance, balance.Id,
                [(account, accounts[SystemAccounts.OpeningBalanceEquity], balance.Amount)], nowUtc, balance.RecordedByUserId, cancellationToken);
            AuditTrail.Record(db, nowUtc, balance.RecordedByUserId, username: null, AuditActions.OpeningMoneyPosted, nameof(OpeningBalance),
                balance.Id.ToString(), $"{description}: journal {number}, Rs {balance.Amount.ToString("N2", CultureInfo.InvariantCulture)}.");
        }

        return balances.Count;
    }
}
