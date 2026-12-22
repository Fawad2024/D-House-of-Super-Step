using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Expenses;

/// <summary>The operations of <see cref="OwnerMoneyService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IOwnerMoneyService
{
    Task<IReadOnlyList<ExpensePaymentOption>> GetOptionsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OwnerMoneyItem>> GetListAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<string> SaveAsync(OwnerMoneyRequest request, CancellationToken cancellationToken = default);
    Task<string> ReverseAsync(Guid id, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default);
}

/// <summary>
/// Money the owner takes out for themselves (drawings) or puts into the business (capital), through petty cash, a bank
/// account or a wallet. It is never an expense or income: it changes only what the owner has in the business. Cash of
/// the till's drawer is entered on the Cash and Shifts page, and is listed here too.
/// </summary>
public sealed class OwnerMoneyService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<OwnerMoneyService> logger) : IOwnerMoneyService
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    public async Task<IReadOnlyList<ExpensePaymentOption>> GetOptionsAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.AccountsOwnerMoney);
        await using var db = dbFactory.CreateDbContext();
        return await ExpensePosting.OptionsAsync(db, await BranchContext.GetAsync(db, tracking: false, cancellationToken), forOwner: true, cancellationToken);
    }

    /// <summary>The owner's money of a period, latest first, with the cash put into or taken out of the drawer.</summary>
    public async Task<IReadOnlyList<OwnerMoneyItem>> GetListAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.AccountsOwnerMoney);
        await using var db = dbFactory.CreateDbContext();
        return await ItemsAsync(db, displayTimeZone, from, to, cancellationToken);
    }

    /// <summary>Records money the owner took out or put in, with its journal entry. The same key is recorded once.</summary>
    public async Task<string> SaveAsync(OwnerMoneyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ExpenseService.CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsOwnerMoney, cancellationToken);
        if (await NumberByKeyAsync(db, request.IdempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        if (!Enum.IsDefined(request.Kind))
        {
            throw new AppValidationException("Choose whether the owner took money out or put money in.");
        }

        var amount = ExpenseService.CheckAmount(request.Amount);
        if (request.Date > Today || request.Date < Today.AddYears(-5))
        {
            throw new AppValidationException("Check the date: it cannot be in the future or more than 5 years ago.");
        }

        if (request.CashSource is CashSource.Drawer or CashSource.OwnersPocket)
        {
            throw new AppValidationException("Cash put into or taken out of the drawer is entered on the Cash and Shifts page.");
        }

        var takesOut = request.Kind == OwnerMoneyKind.Drawing;
        var description = ExpenseService.Text(request.Description) ?? (takesOut ? "Owner took money out" : "Owner put money in");
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        string number;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var source = await ExpensePosting.ResolveAsync(db, context, context.Branch.Id, request.PaymentMethodId, request.CashSource, request.Reference,
                takesOut ? amount : 0m, request.Date, Today, cancellationToken);
            var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
            var id = Guid.CreateVersion7();
            try
            {
                number = await InventoryJournal.PostToAccountsAsync(db, context.Branch.Id, request.Date, $"{ExpenseText.Of(request.Kind)}: {description}",
                    DocumentType.JournalEntry, id,
                    [takesOut ? (accounts[SystemAccounts.OwnersDrawings], source.AccountId, amount) : (source.AccountId, accounts[SystemAccounts.OwnersCapital], amount)],
                    Now, actor.User.Id, cancellationToken);
                db.OwnerTransactions.Add(Guard.Domain(() => new OwnerTransaction(id, context.Branch.Id, request.Kind, request.Date, amount, source.Method.Id, source.Cash,
                    source.AccountId, description, ExpenseService.Text(request.Reference), number, Now, actor.User.Id, request.IdempotencyKey)));
                AuditTrail.Record(db, Now, actor.Session, AuditActions.OwnerMoneyRecorded, nameof(OwnerTransaction), id.ToString(),
                    $"{number}: {ExpenseText.Of(request.Kind)}, {source.Name}.");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                await using var fresh = dbFactory.CreateDbContext();
                return await NumberByKeyAsync(fresh, request.IdempotencyKey, cancellationToken)
                    ?? throw new AppValidationException("Someone else saved at the same moment. Nothing was recorded; please try again.", ex);
            }
        }

        logger.LogInformation("{User} recorded owner's money {Number}", actor.Session.Username, number);
        return number;
    }

    /// <summary>Corrects an entry typed by mistake with a reversing entry; the first entry stays.</summary>
    public async Task<string> ReverseAsync(Guid id, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        ExpenseService.CheckKey(idempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsOwnerMoney, cancellationToken);
        if (await NumberByKeyAsync(db, idempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var why = ExpenseService.Text(reason) ?? throw new AppValidationException("Say why the entry is corrected.");
        var original = await db.OwnerTransactions.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, cancellationToken)
            ?? throw new NotFoundException("The entry no longer exists.");
        if (original.IsReversal)
        {
            throw new AppValidationException("A correction cannot itself be corrected. Record the entry again instead.");
        }

        if (await db.OwnerTransactions.AnyAsync(o => o.ReversesId == id, cancellationToken))
        {
            throw new AppValidationException("This entry was already corrected.");
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
        var date = Today < original.Date ? original.Date : Today;
        var reversalId = Guid.CreateVersion7();
        string number;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                number = await InventoryJournal.PostToAccountsAsync(db, original.BranchId, date, $"Correction of {original.JournalNumber}: {why}", DocumentType.JournalEntry,
                    reversalId,
                    [original.Kind == OwnerMoneyKind.Drawing
                        ? (original.AccountId, accounts[SystemAccounts.OwnersDrawings], original.Amount)
                        : (accounts[SystemAccounts.OwnersCapital], original.AccountId, original.Amount)],
                    Now, actor.User.Id, cancellationToken);
                db.OwnerTransactions.Add(Guard.Domain(() => OwnerTransaction.Reversal(reversalId, original, why, date, number, Now, actor.User.Id, idempotencyKey)));
                AuditTrail.Record(db, Now, actor.Session, AuditActions.OwnerMoneyReversed, nameof(OwnerTransaction), original.Id.ToString(),
                    $"{original.JournalNumber} corrected by {number}: {why}");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                await using var fresh = dbFactory.CreateDbContext();
                return await NumberByKeyAsync(fresh, idempotencyKey, cancellationToken) ?? throw new AppValidationException("This entry was already corrected.", ex);
            }
        }

        logger.LogInformation("{User} corrected owner's money {Number} with {Reversal}", actor.Session.Username, original.JournalNumber, number);
        return number;
    }

    private static Task<string?> NumberByKeyAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken) =>
        db.OwnerTransactions.AsNoTracking().Where(o => o.IdempotencyKey == key).Select(o => (string?)o.JournalNumber).FirstOrDefaultAsync(cancellationToken);

    internal static async Task<List<OwnerMoneyItem>> ItemsAsync(IAppDbContext db, DisplayTimeZone timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var entries = await db.OwnerTransactions.AsNoTracking().Where(o => o.Date >= from && o.Date <= to).ToListAsync(cancellationToken);
        var ids = entries.Select(o => o.Id).ToList();
        var corrected = (await db.OwnerTransactions.AsNoTracking().Where(o => o.ReversesId != null && ids.Contains(o.ReversesId.Value)).Select(o => o.ReversesId!.Value)
            .ToListAsync(cancellationToken)).ToHashSet();
        var methods = await db.PaymentMethods.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var (startUtc, _) = timeZone.LocalDayToUtcRange(from);
        var (_, endUtc) = timeZone.LocalDayToUtcRange(to);
        var drawer = await db.CashMovements.AsNoTracking().Where(m => (m.Type == CashMovementType.Deposit || m.Type == CashMovementType.Withdrawal)
            && m.OccurredAtUtc >= startUtc && m.OccurredAtUtc < endUtc).ToListAsync(cancellationToken);
        var movementIds = drawer.Select(m => m.Id).ToList();
        var correctedCash = (await db.CashMovements.AsNoTracking().Where(m => m.ReversesMovementId != null && movementIds.Contains(m.ReversesMovementId.Value))
            .Select(m => m.ReversesMovementId!.Value).ToListAsync(cancellationToken)).ToHashSet();
        var userIds = entries.Select(o => o.UserId).Concat(drawer.Select(m => m.UserId)).Distinct().ToList();
        var users = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        string Name(Guid id) => users.GetValueOrDefault(id) ?? "Unknown";

        return [.. entries.Select(o => (When: o.RecordedAtUtc, Item: new OwnerMoneyItem(o.Id, o.Date, o.Kind, o.Effect,
                ExpenseText.PaidBy(methods.GetValueOrDefault(o.PaymentMethodId) ?? "Unknown", o.CashSource), o.Description, o.JournalNumber, Name(o.UserId), o.IsReversal,
                corrected.Contains(o.Id))))
            .Concat(drawer.Select(m => (When: m.OccurredAtUtc, Item: new OwnerMoneyItem(null, DateOnly.FromDateTime(timeZone.ToLocal(m.OccurredAtUtc)),
                m.Type == CashMovementType.Withdrawal ? OwnerMoneyKind.Drawing : OwnerMoneyKind.Contribution, m.IsReversal ? -m.Amount : m.Amount,
                ExpenseText.PaidBy(string.Empty, CashSource.Drawer), m.Reason, null, Name(m.UserId), m.IsReversal, correctedCash.Contains(m.Id)))))
            .OrderByDescending(x => x.Item.Date).ThenByDescending(x => x.When).Select(x => x.Item)];
    }
}
