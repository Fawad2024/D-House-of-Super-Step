using System.Globalization;
using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Accounts;

public sealed record GiftCardItem(Guid Id, string CardNumber, decimal Balance, DateOnly IssuedOn, DateOnly? ExpiresOn, string? Customer, bool IsActive, bool IsExpired);

/// <param name="CardNumber">The number printed on the card, or null to have one made up.</param>
public sealed record SellGiftCardRequest(Guid IdempotencyKey, string? CardNumber, decimal Amount, Guid PaymentMethodId, string? Reference, DateOnly? ExpiresOn, Guid? CustomerId);

public sealed record TopUpGiftCardRequest(Guid IdempotencyKey, Guid CardId, decimal Amount, Guid PaymentMethodId, string? Reference);

/// <param name="PayBackMethodId">How the money left on the card is paid back, or null when the shop keeps it (the card expired).</param>
public sealed record EndGiftCardRequest(Guid IdempotencyKey, Guid CardId, string? Reason, Guid? PayBackMethodId, CashSource? PayBackCash, string? Reference);

/// <param name="Change">Put on the card (+) or used (−).</param>
public sealed record GiftCardHistoryRow(DateTime AtUtc, string What, decimal Change, decimal BalanceAfter, string? Sale, string? By);

public sealed record GiftCardResult(Guid CardId, string CardNumber, decimal Balance, string JournalNumber);

