using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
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

/// <summary>A bank account or wallet with its balance in the books.</summary>
/// <param name="Number">The bank account number with all but the last digits hidden; null for a wallet.</param>
public sealed record MoneyAccountItem(Guid AccountId, string Code, string Name, string? Number, decimal Balance, DateOnly? MatchedUntil)
{
    public override string ToString() => Name;
}

public sealed record NewBankAccount(string BankName, string AccountTitle, string AccountNumber, decimal OpeningBalance, DateOnly AsOf);

/// <summary>A way of paying and the account its money goes to.</summary>
public sealed record PaymentMethodAccount(Guid MethodId, string Name, Guid? AccountId, bool CanChange);

/// <summary>An entry of the account that was not on a bank statement yet. Above zero: money in.</summary>
public sealed record UnmatchedEntry(Guid LineId, DateOnly Date, string Number, string Description, decimal Amount);

/// <summary>What is needed to compare an account with the bank's statement.</summary>
/// <param name="MatchedBalance">The total of all entries found on earlier statements: the balance of the last one.</param>
public sealed record ReconciliationSheet(MoneyAccountItem Account, DateOnly StatementDate, decimal MatchedBalance, decimal BookBalance, IReadOnlyList<UnmatchedEntry> Entries);

public sealed record FinishReconciliationRequest(Guid AccountId, DateOnly StatementDate, decimal StatementBalance, IReadOnlyCollection<Guid> LineIds, string? Notes);

public sealed record ReconciliationItem(Guid Id, DateOnly StatementDate, decimal StatementBalance, decimal BookBalance, int Entries, string? Notes, DateTime CompletedAtUtc, string By,
    bool CanUndo);

