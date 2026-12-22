using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Accounts;

/// <summary>One account of a voucher. A payment fills the debit, a receipt the credit; a journal voucher either.</summary>
public sealed record VoucherLineInput(Guid AccountId, decimal Debit, decimal Credit, string? Memo = null);

/// <param name="MoneyAccountId">The bank account, wallet or cash a payment leaves or a receipt enters (other kinds: null).</param>
/// <param name="Lines">
/// Payment and receipt: what it was for. Contra: one credit (from) and one debit (to). Opening: the balances, without
/// the opening balance equity line, which is added by itself.
/// </param>
public sealed record VoucherRequest(Guid IdempotencyKey, VoucherKind Kind, DateOnly Date, string Description, string? Party, string? Reference, Guid? MoneyAccountId,
    IReadOnlyList<VoucherLineInput> Lines);

public sealed record VoucherResult(Guid Id, string Number, string JournalNumber);

/// <summary>An account offered in a voucher.</summary>
public sealed record AccountOption(Guid Id, string Code, string Name, AccountGroup Group)
{
    public override string ToString() => $"{Code}  {Name}";
}

/// <param name="Money">Where the money of a payment, receipt or contra voucher can come from or go to.</param>
/// <param name="Accounts">What it can be for.</param>
public sealed record VoucherAccounts(IReadOnlyList<AccountOption> Money, IReadOnlyList<AccountOption> Accounts);

public sealed record VoucherItem(Guid Id, VoucherKind Kind, string Number, DateOnly Date, string Description, string? Party, string? Reference, decimal Amount,
    string JournalNumber, string EnteredBy, bool IsReversal, bool IsReversed);

public sealed record VoucherDetailLine(string Account, decimal Debit, decimal Credit, string? Memo);

public sealed record VoucherDetails(VoucherItem Item, IReadOnlyList<VoucherDetailLine> Lines);