/// <summary>The operations of <see cref="GiftCardService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IGiftCardService
{
    Task<IReadOnlyList<GiftCardItem>> GetListAsync(string? search = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GiftCardHistoryRow>> GetHistoryAsync(Guid cardId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExpensePaymentOption>> GetPayBackOptionsAsync(CancellationToken cancellationToken = default);
    Task<GiftCardResult> SellAsync(SellGiftCardRequest request, CancellationToken cancellationToken = default);
    Task<GiftCardResult> TopUpAsync(TopUpGiftCardRequest request, CancellationToken cancellationToken = default);
    Task<GiftCardResult> EndAsync(EndGiftCardRequest request, CancellationToken cancellationToken = default);
    Task<(decimal Cards, decimal Account)> ReconcileAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Gift cards. Selling one is not a sale: the money received is owed to the card holder (a liability) until the card is
/// used at the till. What is left on a card that ends is either paid back or becomes other income.
/// </summary>
public sealed class GiftCardService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<GiftCardService> logger) : IGiftCardService
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    private void DemandRead()
    {
        if (!userContext.HasPermission(Permissions.AccountsReceivePayments))
        {
            AccountsAccess.DemandFigures(userContext);
        }
    }

    /// <summary>The gift cards, latest first; without <paramref name="search"/> only those with money on them.</summary>
    public async Task<IReadOnlyList<GiftCardItem>> GetListAsync(string? search = null, CancellationToken cancellationToken = default)
    {
        DemandRead();
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var text = ExpenseService.Text(search)?.ToUpperInvariant();
        var query = db.GiftCards.AsNoTracking().Where(g => g.OrganizationId == organizationId);
        query = text is null ? query.Where(g => g.Balance > 0m) : query.Where(g => g.CardNumber.Contains(text));
        var today = Today;
        var rows = await query.OrderByDescending(g => g.IssuedOn).ThenByDescending(g => g.Id).Take(500).Select(g => new
        {
            g.Id,
            g.CardNumber,
            g.Balance,
            g.IssuedOn,
            g.ExpiresOn,
            g.Status,
            Customer = db.Customers.IgnoreQueryFilters().Where(c => c.Id == g.CustomerId).Select(c => c.Name).FirstOrDefault(),
        }).ToListAsync(cancellationToken);
        return [.. rows.Select(g => new GiftCardItem(g.Id, g.CardNumber, g.Balance, g.IssuedOn, g.ExpiresOn, g.Customer, g.Status == GiftCardStatus.Active, g.ExpiresOn < today))];
    }

    /// <summary>Everything that happened to one card, latest first, with the balance after each.</summary>
    public async Task<IReadOnlyList<GiftCardHistoryRow>> GetHistoryAsync(Guid cardId, CancellationToken cancellationToken = default)
    {
        DemandRead();
        await using var db = dbFactory.CreateDbContext();
        var rows = await db.GiftCardTransactions.AsNoTracking().Where(t => t.GiftCardId == cardId).OrderByDescending(t => t.OccurredAtUtc).ThenByDescending(t => t.Id).Take(500)
            .Select(t => new
            {
                Row = t,
                Sale = db.Sales.Where(s => s.Id == t.SaleId).Select(s => s.Number).FirstOrDefault(),
                User = db.Users.Where(u => u.Id == t.UserId).Select(u => u.DisplayName).FirstOrDefault(),
            }).ToListAsync(cancellationToken);
        return [.. rows.Select(r => new GiftCardHistoryRow(r.Row.OccurredAtUtc, r.Row.Type switch
        {
            GiftCardTransactionType.Issue => "Sold",
            GiftCardTransactionType.TopUp => "Topped up",
            GiftCardTransactionType.Redeem => "Used for a purchase",
            GiftCardTransactionType.Refund => "Refunded to the card",
            GiftCardTransactionType.Expire => "Ended",
            _ => r.Row.Type.ToString(),
        }, r.Row.AmountChange, r.Row.BalanceAfter, r.Sale, r.User))];
    }

    /// <summary>How the money left on a card can be paid back (petty cash, bank or wallet).</summary>
    public async Task<IReadOnlyList<ExpensePaymentOption>> GetPayBackOptionsAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.AccountsPostJournal);
        await using var db = dbFactory.CreateDbContext();
        return await ExpensePosting.OptionsAsync(db, await BranchContext.GetAsync(db, tracking: false, cancellationToken), forOwner: true, cancellationToken);
    }

    /// <summary>Sells a new gift card: the money received against Gift cards (a liability, not sales).</summary>
    public Task<GiftCardResult> SellAsync(SellGiftCardRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunAsync(request.IdempotencyKey, Permissions.AccountsReceivePayments, AuditActions.GiftCardSold, async (db, context, actor) =>
        {
            var amount = ExpenseService.CheckAmount(request.Amount);
            if (request.ExpiresOn < Today)
            {
                throw new AppValidationException("The card cannot expire in the past.");
            }

            var number = ExpenseService.Text(request.CardNumber)?.ToUpperInvariant() ?? await NewNumberAsync(db, context.Organization.Id, cancellationToken);
            if (number.Length < 4 || number.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            {
                throw new AppValidationException("A gift card number has at least 4 letters or digits.");
            }

            if (await db.GiftCards.IgnoreQueryFilters().AnyAsync(g => g.OrganizationId == context.Organization.Id && g.CardNumber == number, cancellationToken))
            {
                throw new AppValidationException($"There is already a gift card with the number {number}.");
            }

            var card = Guard.Domain(() => new GiftCard(context.Organization.Id, number, Today, request.ExpiresOn, request.CustomerId));
            db.GiftCards.Add(card);
            await db.SaveChangesAsync(cancellationToken);
            return await TakeMoneyAsync(db, context, card, GiftCardTransactionType.Issue, amount, request.PaymentMethodId, request.Reference, request.IdempotencyKey, actor,
                cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Puts more money on a card.</summary>
    public Task<GiftCardResult> TopUpAsync(TopUpGiftCardRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunAsync(request.IdempotencyKey, Permissions.AccountsReceivePayments, AuditActions.GiftCardSold, async (db, context, actor) =>
        {
            var card = await CardAsync(db, context, request.CardId, cancellationToken);
            if (card.ExpiresOn < Today)
            {
                throw new AppValidationException($"Gift card {card.CardNumber} expired on {card.ExpiresOn:dd-MMM-yyyy}.");
            }

            return await TakeMoneyAsync(db, context, card, GiftCardTransactionType.TopUp, ExpenseService.CheckAmount(request.Amount), request.PaymentMethodId, request.Reference,
                request.IdempotencyKey, actor, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Ends a card: the rest is paid back to the holder, or kept by the shop as other income, and the card is blocked.</summary>
    public Task<GiftCardResult> EndAsync(EndGiftCardRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunAsync(request.IdempotencyKey, Permissions.AccountsPostJournal, AuditActions.GiftCardEnded, async (db, context, actor) =>
        {
            var why = ExpenseService.Text(request.Reason) ?? throw new AppValidationException("Say why the card ends.");
            var card = await CardAsync(db, context, request.CardId, cancellationToken);
            var rest = card.Balance;
            if (rest <= 0)
            {
                throw new AppValidationException($"There is nothing left on gift card {card.CardNumber}.");
            }

            if (request.PayBackMethodId is null && !(card.ExpiresOn < Today))
            {
                throw new AppValidationException(card.ExpiresOn is { } expires
                    ? $"The card is valid until {expires:dd-MMM-yyyy}. Until then the money belongs to the holder: pay it back."
                    : "The card does not expire, so the money belongs to the holder: pay it back.");
            }

            var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
            var source = request.PayBackMethodId is null
                ? null
                : await ExpensePosting.ResolveAsync(db, context, context.Branch.Id, request.PayBackMethodId,
                    request.PayBackCash is CashSource.Drawer or CashSource.OwnersPocket ? throw new AppValidationException("Pay it back from petty cash, the bank or a wallet.") : request.PayBackCash,
                    request.Reference, rest, Today, Today, cancellationToken);
            db.GiftCardTransactions.Add(Guard.Domain(() => card.Record(GiftCardTransactionType.Expire, rest, Now, null, actor.User.Id, request.IdempotencyKey)));
            card.SetStatus(GiftCardStatus.Blocked);
            var journal = await InventoryJournal.PostToAccountsAsync(db, context.Branch.Id, Today,
                $"Gift card {card.CardNumber} ended, {(source is null ? "the rest is kept" : $"the rest is paid back by {source.Name}")}: {why}", DocumentType.GiftCard,
                request.IdempotencyKey, [(accounts[SystemAccounts.GiftCards], source?.AccountId ?? accounts[SystemAccounts.OtherIncome], rest)], Now, actor.User.Id, cancellationToken);
            return (card, journal, $"Gift card {card.CardNumber} ended with {Ledger.Rs(rest)} {(source is null ? "kept" : "paid back")}: {why}; journal {journal}.");
        }, cancellationToken);
    }

    /// <summary>The money on all cards must add up to the Gift cards account.</summary>
    public async Task<(decimal Cards, decimal Account)> ReconcileAsync(CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        var accounts = await Ledger.AccountsAsync(db, (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id, cancellationToken);
        return (await db.GiftCards.IgnoreQueryFilters().SumAsync(g => g.Balance, cancellationToken),
            -(await Ledger.BalancesAsync(db, null, cancellationToken)).GetValueOrDefault(Ledger.ByCode(accounts, SystemAccounts.GiftCards).Id));
    }

    private async Task<(GiftCard Card, string Journal, string Details)> TakeMoneyAsync(IAppDbContext db, BranchContext context, GiftCard card, GiftCardTransactionType type,
        decimal amount, Guid methodId, string? reference, Guid key, Actor actor, CancellationToken cancellationToken)
    {
        var (method, accountId) = await ReceiptMoney.ResolveAsync(db, context, methodId, reference, cancellationToken);
        var what = type == GiftCardTransactionType.Issue ? "sold" : "topped up";
        if (method.Kind == PaymentKind.Cash)
        {
            await AccountsDrawer.PutInAsync(db, context, amount, $"Gift card {card.CardNumber} {what}", ExpenseService.Text(reference), key, Today, Today, actor.User.Id, Now,
                cancellationToken);
        }

        db.GiftCardTransactions.Add(Guard.Domain(() => card.Record(type, amount, Now, null, actor.User.Id, key)));
        var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
        var journal = await InventoryJournal.PostToAccountsAsync(db, context.Branch.Id, Today, $"Gift card {card.CardNumber} {what}, paid by {method.Name}", DocumentType.GiftCard,
            key, [(accountId, accounts[SystemAccounts.GiftCards], amount)], Now, actor.User.Id, cancellationToken);
        return (card, journal, $"Gift card {card.CardNumber} {what} for {Ledger.Rs(amount)} by {method.Name}; journal {journal}.");
    }

    /// <summary>
    /// Runs one gift card operation in a transaction. The key is the id of its gift card ledger row, so the database
    /// refuses a second one and a repeated request returns the first result.
    /// </summary>
    private async Task<GiftCardResult> RunAsync(Guid key, string permission, string auditAction,
        Func<IAppDbContext, BranchContext, Actor, Task<(GiftCard Card, string Journal, string Details)>> operation, CancellationToken cancellationToken)
    {
        ExpenseService.CheckKey(key);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, permission, cancellationToken);
        if (await ByKeyAsync(db, key, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var (card, journal, details) = await operation(db, context, actor);
            AuditTrail.Record(db, Now, actor.Session, auditAction, nameof(GiftCard), card.Id.ToString(), details);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("{User}: gift card operation posted as {Journal}", actor.Session.Username, journal);
            return new GiftCardResult(card.Id, card.CardNumber, card.Balance, journal);
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            await using var fresh = dbFactory.CreateDbContext();
            return await ByKeyAsync(fresh, key, cancellationToken)
                ?? throw new AppValidationException("Someone else saved at the same moment. Nothing was recorded; please try again.", ex);
        }
    }

    private static async Task<GiftCardResult?> ByKeyAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken)
    {
        var row = await (
            from t in db.GiftCardTransactions.AsNoTracking()
            join g in db.GiftCards.IgnoreQueryFilters().AsNoTracking() on t.GiftCardId equals g.Id
            where t.Id == key
            select new { g.Id, g.CardNumber, g.Balance }).FirstOrDefaultAsync(cancellationToken);
        return row is null
            ? null
            : new GiftCardResult(row.Id, row.CardNumber, row.Balance, await db.JournalEntries.AsNoTracking()
                .Where(j => j.SourceDocumentType == DocumentType.GiftCard && j.SourceDocumentId == key).Select(j => j.Number).FirstOrDefaultAsync(cancellationToken) ?? string.Empty);
    }

    private static async Task<GiftCard> CardAsync(IAppDbContext db, BranchContext context, Guid id, CancellationToken cancellationToken)
    {
        var card = await db.GiftCards.SingleOrDefaultAsync(g => g.Id == id && g.OrganizationId == context.Organization.Id, cancellationToken)
            ?? throw new NotFoundException("The gift card no longer exists.");
        return card.Status == GiftCardStatus.Active ? card : throw new AppValidationException($"Gift card {card.CardNumber} has ended.");
    }

    private static async Task<string> NewNumberAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        while (true)
        {
            // Random, so nobody can guess the number of somebody else's card.
            var number = "GC-" + RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("00000000", CultureInfo.InvariantCulture)
                + RandomNumberGenerator.GetInt32(0, 10_000).ToString("0000", CultureInfo.InvariantCulture);
            if (!await db.GiftCards.IgnoreQueryFilters().AnyAsync(g => g.OrganizationId == organizationId && g.CardNumber == number, cancellationToken))
            {
                return number;
            }
        }
    }
}
