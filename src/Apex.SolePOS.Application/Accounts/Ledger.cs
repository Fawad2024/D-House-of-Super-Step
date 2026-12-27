using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Purchasing;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Accounts;

internal sealed record LedgerAccount(Guid Id, string Code, string Name, AccountType Type, bool IsSystem, bool IsActive)
{
    public AccountGroup Group { get; } = AccountGroups.Of(Code, Type);
    public bool IsMoney => Group == AccountGroup.CashAndBank;

    /// <summary>A bank account or wallet: it has statements to compare with, unlike the cash boxes.</summary>
    public bool HasStatements => IsMoney && Code is not (SystemAccounts.CashInShop or SystemAccounts.PettyCash);
    public bool IsProfitAndLoss => Type is AccountType.Income or AccountType.Expense;
    public string Title => $"{Code} {Name}";
}

/// <summary>The postings of one account on one day, from documents of one type.</summary>
internal sealed record DayTotal(Guid AccountId, DateOnly Date, DocumentType? Source, decimal Debit, decimal Credit)
{
    /// <summary>Debits less credits.</summary>
    public decimal Net => Debit - Credit;
}

/// <summary>Who may open the accounts, and which expense accounts are private to them.</summary>
internal static class AccountsAccess
{
    public const string PrivateName = "Private expenses (salaries and similar)";
    public const string PrivateText = "Private expense";

    /// <summary>Ledgers, statements and reports show the profit, so both permissions are needed.</summary>
    public static AuthenticatedUser DemandFigures(IUserContext userContext)
    {
        userContext.Demand(Permissions.AccountsViewFinancialReports);
        return userContext.Demand(Permissions.AccountsViewProfit);
    }

    /// <summary>The accounts of private expense categories this person may not see.</summary>
    public static async Task<HashSet<Guid>> HiddenAccountsAsync(IAppDbContext db, AuthenticatedUser user, CancellationToken cancellationToken)
    {
        var access = ExpenseAccess.Of(user);
        var categories = await db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking().Where(c => c.Privacy != ExpensePrivacy.Normal && c.AccountId != null)
            .Select(c => new { c.Privacy, AccountId = c.AccountId!.Value }).ToListAsync(cancellationToken);
        return [.. categories.Where(c => !access.CanSee(c.Privacy)).Select(c => c.AccountId)];
    }
}