/// <summary>The operations of <see cref="VoucherService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IVoucherService
{
    Task<VoucherAccounts> GetAccountsAsync(VoucherKind kind, CancellationToken cancellationToken = default);
    Task<VoucherResult> PostAsync(VoucherRequest request, CancellationToken cancellationToken = default);
    Task<VoucherResult> ReverseAsync(Guid voucherId, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<VoucherItem>> GetListAsync(DateOnly from, DateOnly to, VoucherKind? kind = null, CancellationToken cancellationToken = default);
    Task<VoucherDetails> GetAsync(Guid voucherId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Journal, payment, receipt, contra and opening vouchers: the entries an accountant makes by hand. Each is posted at
/// once as a balanced journal entry. Accounts that must agree with a list kept elsewhere (stock, customers, suppliers…)
/// cannot be used, so the books and the lists never drift apart.
/// </summary>
public sealed class VoucherService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<VoucherService> logger) : IVoucherService
{
    public const int MaxLines = 50;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    public static string NameOf(VoucherKind kind) => kind switch
    {
        VoucherKind.Payment => "Payment voucher",
        VoucherKind.Receipt => "Receipt voucher",
        VoucherKind.Contra => "Contra voucher",
        VoucherKind.Opening => "Opening balances",
        _ => "Journal voucher",
    };

    /// <summary>The accounts that can be used in a kind of voucher.</summary>
    public async Task<VoucherAccounts> GetAccountsAsync(VoucherKind kind, CancellationToken cancellationToken = default)
    {
        var user = userContext.Demand(Permissions.AccountsPostJournal);
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var accounts = await Ledger.AccountsAsync(db, context.Organization.Id, cancellationToken);
        var rules = await RulesAsync(db, user, cancellationToken);
        AccountOption Option(LedgerAccount a) => new(a.Id, a.Code, a.Name, a.Group);
        var money = kind is VoucherKind.Journal or VoucherKind.Opening
            ? []
            : accounts.Values.Where(a => a.IsActive && a.IsMoney && (kind != VoucherKind.Payment || a.Code != SystemAccounts.CashInShop)).Select(Option).ToList();
        return new VoucherAccounts(money, kind == VoucherKind.Contra ? money : [.. accounts.Values.Where(a => a.IsActive && rules.WhyNot(a, kind) is null).Select(Option)]);
    }

    /// <summary>Posts a voucher with its journal entry. The same key is posted once: sending it again returns the first voucher.</summary>
    public async Task<VoucherResult> PostAsync(VoucherRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ExpenseService.CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        if (await ByKeyAsync(db, request.IdempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        if (!Enum.IsDefined(request.Kind))
        {
            throw new AppValidationException("Choose the type of voucher.");
        }

        if (request.Date > Today || request.Date < Today.AddYears(-10))
        {
            throw new AppValidationException("Check the date: it cannot be in the future.");
        }

        var description = ExpenseService.Text(request.Description) ?? throw new AppValidationException("Say what the voucher is for.");
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        VoucherResult result;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var accounts = await Ledger.AccountsAsync(db, context.Organization.Id, cancellationToken);
            var lines = Lines(request, accounts, await RulesAsync(db, actor.Session, cancellationToken));
            var total = lines.Sum(l => l.Debit);
            var id = Guid.CreateVersion7();
            try
            {
                await MoveCashAsync(db, context, request, lines, accounts, description, actor.User.Id, cancellationToken);
                var number = await StockService.NextNumberAsync(db, context.Branch.Id, SequenceOf(request.Kind), cancellationToken);
                var entry = Guard.Domain(() =>
                {
                    var created = new JournalEntry(context.Branch.Id, request.Date, Short($"{number}: {description}", JournalEntry.DescriptionMaxLength), SourceOf(request.Kind), id);
                    foreach (var line in lines)
                    {
                        _ = line.Debit > 0 ? created.Debit(line.AccountId, line.Debit, line.Memo) : created.Credit(line.AccountId, line.Credit, line.Memo);
                    }

                    return created;
                });
                var journal = await InventoryJournal.PostEntryAsync(db, entry, Now, actor.User.Id, cancellationToken);
                db.AccountVouchers.Add(Guard.Domain(() => new AccountVoucher(id, context.Branch.Id, request.Kind, number, request.Date, description,
                    ExpenseService.Text(request.Party), ExpenseService.Text(request.Reference), total, entry.Id, null, Now, actor.User.Id, request.IdempotencyKey)));
                AuditTrail.Record(db, Now, actor.Session, AuditActions.VoucherPosted, nameof(AccountVoucher), id.ToString(),
                    $"{NameOf(request.Kind)} {number} of {request.Date:yyyy-MM-dd}; journal {journal}.")
                    .With(newValues: AuditValues.Of(("Number", number), ("Journal", journal), ("Date", request.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
                        ("Amount", total)), reason: description);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                result = new VoucherResult(id, number, journal);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                return await AfterConflictAsync(request.IdempotencyKey, ex, cancellationToken);
            }
        }

        logger.LogInformation("{User} posted voucher {Number}", actor.Session.Username, result.Number);
        return result;
    }

    /// <summary>Takes a voucher back with a reversing voucher. The first one stays; each voucher is reversed at most once.</summary>
    public async Task<VoucherResult> ReverseAsync(Guid voucherId, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        ExpenseService.CheckKey(idempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        if (await ByKeyAsync(db, idempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var why = ExpenseService.Text(reason) ?? throw new AppValidationException("Say why the voucher is reversed.");
        var original = await db.AccountVouchers.AsNoTracking().SingleOrDefaultAsync(v => v.Id == voucherId, cancellationToken)
            ?? throw new NotFoundException("The voucher no longer exists.");
        if (original.IsReversal)
        {
            throw new AppValidationException("A reversal cannot itself be reversed. Enter the voucher again instead.");
        }

        if (await db.AccountVouchers.AnyAsync(v => v.ReversesVoucherId == original.Id, cancellationToken))
        {
            throw new AppValidationException($"{original.Number} was already reversed.");
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var date = Today < original.Date ? original.Date : Today;
        VoucherResult result;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                var id = Guid.CreateVersion7();
                var number = await StockService.NextNumberAsync(db, original.BranchId, SequenceOf(original.Kind), cancellationToken);
                await AccountsDrawer.TakeBackAsync(db, context, original.IdempotencyKey, $"{original.Number} reversed by {number}", actor.User.Id, Now, cancellationToken);
                var entry = await InventoryJournal.ReverseEntryAsync(db, original.JournalEntryId, date, $"{number}: reversal of {original.Number} - {why}", Now, actor.User.Id,
                    cancellationToken);
                db.AccountVouchers.Add(Guard.Domain(() => new AccountVoucher(id, original.BranchId, original.Kind, number, date,
                    Short($"Reversal of {original.Number}: {why}", AccountVoucher.DescriptionMaxLength), original.Party, original.Reference, original.Amount, entry.Id,
                    original.Id, Now, actor.User.Id, idempotencyKey)));
                AuditTrail.Record(db, Now, actor.Session, AuditActions.VoucherReversed, nameof(AccountVoucher), original.Id.ToString(),
                    $"{original.Number} reversed by {number}: {why}");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                result = new VoucherResult(id, number, entry.Number!);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                return await AfterConflictAsync(idempotencyKey, ex, cancellationToken);
            }
        }

        logger.LogInformation("{User} reversed voucher {Number} with {Reversal}", actor.Session.Username, original.Number, result.Number);
        return result;
    }

    /// <summary>The vouchers of a period, latest first.</summary>
    public async Task<IReadOnlyList<VoucherItem>> GetListAsync(DateOnly from, DateOnly to, VoucherKind? kind = null, CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        return await ItemsAsync(db, db.AccountVouchers.AsNoTracking().Where(v => v.Date >= from && v.Date <= to && (kind == null || v.Kind == kind)), cancellationToken);
    }

    /// <summary>A voucher with its accounts, for the screen and the printed voucher.</summary>
    public async Task<VoucherDetails> GetAsync(Guid voucherId, CancellationToken cancellationToken = default)
    {
        var user = AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        var item = (await ItemsAsync(db, db.AccountVouchers.AsNoTracking().Where(v => v.Id == voucherId), cancellationToken)).SingleOrDefault()
            ?? throw new NotFoundException("The voucher no longer exists.");
        var entryId = await db.AccountVouchers.AsNoTracking().Where(v => v.Id == voucherId).Select(v => v.JournalEntryId).SingleAsync(cancellationToken);
        var hidden = await AccountsAccess.HiddenAccountsAsync(db, user, cancellationToken);
        var accounts = await Ledger.AccountsAsync(db, (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id, cancellationToken);
        var lines = await db.JournalEntryLines.AsNoTracking().Where(l => l.JournalEntryId == entryId).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        return new VoucherDetails(item, [.. lines.Select(l => hidden.Contains(l.AccountId)
            ? new VoucherDetailLine(AccountsAccess.PrivateText, l.Debit, l.Credit, null)
            : new VoucherDetailLine(accounts[l.AccountId].Title, l.Debit, l.Credit, l.Memo))]);
    }

    // ------------------------------------------------------------------ rules

    private sealed record Rules(HashSet<Guid> Hidden, HashSet<Guid> ExpenseAccounts)
    {
        /// <summary>Why an account cannot be used as "what it was for" in this kind of voucher, or null when it can.</summary>
        public string? WhyNot(LedgerAccount account, VoucherKind kind)
        {
            if (ControlAccounts.WhyBlocked(account.Code) is { } reason)
            {
                return reason;
            }

            if (Hidden.Contains(account.Id))
            {
                return "You may not see this account.";
            }

            return kind switch
            {
                VoucherKind.Payment or VoucherKind.Receipt when account.IsMoney => "Use a contra voucher to move money between the shop's own accounts.",
                VoucherKind.Payment or VoucherKind.Receipt when account.Code is SystemAccounts.OwnersCapital or SystemAccounts.OwnersDrawings =>
                    "Enter it under Owner's money on the Expenses page.",
                VoucherKind.Payment when ExpenseAccounts.Contains(account.Id) => "Enter it on the Expenses page, so that it also appears in the expense reports.",
                VoucherKind.Opening when account.IsProfitAndLoss => "Opening balances are what the shop had and owed, not income or expenses.",
                VoucherKind.Opening when account.Code == SystemAccounts.OpeningBalanceEquity => "This side is added by itself.",
                _ => null,
            };
        }
    }

    private static async Task<Rules> RulesAsync(IAppDbContext db, AuthenticatedUser user, CancellationToken cancellationToken) =>
        new(await AccountsAccess.HiddenAccountsAsync(db, user, cancellationToken),
            [.. await db.ExpenseCategories.AsNoTracking().Where(c => c.AccountId != null).Select(c => c.AccountId!.Value).ToListAsync(cancellationToken)]);

    /// <summary>The complete, balanced lines of the voucher, with the money or opening equity side added.</summary>
    private static List<VoucherLineInput> Lines(VoucherRequest request, Dictionary<Guid, LedgerAccount> accounts, Rules rules)
    {
        var lines = (request.Lines ?? []).Where(l => l.Debit != 0 || l.Credit != 0).ToList();
        if (lines.Count is 0 or > MaxLines)
        {
            throw new AppValidationException(lines.Count == 0 ? "Choose an account and type its amount." : $"A voucher can have at most {MaxLines} lines.");
        }

        LedgerAccount Account(Guid? id) => id is { } key && accounts.TryGetValue(key, out var found) && found.IsActive
            ? found
            : throw new AppValidationException("Choose the account of every line.");

        foreach (var line in lines)
        {
            if (line.Debit < 0 || line.Credit < 0 || (line.Debit > 0 && line.Credit > 0))
            {
                throw new AppValidationException("Each line has either a debit or a credit, above zero.");
            }

            ExpenseService.CheckAmount(line.Debit + line.Credit);
            var account = Account(line.AccountId);
            if (request.Kind == VoucherKind.Contra)
            {
                if (!account.IsMoney)
                {
                    throw new AppValidationException("A contra voucher moves money between the shop's own cash, wallets and bank accounts only.");
                }
            }
            else if (rules.WhyNot(account, request.Kind) is { } reason)
            {
                throw new AppValidationException($"{account.Title} cannot be used here. {reason}");
            }
        }

        switch (request.Kind)
        {
            case VoucherKind.Payment or VoucherKind.Receipt:
            {
                var money = Account(request.MoneyAccountId);
                if (!money.IsMoney)
                {
                    throw new AppValidationException("Choose the bank account, wallet or cash.");
                }

                var pays = request.Kind == VoucherKind.Payment;
                if (pays && money.Code == SystemAccounts.CashInShop)
                {
                    throw new AppValidationException("Cash leaves the drawer on the Cash and Shifts page (as an expense, to petty cash or to the bank). Pay from petty cash, a wallet or a bank account.");
                }

                // A negative part (for example tax held back) is possible, as long as the voucher still pays or receives money.
                var total = lines.Sum(l => pays ? l.Debit - l.Credit : l.Credit - l.Debit);
                if (total <= 0)
                {
                    throw new AppValidationException(pays ? "The amount paid must be above zero." : "The amount received must be above zero.");
                }

                lines.Add(pays ? new VoucherLineInput(money.Id, 0, total) : new VoucherLineInput(money.Id, total, 0));
                break;
            }

            case VoucherKind.Contra:
                if (lines.Count != 2 || lines.Count(l => l.Debit > 0) != 1 || lines[0].AccountId == lines[1].AccountId)
                {
                    throw new AppValidationException("Choose two different accounts: where the money comes from and where it goes.");
                }

                if (accounts[lines.Single(l => l.Credit > 0).AccountId].Code == SystemAccounts.CashInShop)
                {
                    throw new AppValidationException("Cash leaves the drawer on the Cash and Shifts page (to petty cash or to the bank).");
                }

                break;

            case VoucherKind.Opening:
            {
                var difference = lines.Sum(l => l.Debit - l.Credit);
                if (difference != 0)
                {
                    var equity = Ledger.ByCode(accounts, SystemAccounts.OpeningBalanceEquity).Id;
                    lines.Add(difference > 0 ? new VoucherLineInput(equity, 0, difference) : new VoucherLineInput(equity, -difference, 0));
                }

                break;
            }
        }

        var (debit, credit) = (lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        return debit == credit
            ? lines
            : throw new AppValidationException($"The debits ({Ledger.Rs(debit)}) and the credits ({Ledger.Rs(credit)}) must be equal. The difference is {Ledger.Rs(Math.Abs(debit - credit))}.");
    }

    /// <summary>Puts cash received into the open drawer, and refuses to spend more petty cash than there is.</summary>
    private async Task MoveCashAsync(IAppDbContext db, BranchContext context, VoucherRequest request, List<VoucherLineInput> lines,
        Dictionary<Guid, LedgerAccount> accounts, string description, Guid userId, CancellationToken cancellationToken)
    {
        if (request.Kind is VoucherKind.Journal or VoucherKind.Opening)
        {
            return;
        }

        foreach (var line in lines)
        {
            switch (accounts[line.AccountId].Code)
            {
                case SystemAccounts.CashInShop:
                    await AccountsDrawer.PutInAsync(db, context, line.Debit, description, ExpenseService.Text(request.Party) ?? ExpenseService.Text(request.Reference),
                        request.IdempotencyKey, request.Date, Today, userId, Now, cancellationToken);
                    break;
                case SystemAccounts.PettyCash when line.Credit > 0:
                    await ExpensePosting.EnsurePettyCashAsync(db, context.Branch.Id, line.AccountId, line.Credit, cancellationToken);
                    break;
            }
        }
    }

    private static DocumentType SequenceOf(VoucherKind kind) => kind switch
    {
        VoucherKind.Payment => DocumentType.PaymentVoucher,
        VoucherKind.Receipt => DocumentType.ReceiptVoucher,
        VoucherKind.Contra => DocumentType.ContraVoucher,
        _ => DocumentType.JournalVoucher,
    };

    private static DocumentType SourceOf(VoucherKind kind) => kind == VoucherKind.Opening ? DocumentType.OpeningBalance : SequenceOf(kind);

    // ------------------------------------------------------------------ helpers

    private static Task<VoucherResult?> ByKeyAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken) =>
        db.AccountVouchers.AsNoTracking().Where(v => v.IdempotencyKey == key)
            .Select(v => (VoucherResult?)new VoucherResult(v.Id, v.Number, db.JournalEntries.Where(j => j.Id == v.JournalEntryId).Select(j => j.Number!).First()))
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<VoucherResult> AfterConflictAsync(Guid key, DbUpdateException ex, CancellationToken cancellationToken)
    {
        await using var fresh = dbFactory.CreateDbContext();
        return await ByKeyAsync(fresh, key, cancellationToken)
            ?? throw new AppValidationException("Someone else saved at the same moment. Nothing was recorded; please try again.", ex);
    }

    private static async Task<List<VoucherItem>> ItemsAsync(IAppDbContext db, IQueryable<AccountVoucher> vouchers, CancellationToken cancellationToken)
    {
        var rows = await vouchers.Select(v => new
        {
            Voucher = v,
            Journal = db.JournalEntries.Where(j => j.Id == v.JournalEntryId).Select(j => j.Number).FirstOrDefault(),
            By = db.Users.IgnoreQueryFilters().Where(u => u.Id == v.UserId).Select(u => u.DisplayName).FirstOrDefault(),
            Reversed = db.AccountVouchers.Any(r => r.ReversesVoucherId == v.Id),
        }).ToListAsync(cancellationToken);
        return [.. rows.OrderByDescending(r => r.Voucher.Date).ThenByDescending(r => r.Voucher.RecordedAtUtc).Select(r => new VoucherItem(r.Voucher.Id, r.Voucher.Kind,
            r.Voucher.Number, r.Voucher.Date, r.Voucher.Description, r.Voucher.Party, r.Voucher.Reference, r.Voucher.Amount, r.Journal ?? string.Empty, r.By ?? "Unknown",
            r.Voucher.IsReversal, r.Reversed))];
    }

    private static string Short(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}