/// <summary>The operations of <see cref="BankService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IBankService
{
    Task<IReadOnlyList<MoneyAccountItem>> GetAccountsAsync(CancellationToken cancellationToken = default);
    Task AddAsync(NewBankAccount request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaymentMethodAccount>> GetPaymentMethodsAsync(CancellationToken cancellationToken = default);
    Task SetPaymentMethodAccountAsync(Guid methodId, Guid accountId, CancellationToken cancellationToken = default);
    Task<ReconciliationSheet> GetSheetAsync(Guid accountId, DateOnly statementDate, CancellationToken cancellationToken = default);
    Task FinishAsync(FinishReconciliationRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReconciliationItem>> GetHistoryAsync(Guid accountId, CancellationToken cancellationToken = default);
    Task UndoLastAsync(Guid accountId, CancellationToken cancellationToken = default);
}

/// <summary>The shop's bank accounts and wallets, where each way of paying goes, and matching them with the bank's statements.</summary>
public sealed class BankService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<BankService> logger) : IBankService
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    public async Task<IReadOnlyList<MoneyAccountItem>> GetAccountsAsync(CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        return await ItemsAsync(db, (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id, cancellationToken);
    }

    /// <summary>Adds a bank account with its own account in the books, and what was in it when the shop started using the system.</summary>
    public async Task AddAsync(NewBankAccount request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        if (request.AsOf > Today)
        {
            throw new AppValidationException("The date of the opening balance cannot be in the future.");
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var bank = Guard.Domain(() => new BankAccount(context.Organization.Id, request.BankName, request.AccountTitle, request.AccountNumber));
        if (await db.BankAccounts.IgnoreQueryFilters().AnyAsync(b => b.OrganizationId == bank.OrganizationId && b.AccountNumber == bank.AccountNumber, cancellationToken))
        {
            throw new AppValidationException("This bank account was already added.");
        }

        db.BankAccounts.Add(bank);
        await OpeningMoneyAccounts.LinkBankAccountsAsync(db, context.Organization.Id, cancellationToken);
        db.OpeningBalances.Add(Guard.Domain(() => OpeningBalance.ForBank(context.Branch.Id, bank.Id, request.OpeningBalance, request.AsOf, Now, actor.User.Id)));
        AuditTrail.Record(db, Now, actor.Session, AuditActions.BankAccountAdded, nameof(BankAccount), bank.Id.ToString(), $"{bank.BankName} {bank.MaskedNumber}.");
        await db.SaveChangesAsync(cancellationToken);
        await OpeningMoneyAccounts.PostMissingAsync(db, Now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} added a bank account", actor.Session.Username);
    }

    /// <summary>The ways of paying and the account the money of each goes to. Cash always goes to the cash accounts.</summary>
    public async Task<IReadOnlyList<PaymentMethodAccount>> GetPaymentMethodsAsync(CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var methods = await db.PaymentMethods.AsNoTracking().Where(m => m.OrganizationId == organizationId && m.IsActive).OrderBy(m => m.SortOrder).ThenBy(m => m.Name)
            .ToListAsync(cancellationToken);
        return [.. methods.Where(m => GoesToBank(m.Kind)).Select(m => new PaymentMethodAccount(m.Id, m.Name, m.AccountId, userContext.HasPermission(Permissions.AccountsPostJournal)))];
    }

    /// <summary>Chooses the bank account or wallet a way of paying goes to from now on. Earlier entries stay where they are.</summary>
    public async Task SetPaymentMethodAccountAsync(Guid methodId, Guid accountId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var method = await db.PaymentMethods.SingleOrDefaultAsync(m => m.Id == methodId && m.OrganizationId == organizationId, cancellationToken)
            ?? throw new NotFoundException("This way of paying no longer exists.");
        var account = (await Ledger.AccountsAsync(db, organizationId, cancellationToken)).GetValueOrDefault(accountId);
        if (!GoesToBank(method.Kind) || account is not { IsActive: true, HasStatements: true })
        {
            throw new AppValidationException("Choose a bank account or wallet.");
        }

        if (method.AccountId == accountId)
        {
            return;
        }

        var bankId = await db.BankAccounts.Where(b => b.LedgerAccountId == accountId).Select(b => (Guid?)b.Id).FirstOrDefaultAsync(cancellationToken);
        method.LinkAccounts(accountId, bankId);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.PaymentMethodAccountChanged, nameof(PaymentMethod), method.Id.ToString(), $"{method.Name} goes to {account.Title}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ bank reconciliation

    /// <summary>The entries up to the statement's date that were not on an earlier statement.</summary>
    public async Task<ReconciliationSheet> GetSheetAsync(Guid accountId, DateOnly statementDate, CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        return await SheetAsync(db, accountId, statementDate, cancellationToken);
    }

    /// <summary>
    /// Finishes the comparison: the entries ticked, with those of earlier statements, must add up to the balance on the
    /// statement exactly. Something on the statement that is missing in the books (bank charges) is entered first.
    /// </summary>
    public async Task FinishAsync(FinishReconciliationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.LineIds);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        if (request.StatementDate > Today)
        {
            throw new AppValidationException("The statement date cannot be in the future.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var sheet = await SheetAsync(db, request.AccountId, request.StatementDate, cancellationToken);
        var ids = request.LineIds.ToHashSet();
        var ticked = sheet.Entries.Where(e => ids.Contains(e.LineId)).ToList();
        if (ticked.Count != ids.Count)
        {
            throw new AppValidationException("An entry you ticked is no longer open. Load the list again.");
        }

        if (await db.BankReconciliations.AnyAsync(r => r.AccountId == request.AccountId && r.StatementDate >= request.StatementDate, cancellationToken))
        {
            throw new AppValidationException("A statement of this date or a later one was already matched. Choose a later statement.");
        }

        var difference = request.StatementBalance - sheet.MatchedBalance - ticked.Sum(e => e.Amount);
        if (difference != 0)
        {
            throw new AppValidationException(
                $"There is still a difference of {Ledger.Rs(Math.Abs(difference))}. Tick every entry that is on the statement, and enter what is missing in the books (for example bank charges).");
        }

        var reconciliation = Guard.Domain(() => new BankReconciliation(request.AccountId, request.StatementDate, request.StatementBalance, sheet.BookBalance,
            ExpenseService.Text(request.Notes), Now, actor.User.Id, ids));
        db.BankReconciliations.Add(reconciliation);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.BankReconciled, nameof(BankReconciliation), reconciliation.Id.ToString(),
            $"{sheet.Account.Code} {sheet.Account.Name}: statement of {request.StatementDate:yyyy-MM-dd}, {ids.Count} entries matched.");
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new AppValidationException("Someone else matched this account at the same moment. Load the list again.", ex);
        }
    }

    /// <summary>The finished comparisons of an account, latest first.</summary>
    public async Task<IReadOnlyList<ReconciliationItem>> GetHistoryAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        var rows = await db.BankReconciliations.AsNoTracking().Where(r => r.AccountId == accountId).OrderByDescending(r => r.StatementDate).Take(200).Select(r => new
        {
            r.Id,
            r.StatementDate,
            r.StatementBalance,
            r.BookBalance,
            Lines = r.Lines.Count,
            r.Notes,
            r.CompletedAtUtc,
            By = db.Users.IgnoreQueryFilters().Where(u => u.Id == r.UserId).Select(u => u.DisplayName).FirstOrDefault(),
        }).ToListAsync(cancellationToken);
        return [.. rows.Select((r, i) => new ReconciliationItem(r.Id, r.StatementDate, r.StatementBalance, r.BookBalance, r.Lines, r.Notes, r.CompletedAtUtc, r.By ?? "Unknown",
            i == 0 && userContext.HasPermission(Permissions.AccountsPostJournal)))];
    }

    /// <summary>Unticks the entries of the latest statement, to match it again. It changes no posting.</summary>
    public async Task UndoLastAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        var last = await db.BankReconciliations.Include(r => r.Lines).Where(r => r.AccountId == accountId).OrderByDescending(r => r.StatementDate)
            .FirstOrDefaultAsync(cancellationToken) ?? throw new AppValidationException("No statement of this account was matched yet.");
        db.BankReconciliations.Remove(last);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.BankReconciliationUndone, nameof(BankReconciliation), last.Id.ToString(),
            $"Statement of {last.StatementDate:yyyy-MM-dd} with {last.Lines.Count} entries.");
        await db.SaveChangesAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ helpers

    private static bool GoesToBank(PaymentKind kind) => kind is PaymentKind.BankTransfer or PaymentKind.Card or PaymentKind.MobileWallet;

    internal static async Task<List<MoneyAccountItem>> ItemsAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        var accounts = await Ledger.AccountsAsync(db, organizationId, cancellationToken);
        var balances = await Ledger.BalancesAsync(db, null, cancellationToken);
        var banks = await db.BankAccounts.AsNoTracking().Where(b => b.OrganizationId == organizationId && b.LedgerAccountId != null).ToListAsync(cancellationToken);
        var matched = await db.BankReconciliations.AsNoTracking().GroupBy(r => r.AccountId).Select(g => new { g.Key, Last = g.Max(r => r.StatementDate) })
            .ToDictionaryAsync(g => g.Key, g => g.Last, cancellationToken);
        return [.. accounts.Values.Where(a => a.HasStatements && a.IsActive).Select(a =>
        {
            var bank = banks.FirstOrDefault(b => b.LedgerAccountId == a.Id);
            return new MoneyAccountItem(a.Id, a.Code, bank is null ? a.Name : $"{bank.BankName} {bank.MaskedNumber}", bank?.MaskedNumber, balances.GetValueOrDefault(a.Id),
                matched.TryGetValue(a.Id, out var date) ? date : null);
        })];
    }

    private static async Task<ReconciliationSheet> SheetAsync(IAppDbContext db, Guid accountId, DateOnly date, CancellationToken cancellationToken)
    {
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var account = (await ItemsAsync(db, organizationId, cancellationToken)).SingleOrDefault(a => a.AccountId == accountId)
            ?? throw new AppValidationException("Choose a bank account or wallet.");
        var rows = await (
            from l in db.JournalEntryLines.AsNoTracking()
            join j in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals j.Id
            where l.AccountId == accountId && j.Status == DocumentStatus.Posted
            select new { l.Id, j.EntryDate, j.PostedAtUtc, j.Number, j.Description, l.Debit, l.Credit, Matched = db.BankReconciliationLines.Any(r => r.JournalEntryLineId == l.Id) })
            .ToListAsync(cancellationToken);
        return new ReconciliationSheet(account, date, rows.Where(r => r.Matched).Sum(r => r.Debit - r.Credit), rows.Where(r => r.EntryDate <= date).Sum(r => r.Debit - r.Credit),
            [.. rows.Where(r => !r.Matched && r.EntryDate <= date).OrderBy(r => r.EntryDate).ThenBy(r => r.PostedAtUtc)
                .Select(r => new UnmatchedEntry(r.Id, r.EntryDate, r.Number ?? string.Empty, r.Description, r.Debit - r.Credit))]);
    }
}