/// <summary>Reads balances and movements from the posted journal entries: the one source of every figure in the accounts.</summary>
internal static class Ledger
{
    public static async Task<Dictionary<Guid, LedgerAccount>> AccountsAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken) =>
        (await db.Accounts.IgnoreQueryFilters().AsNoTracking().Where(a => a.OrganizationId == organizationId)
            .Select(a => new { a.Id, a.Code, a.Name, a.Type, a.IsSystem, a.IsActive }).ToListAsync(cancellationToken))
        .OrderBy(a => a.Code, StringComparer.Ordinal)
        .ToDictionary(a => a.Id, a => new LedgerAccount(a.Id, a.Code, a.Name, a.Type, a.IsSystem, a.IsActive));

    /// <summary>Debits less credits of every account up to and including <paramref name="to"/> (all time when null).</summary>
    public static Task<Dictionary<Guid, decimal>> BalancesAsync(IAppDbContext db, DateOnly? to, CancellationToken cancellationToken) =>
        BalancesAsync(db, to, branchIds: null, cancellationToken);

    /// <summary>The balances of some branches (every branch when <paramref name="branchIds"/> is null).</summary>
    public static async Task<Dictionary<Guid, decimal>> BalancesAsync(IAppDbContext db, DateOnly? to, IReadOnlyList<Guid>? branchIds, CancellationToken cancellationToken)
    {
        // Everything, less what does not count (drafts, later days, other branches): usually nothing or very little. The sum of
        // everything is read from one index, without looking up the entry of every line since the shop opened.
        var all = await TotalsAsync(db.JournalEntryLines.AsNoTracking(), cancellationToken);
        if (to is null && branchIds is null && !await db.JournalEntries.AnyAsync(j => j.Status != DocumentStatus.Posted, cancellationToken))
        {
            return all;
        }

        var without = db.JournalEntries.AsNoTracking().Where(j => j.Status != DocumentStatus.Posted);
        if (to is not null)
        {
            without = db.JournalEntries.AsNoTracking().Where(j => j.Status != DocumentStatus.Posted || j.EntryDate > to);
        }

        if (branchIds is not null)
        {
            without = to is null
                ? db.JournalEntries.AsNoTracking().Where(j => j.Status != DocumentStatus.Posted || !branchIds.Contains(j.BranchId))
                : db.JournalEntries.AsNoTracking().Where(j => j.Status != DocumentStatus.Posted || j.EntryDate > to || !branchIds.Contains(j.BranchId));
        }

        foreach (var (account, amount) in await TotalsAsync(
            from j in without
            join l in db.JournalEntryLines.AsNoTracking() on j.Id equals l.JournalEntryId
            select l, cancellationToken))
        {
            all[account] = all.GetValueOrDefault(account) - amount;
        }

        return all;

        static async Task<Dictionary<Guid, decimal>> TotalsAsync(IQueryable<JournalEntryLine> lines, CancellationToken cancellationToken) =>
            (await lines.GroupBy(l => l.AccountId).Select(g => new { g.Key, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) })
                .ToListAsync(cancellationToken)).ToDictionary(g => g.Key, g => g.Debit - g.Credit);
    }

    /// <summary>What happened in each account on each day of a period, by type of document.</summary>
    public static async Task<List<DayTotal>> MovementsAsync(IAppDbContext db, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var rows = await (
            from l in db.JournalEntryLines.AsNoTracking()
            join j in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals j.Id
            where j.Status == DocumentStatus.Posted && j.EntryDate >= @from && j.EntryDate <= to
            group l by new { l.AccountId, j.EntryDate, j.SourceDocumentType } into g
            select new { g.Key.AccountId, g.Key.EntryDate, g.Key.SourceDocumentType, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new DayTotal(r.AccountId, r.EntryDate, r.SourceDocumentType, r.Debit, r.Credit))];
    }

    /// <summary>
    /// Income and expense of each account on each day of a period, without year-closing entries: one row per account and
    /// day, added up by the database. Enough for every profit figure (discounts are already taken off the sales). The other
    /// accounts are left out here and not by the database, which would otherwise read these accounts back to the first day.
    /// </summary>
    public static async Task<List<DayTotal>> ProfitMovementsAsync(IAppDbContext db, DateOnly from, DateOnly to, IReadOnlyList<Guid>? branchIds,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from l in db.JournalEntryLines.AsNoTracking()
            join j in db.JournalEntries.AsNoTracking().InBranches(branchIds) on l.JournalEntryId equals j.Id
            where j.Status == DocumentStatus.Posted && j.EntryDate >= @from && j.EntryDate <= to && j.SourceDocumentType != DocumentType.YearClosing
            group l by new { l.AccountId, j.EntryDate } into g
            select new { g.Key.AccountId, g.Key.EntryDate, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) })
            .ToListAsync(cancellationToken);
        var kept = await db.Accounts.IgnoreQueryFilters().Where(a => a.Type == AccountType.Income || a.Type == AccountType.Expense).Select(a => a.Id).ToHashSetAsync(cancellationToken);
        return [.. rows.Where(r => kept.Contains(r.AccountId)).Select(r => new DayTotal(r.AccountId, r.EntryDate, null, r.Debit, r.Credit))];
    }

    /// <summary>The documents of some branches (of every branch when <paramref name="branchIds"/> is null).</summary>
    public static IQueryable<T> InBranches<T>(this IQueryable<T> documents, IReadOnlyList<Guid>? branchIds)
        where T : PostableDocument => branchIds is null ? documents : documents.Where(d => branchIds.Contains(d.BranchId));

    /// <summary>
    /// The discounts given on each day, without the sales tax in them. Sales are posted after discount, so this is only
    /// added back to show gross sales; it never changes the profit.
    /// </summary>
    public static async Task<Dictionary<DateOnly, decimal>> DiscountsAsync(IAppDbContext db, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var rows = await (
            from l in db.SaleLines.AsNoTracking()
            join s in db.Sales.AsNoTracking() on l.SaleId equals s.Id
            where s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to && (l.DiscountAmount != 0m || l.BillDiscountShare != 0m)
            select new { s.BusinessDate, l.DiscountAmount, l.BillDiscountShare, l.TaxRatePercent, l.TaxIncluded, s.DiscountTax }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.BusinessDate)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.TaxIncluded && r.DiscountTax == DiscountTaxTreatment.AfterDiscount
                ? ProfitFigures.WithoutTax(r.DiscountAmount + r.BillDiscountShare, r.TaxRatePercent)
                : r.DiscountAmount + r.BillDiscountShare)); // no tax in it: the price had none, or the tax was charged on the full price
    }

    /// <summary>The profit of every day of a period on which something was posted. Year-closing entries are not profit or loss.</summary>
    public static async Task<SortedDictionary<DateOnly, ProfitFigures>> ProfitByDayAsync(IAppDbContext db, IReadOnlyDictionary<Guid, LedgerAccount> accounts,
        DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var movements = await MovementsAsync(db, from, to, cancellationToken);
        var discounts = await DiscountsAsync(db, from, to, cancellationToken);
        return new SortedDictionary<DateOnly, ProfitFigures>(movements.Where(m => accounts.TryGetValue(m.AccountId, out var a) && a.IsProfitAndLoss)
            .GroupBy(m => m.Date).ToDictionary(g => g.Key, g => Profit(g, accounts, discounts.GetValueOrDefault(g.Key))));
    }

    public static ProfitFigures Profit(IEnumerable<DayTotal> movements, IReadOnlyDictionary<Guid, LedgerAccount> accounts, decimal discounts)
    {
        var byGroup = movements.Where(m => m.Source != DocumentType.YearClosing && accounts.TryGetValue(m.AccountId, out var a) && a.IsProfitAndLoss)
            .GroupBy(m => accounts[m.AccountId] is { Code: SystemAccounts.SalesReturns } ? (AccountGroup?)null : accounts[m.AccountId].Group)
            .Select(g => (Group: g.Key, Net: g.Sum(m => m.Net))).ToList();
        decimal Debit(AccountGroup? group) => byGroup.Where(g => g.Group == group).Sum(g => g.Net);
        return new ProfitFigures(
            GrossSales: -Debit(AccountGroup.Sales) + discounts,
            Discounts: discounts,
            Returns: Debit(null),
            CostOfGoodsSold: Debit(AccountGroup.CostOfSales),
            OperatingExpenses: Debit(AccountGroup.OperatingExpenses),
            OtherIncome: -Debit(AccountGroup.OtherIncome),
            OtherExpenses: Debit(AccountGroup.OtherExpenses),
            IncomeTax: Debit(AccountGroup.IncomeTax));
    }

    public static ProfitFigures Sum(IEnumerable<ProfitFigures> figures) => figures.Aggregate(ProfitFigures.Zero, ProfitFigures.Add);

    /// <summary>The code and id of every account of the organization the application posts to.</summary>
    public static LedgerAccount ByCode(IReadOnlyDictionary<Guid, LedgerAccount> accounts, string code) => accounts.Values.First(a => a.Code == code);

    public static string Day(DateOnly date) => date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);

    public static string Rs(decimal amount) => ShiftService.Rs(amount);

    /// <summary>Where an entry comes from, in plain words.</summary>
    public static string SourceName(DocumentType? source) => source switch
    {
        DocumentType.Sale => "Sale",
        DocumentType.SaleReturn => "Return or exchange",
        DocumentType.Loyalty => "Loyalty points",
        DocumentType.GoodsReceipt => "Goods received",
        DocumentType.PurchaseInvoice => "Supplier bill",
        DocumentType.PurchaseReturn => "Return to supplier",
        DocumentType.SupplierPayment => "Supplier payment",
        DocumentType.CustomerPayment => "Customer payment",
        DocumentType.CustomerAccount => "Customer account",
        DocumentType.GiftCard => "Gift card",
        DocumentType.Expense => "Expense",
        DocumentType.StockAdjustment => "Stock adjustment",
        DocumentType.StockTransfer => "Stock transfer",
        DocumentType.StockCount => "Stock count",
        DocumentType.CashierShift => "Cash and shifts",
        DocumentType.OpeningBalance => "Opening balance",
        DocumentType.JournalEntry => "Owner's money",
        DocumentType.JournalVoucher => "Journal voucher",
        DocumentType.PaymentVoucher => "Payment voucher",
        DocumentType.ReceiptVoucher => "Receipt voucher",
        DocumentType.ContraVoucher => "Contra voucher",
        DocumentType.YearClosing => "Year closing",
        _ => "Entry",
    };
}

/// <summary>
/// Cash that an entry made in Accounts puts into the open drawer of this computer. The entry itself has the journal;
/// the drawer entry only makes the shift expect the cash. Both carry the same key, which links them.
/// </summary>
internal static class AccountsDrawer
{
    public static async Task PutInAsync(IAppDbContext db, BranchContext context, decimal amount, string reason, string? reference, Guid key, DateOnly date, DateOnly today,
        Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        if (date != today)
        {
            throw new AppValidationException("Cash goes into the drawer today, so the date must be today.");
        }

        var open = await ShiftService.OpenHereAsync(db, context.Branch, cancellationToken)
            ?? throw new AppValidationException("No shift is open on this computer, so cash cannot be put into the drawer. Open a shift on the Cash and Shifts page first.");
        db.CashMovements.Add(Guard.Domain(() => new CashMovement(open.Shift.Id, CashMovementType.FromAccounts, amount, Short(reason, CashMovement.ReasonMaxLength),
            reference is null ? null : Short(reference, CashMovement.ReferenceMaxLength), now, userId, key, approvalId: null)));
    }

    /// <summary>
    /// A supplier paid in cash while a shift is open here is paid from its drawer, so the shift expects less cash. With no
    /// open shift (or an earlier date) only the Cash in shop account changes. The payment's id links the two.
    /// </summary>
    public static async Task PaySupplierAsync(IAppDbContext db, BranchContext context, SupplierPayment payment, string reason, DateOnly today, Guid userId, DateTime now,
        CancellationToken cancellationToken)
    {
        if (payment.PaymentDate != today || await ShiftService.OpenHereAsync(db, context.Branch, cancellationToken) is not { } open)
        {
            return;
        }

        await ShiftService.EnsureDrawerCashAsync(db, open.Shift.Id, payment.Amount, cancellationToken);
        db.CashMovements.Add(Guard.Domain(() => new CashMovement(open.Shift.Id, CashMovementType.SupplierPayment, payment.Amount, Short(reason, CashMovement.ReasonMaxLength),
            payment.Reference is null ? null : Short(payment.Reference, CashMovement.ReferenceMaxLength), now, userId, payment.Id, approvalId: null)));
    }

    /// <summary>Undoes the drawer entry of a document in the drawer that is open now. Does nothing when it had no drawer cash.</summary>
    public static async Task TakeBackAsync(IAppDbContext db, BranchContext context, Guid key, string reason, Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        if (await db.CashMovements.AsNoTracking().SingleOrDefaultAsync(m => m.IdempotencyKey == key && (m.Type == CashMovementType.FromAccounts || m.Type == CashMovementType.SupplierPayment),
                cancellationToken) is not { } movement)
        {
            return;
        }

        var open = await ShiftService.OpenHereAsync(db, context.Branch, cancellationToken)
            ?? throw new AppValidationException("The cash went through the drawer, so it goes back the same way. Open a shift on the Cash and Shifts page first.");
        if (CashMovement.BringsCashIn(movement.Type))
        {
            await ShiftService.EnsureDrawerCashAsync(db, open.Shift.Id, movement.Amount, cancellationToken);
        }

        db.CashMovements.Add(Guard.Domain(() =>
            CashMovement.Reversal(movement, Short(reason, CashMovement.ReasonMaxLength), now, userId, Guid.CreateVersion7(), approvalId: null, open.Shift.Id)));
    }

    private static string Short(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}
