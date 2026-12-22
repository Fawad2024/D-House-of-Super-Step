using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Expenses;

/// <summary>The operations of <see cref="ExpenseService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IExpenseService
{
    Task<ExpenseDesk> GetDeskAsync(CancellationToken cancellationToken = default);
    Task<ExpenseGlance> GetGlanceAsync(CancellationToken cancellationToken = default);
    Task<ExpenseList> GetListAsync(ExpenseQuery query, CancellationToken cancellationToken = default);
    Task<ExpenseDetails> GetDetailsAsync(Guid expenseId, CancellationToken cancellationToken = default);
    Task<ExpenseReceiptFile> GetReceiptAsync(Guid receiptId, CancellationToken cancellationToken = default);
    Task<ExpenseResult> SaveAsync(NewExpense request, CancellationToken cancellationToken = default);
    Task AddReceiptAsync(Guid expenseId, ExpenseReceiptFile file, CancellationToken cancellationToken = default);
    Task<ExpenseResult> ApproveAsync(Guid expenseId, CancellationToken cancellationToken = default);
    Task RejectAsync(Guid expenseId, string? reason, CancellationToken cancellationToken = default);
    Task<ExpenseResult> PayAsync(PayExpenseRequest request, CancellationToken cancellationToken = default);
    Task<ExpenseResult> ReverseAsync(ReverseExpenseRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Shop running costs: entering, approving, paying and reversing them, with their accounts entries.
/// <list type="bullet">
/// <item>Paid: the category's account is debited and the money's account credited. Not paid yet: Expenses payable is
/// credited instead, and cleared when the bill is paid.</item>
/// <item>Above the shop's limit an expense needs someone with "Approve expense": the person themselves, a manager on
/// the spot, or later from the waiting list (nothing is in the accounts until then).</item>
/// <item>A recorded expense is never changed or deleted; it is taken back by an approved reversing entry.</item>
/// <item>Cash from the drawer is also an entry of the open shift, so the drawer is expected to hold that much less. That
/// drawer entry has no journal of its own: the expense is in the accounts once.</item>
/// </list>
/// </summary>
public sealed class ExpenseService(
    IAppDbContextFactory dbFactory,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<ExpenseService> logger) : IExpenseService
{
    public const decimal MaxAmount = 100_000_000m;
    public const int MaxReceipts = 10;
    private const int MaxRows = 5000;
    private const string SentForApproval = "Sent for approval. It counts as an expense once it is approved.";

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    // ------------------------------------------------------------------ reading

    /// <summary>What the expense form offers the signed-in person.</summary>
    public async Task<ExpenseDesk> GetDeskAsync(CancellationToken cancellationToken = default)
    {
        var session = DemandPage();
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var access = ExpenseAccess.Of(session);
        string[] noted = [SystemAccounts.Freight, SystemAccounts.EmployeeSalaries, SystemAccounts.EmployeeCommission];
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.OrganizationId == context.Organization.Id && noted.Contains(a.Code))
            .ToDictionaryAsync(a => a.Id, a => a.Code, cancellationToken);
        var categories = (await db.ExpenseCategories.AsNoTracking().Where(c => c.OrganizationId == context.Organization.Id && c.IsActive)
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(cancellationToken))
            .Where(c => access.CanSee(c.Privacy))
            .Select(c => new ExpenseCategoryOption(c.Id, c.Name, c.Privacy, c.AccountId is not { } account ? null : accounts.GetValueOrDefault(account) switch
            {
                SystemAccounts.Freight => "Freight on goods you bought belongs on the purchase: it becomes part of the cost of the stock. Use this only for other freight.",
                SystemAccounts.EmployeeSalaries => "Record monthly salaries on the Employees page, so a month is not paid twice. Use this only for other pay.",
                SystemAccounts.EmployeeCommission => "Commission on sales is approved on the Employees page, so it is not paid twice. Use this only for other commission.",
                _ => null,
            })).ToList();
        var branches = await ExpensePosting.BranchesAsync(db, context.Organization.Id, session.UserId, cancellationToken);
        return new ExpenseDesk(categories, [.. branches.Select(b => new ExpenseBranchOption(b.Id, b.Name))],
            branches.Any(b => b.Id == context.Branch.Id) ? context.Branch.Id : branches.Select(b => b.Id).FirstOrDefault(context.Branch.Id),
            await ExpensePosting.OptionsAsync(db, context, forOwner: false, cancellationToken),
            await SystemSettingsService.ReadExpenseApprovalLimitAsync(db, cancellationToken), Today);
    }

    /// <summary>Today's and this month's expenses and what is waiting, for the page and the owner's dashboard.</summary>
    public async Task<ExpenseGlance> GetGlanceAsync(CancellationToken cancellationToken = default)
    {
        var session = DemandPage();
        await using var db = dbFactory.CreateDbContext();
        var access = ExpenseAccess.Of(session);
        var today = Today;
        var figures = await ExpenseFigures.LoadAsync(db, displayTimeZone, access, new DateOnly(today.Year, today.Month, 1), today, cancellationToken);
        var unpaid = await Unpaid(access.Apply(db.Expenses.AsNoTracking(), db), db).Select(e => e.Amount).ToListAsync(cancellationToken);
        var waiting = await access.Apply(db.Expenses.AsNoTracking(), db).CountAsync(e => e.Status == DocumentStatus.Draft, cancellationToken);
        return new ExpenseGlance(figures.Where(f => f.Date == today).Sum(f => f.Amount), figures.Sum(f => f.Amount), unpaid.Count, unpaid.Sum(), waiting,
            session.HasPermission(Permissions.AccountsCreateExpense) ? (await DueAsync(db, access, today, cancellationToken)).Count : 0);
    }

    public async Task<ExpenseList> GetListAsync(ExpenseQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var session = DemandPage();
        await using var db = dbFactory.CreateDbContext();
        var access = ExpenseAccess.Of(session);
        var expenses = access.Apply(db.Expenses.AsNoTracking(), db);

        // What is still to be paid or approved is shown whatever its date.
        var anyDate = query.Filter is ExpenseFilter.Unpaid or ExpenseFilter.Waiting;
        if (!anyDate && query.From is { } from)
        {
            expenses = expenses.Where(e => e.ExpenseDate >= from);
        }

        if (!anyDate && query.To is { } to)
        {
            expenses = expenses.Where(e => e.ExpenseDate <= to);
        }

        if (query.CategoryId is { } categoryId)
        {
            expenses = expenses.Where(e => e.ExpenseCategoryId == categoryId);
        }

        expenses = query.Filter switch
        {
            ExpenseFilter.Cash => expenses.Where(e => db.ExpensePayments.Any(p => p.ExpenseId == e.Id && p.CashSource != null)),
            ExpenseFilter.Bank => expenses.Where(e => db.ExpensePayments.Any(p => p.ExpenseId == e.Id && p.CashSource == null)),
            ExpenseFilter.Unpaid => Unpaid(expenses, db),
            ExpenseFilter.Waiting => expenses.Where(e => e.Status == DocumentStatus.Draft),
            ExpenseFilter.Reversed => expenses.Where(e => e.ReversesExpenseId != null || db.Expenses.Any(r => r.ReversesExpenseId == e.Id)),
            ExpenseFilter.NotApproved => expenses.Where(e => e.Status == DocumentStatus.Cancelled),
            _ => expenses.Where(e => e.Status != DocumentStatus.Cancelled),
        };
        var rows = await expenses.OrderByDescending(e => e.ExpenseDate).ThenByDescending(e => e.CreatedAtUtc).Take(MaxRows).ToListAsync(cancellationToken);
        var items = await ItemsAsync(db, rows, cancellationToken);
        var search = query.Search?.Trim();
        if (search is { Length: > 0 })
        {
            items = [.. items.Where(i => Matches(i, search))];
        }

        var showsTill = access.All && query.Filter is ExpenseFilter.All or ExpenseFilter.Cash && query.CategoryId is null && string.IsNullOrEmpty(search);
        var till = showsTill && query is { From: { } first, To: { } last }
            ? (await ExpenseFigures.TillAsync(db, displayTimeZone, first, last, cancellationToken)).Sum(f => f.Amount)
            : 0m;
        var total = items.Sum(i => query.Filter is ExpenseFilter.Waiting or ExpenseFilter.NotApproved ? i.Amount : i.Effect);
        return new ExpenseList(items, total, till, access.HiddenNote);

        static bool Matches(ExpenseItem i, string text) =>
            new[] { i.Number, i.Category, i.Description, i.Payee, i.PaidBy, i.EnteredBy, i.Amount.ToString("0.##", CultureInfo.InvariantCulture) }
                .Any(s => s?.Contains(text, StringComparison.OrdinalIgnoreCase) == true);
    }

    public async Task<ExpenseDetails> GetDetailsAsync(Guid expenseId, CancellationToken cancellationToken = default)
    {
        var session = DemandPage();
        await using var db = dbFactory.CreateDbContext();
        var expense = await VisibleAsync(db, ExpenseAccess.Of(session), expenseId, tracking: false, cancellationToken);
        var item = (await ItemsAsync(db, [expense], cancellationToken)).Single();
        var payment = await db.ExpensePayments.AsNoTracking().SingleOrDefaultAsync(p => p.ExpenseId == expenseId, cancellationToken);
        var reversal = await db.Expenses.AsNoTracking().SingleOrDefaultAsync(e => e.ReversesExpenseId == expenseId, cancellationToken);
        var reverses = expense.ReversesExpenseId is { } originalId
            ? await db.Expenses.AsNoTracking().Where(e => e.Id == originalId).Select(e => e.Number).SingleAsync(cancellationToken)
            : null;
        var receipts = await db.ExpenseAttachments.AsNoTracking().Where(a => a.ExpenseId == expenseId).OrderBy(a => a.CreatedAtUtc)
            .Select(a => new { a.Id, a.FileName, a.ContentType, Bytes = a.Data.Length, a.CreatedAtUtc, a.CreatedByUserId }).ToListAsync(cancellationToken);
        var approvedBy = await ApproverAsync(db, expense, cancellationToken);
        var inClosedShift = payment is { CashSource: CashSource.Drawer, CashMovementId: { } movementId } && await db.CashMovements.AsNoTracking()
            .AnyAsync(m => m.Id == movementId && db.CashierShifts.Any(s => s.Id == m.CashierShiftId && s.Status == ShiftStatus.Closed), cancellationToken);

        var waited = expense.PostedAtUtc is not { } postedAt || expense.ApprovedByUserId is { } approver && approver != expense.EnteredByUserId;
        var history = new List<ExpenseHistoryLine> { new(expense.CreatedAtUtc, waited ? "Sent for approval" : "Recorded", item.EnteredBy) };
        if (waited && expense.PostedAtUtc is { } posted)
        {
            history.Add(new ExpenseHistoryLine(posted, $"Approved and recorded as {expense.Number}", approvedBy ?? "Unknown"));
        }

        if (expense.Status == DocumentStatus.Cancelled && expense.UpdatedAtUtc is { } refused)
        {
            history.Add(new ExpenseHistoryLine(refused, "Not approved", await NameAsync(db, expense.UpdatedByUserId, cancellationToken)));
        }

        if (payment is not null && !expense.PaidAtEntry && !expense.IsReversal)
        {
            history.Add(new ExpenseHistoryLine(payment.RecordedAtUtc, $"Paid on {ExpenseText.Day(payment.PaidOn)}: {item.PaidBy}",
                await NameAsync(db, payment.UserId, cancellationToken)));
        }

        foreach (var receipt in receipts.Where(r => r.CreatedAtUtc != expense.CreatedAtUtc))
        {
            history.Add(new ExpenseHistoryLine(receipt.CreatedAtUtc, $"Receipt attached: {receipt.FileName}", await NameAsync(db, receipt.CreatedByUserId, cancellationToken)));
        }

        if (reversal is not null)
        {
            history.Add(new ExpenseHistoryLine(reversal.PostedAtUtc ?? reversal.CreatedAtUtc, $"Reversed by {reversal.Number}: {reversal.Notes}",
                await NameAsync(db, reversal.EnteredByUserId, cancellationToken)));
        }

        return new ExpenseDetails(item, expense.Reference, expense.Notes, approvedBy, payment?.PaidOn, payment?.Reference,
            [.. receipts.Select(r => new ExpenseReceiptInfo(r.Id, r.FileName, r.ContentType, r.Bytes))], [.. history.OrderBy(h => h.WhenUtc)],
            reversal?.Number, reverses, inClosedShift, expense.CreatedAtUtc);
    }

    /// <summary>The stored file of a receipt, to open it.</summary>
    public async Task<ExpenseReceiptFile> GetReceiptAsync(Guid receiptId, CancellationToken cancellationToken = default)
    {
        var session = DemandPage();
        await using var db = dbFactory.CreateDbContext();
        var receipt = await db.ExpenseAttachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == receiptId, cancellationToken)
            ?? throw new NotFoundException("The receipt no longer exists.");
        await VisibleAsync(db, ExpenseAccess.Of(session), receipt.ExpenseId, tracking: false, cancellationToken);
        return new ExpenseReceiptFile(receipt.FileName, receipt.Data);
    }

    // ------------------------------------------------------------------ entering

    /// <summary>
    /// Records an expense, or puts it on the waiting list. The same key returns the first entry, so a double click
    /// records it once.
    /// </summary>
    public async Task<ExpenseResult> SaveAsync(NewExpense request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsCreateExpense, cancellationToken);
        if (await ByKeyAsync(db, request.IdempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var amount = CheckAmount(request.Amount);
        CheckDate(request.Date);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var branch = (await ExpensePosting.BranchesAsync(db, context.Organization.Id, actor.User.Id, cancellationToken)).SingleOrDefault(b => b.Id == request.BranchId)
            ?? throw new AppValidationException("Choose a branch you work in.");
        var category = await CategoryAsync(db, context.Organization.Id, ExpenseAccess.Of(actor), request.CategoryId, cancellationToken);
        if (request.RecurringExpenseId is { } templateId)
        {
            await EnsureTemplateAsync(db, templateId, branch.Id, request.RecurringDueDate, tracking: false, cancellationToken);
        }

        if (!request.AllowDuplicate)
        {
            await WarnDuplicateAsync(db, branch.Id, category, amount, request.Date, cancellationToken);
        }

        var (needed, wait, approval) = await EntryApprovalAsync(db, actor, request, amount, cancellationToken);
        var expense = Guard.Domain(() => Draft(request, branch.Id, category, amount, actor.User.Id));
        Guard.Domain(() => expense.SetApproval(needed && !wait && approval is null ? actor.User.Id : null, approval?.Id));
        var receipt = request.Receipt is { } file ? Guard.Domain(() => new ExpenseAttachment(expense.Id, file.FileName, file.Data)) : null;

        string? number = null;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                if (wait && request.IsPaid)
                {
                    // Checked now, so the person corrects a mistake themselves; the cash is checked when it is approved.
                    await ExpensePosting.ResolveAsync(db, context, branch.Id, request.PaymentMethodId, request.CashSource, request.Reference, 0m, request.Date, Today,
                        cancellationToken);
                }

                db.Expenses.Add(expense);
                if (receipt is not null)
                {
                    db.ExpenseAttachments.Add(receipt);
                }

                if (request is { RecurringExpenseId: { } id, RecurringDueDate: { } dueDate })
                {
                    var template = await EnsureTemplateAsync(db, id, branch.Id, dueDate, tracking: true, cancellationToken);
                    Guard.Domain(() => template.Advance(dueDate));
                }

                await db.SaveChangesAsync(cancellationToken);
                if (!wait)
                {
                    number = await PostAsync(db, context, expense, category, actor, approval, cancellationToken);
                }

                AuditTrail.Record(db, Now, actor.Session, wait ? AuditActions.ExpenseRequested : AuditActions.ExpensePosted, nameof(Expense), expense.Id.ToString(),
                    wait
                        ? $"Expense sent for approval: {Summary(expense, category)}."
                        : $"{number}: {Summary(expense, category)}{(expense.PaidAtEntry ? string.Empty : ", not paid yet")}{Approved(approval)}.")
                    .With(newValues: AuditValues.Of(("Number", number), ("Category", category.Name), ("Amount", expense.Amount), ("Paid", expense.PaidAtEntry)),
                        reason: approval?.Reason, approvedByUserId: approval?.ApprovedByUserId, approvedBy: approval?.ApprovedByName);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                await using var fresh = dbFactory.CreateDbContext();
                if (await ByKeyAsync(fresh, request.IdempotencyKey, cancellationToken) is { } first)
                {
                    logger.LogInformation(ex, "Expense {Key} was already recorded", request.IdempotencyKey);
                    return first;
                }

                throw request.RecurringExpenseId is not null
                    ? new AppValidationException("This regular expense was entered on another computer just now. Refresh the page.", ex)
                    : Busy(ex);
            }
        }

        logger.LogInformation("{User} {Action} expense {Expense}", actor.Session.Username, wait ? "sent for approval" : "recorded", number ?? expense.Id.ToString());
        return number is null
            ? new ExpenseResult(expense.Id, null, true, SentForApproval)
            : new ExpenseResult(expense.Id, number, false, Recorded(number, amount, expense.PaidAtEntry));
    }

    /// <summary>Attaches a photo or PDF of the bill to an expense (it cannot be removed afterwards).</summary>
    public async Task AddReceiptAsync(Guid expenseId, ExpenseReceiptFile file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsCreateExpense, cancellationToken);
        var expense = await VisibleAsync(db, ExpenseAccess.Of(actor), expenseId, tracking: false, cancellationToken);
        if (await db.ExpenseAttachments.CountAsync(a => a.ExpenseId == expenseId, cancellationToken) >= MaxReceipts)
        {
            throw new AppValidationException($"An expense can have at most {MaxReceipts} receipts.");
        }

        db.ExpenseAttachments.Add(Guard.Domain(() => new ExpenseAttachment(expenseId, file.FileName, file.Data)));
        AuditTrail.Record(db, Now, actor.Session, AuditActions.ExpenseReceiptAttached, nameof(Expense), expenseId.ToString(),
            $"Receipt attached to {expense.Number ?? "an expense waiting for approval"}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ approving

    /// <summary>Approves a waiting expense: it goes into the accounts now.</summary>
    public async Task<ExpenseResult> ApproveAsync(Guid expenseId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsApproveExpense, cancellationToken);
        var (expense, category) = await WaitingAsync(db, actor, expenseId, cancellationToken);
        switch (expense.Status)
        {
            case DocumentStatus.Posted:
                return new ExpenseResult(expense.Id, expense.Number, false, $"{expense.Number} was already approved.");
            case DocumentStatus.Cancelled:
                throw new AppValidationException("This expense was already refused. Enter it again if it is needed.");
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        string number;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                Guard.Domain(() => expense.SetApproval(actor.User.Id, null));
                number = await PostAsync(db, context, expense, category, actor, null, cancellationToken);
                AuditTrail.Record(db, Now, actor.Session, AuditActions.ExpenseApproved, nameof(Expense), expense.Id.ToString(), $"{number}: {Summary(expense, category)} approved.");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                throw Busy(ex);
            }
        }

        logger.LogInformation("{User} approved expense {Number}", actor.Session.Username, number);
        return new ExpenseResult(expense.Id, number, false, "Approved. " + Recorded(number, expense.Amount, expense.PaidAtEntry));
    }

    /// <summary>Refuses a waiting expense, or takes back one's own request. Nothing was in the accounts.</summary>
    public async Task RejectAsync(Guid expenseId, string? reason, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsCreateExpense, cancellationToken);
        var (expense, category) = await WaitingAsync(db, actor, expenseId, cancellationToken);
        if (expense.EnteredByUserId != actor.User.Id && !actor.Permissions.Contains(Permissions.AccountsApproveExpense))
        {
            throw new PermissionDeniedException("Only someone who may approve expenses can refuse this one.") { Permission = Permissions.AccountsApproveExpense };
        }

        if (expense.Status != DocumentStatus.Draft)
        {
            throw new AppValidationException($"{expense.Number ?? "This expense"} is no longer waiting. Refresh the page.");
        }

        var why = Text(reason) ?? throw new AppValidationException("Say why it is not approved.");
        Guard.Domain(() =>
        {
            expense.SetNotes(Short((expense.Notes is null ? string.Empty : expense.Notes + " ") + $"Not approved: {why}", Expense.NotesMaxLength));
            expense.Cancel();
        });
        AuditTrail.Record(db, Now, actor.Session, AuditActions.ExpenseRejected, nameof(Expense), expense.Id.ToString(), $"{Summary(expense, category)} not approved: {why}");
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw Busy(ex);
        }
    }

    // ------------------------------------------------------------------ paying

    /// <summary>Records the payment of a bill entered as not paid yet.</summary>
    public Task<ExpenseResult> PayAsync(PayExpenseRequest request, CancellationToken cancellationToken = default) => PayAsync(request, staff: false, cancellationToken);

    /// <summary>Pays a salary or commission, for the Employees page ("Approve and pay staff").</summary>
    internal Task<ExpenseResult> PayStaffAsync(PayExpenseRequest request, CancellationToken cancellationToken) => PayAsync(request, staff: true, cancellationToken);

    private async Task<ExpenseResult> PayAsync(PayExpenseRequest request, bool staff, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var (actor, access, canApprove) = await DemandAsync(db, staff, cancellationToken);
        var expense = await VisibleAsync(db, access, request.ExpenseId, tracking: false, cancellationToken);
        if (expense.Status != DocumentStatus.Posted)
        {
            throw new AppValidationException("This expense must be approved before it can be paid.");
        }

        if (expense.IsReversal || await db.Expenses.AnyAsync(e => e.ReversesExpenseId == expense.Id, cancellationToken))
        {
            throw new AppValidationException($"{expense.Number} was reversed, so there is nothing to pay.");
        }

        if (await db.ExpensePayments.AsNoTracking().SingleOrDefaultAsync(p => p.ExpenseId == expense.Id, cancellationToken) is { } paid)
        {
            return AlreadyPaid(expense, paid, request.IdempotencyKey);
        }

        if (request.PaidOn > Today || request.PaidOn < expense.ExpenseDate)
        {
            throw new AppValidationException($"The payment date must be between {ExpenseText.Day(expense.ExpenseDate)} and today.");
        }

        var approval = request.CashSource == CashSource.Drawer && !canApprove
                       && await DrawerNeedsApprovalAsync(db, actor, expense.Amount, cancellationToken)
            ? await AskApprovalAsync(db, actor, $"Taking {ExpenseText.Rs(expense.Amount)} from the drawer must be approved.", "Pay expense", expense.Id, request.Approval,
                cancellationToken)
            : null;
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var category = await CategoryOfAsync(db, expense, cancellationToken);
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var source = await ExpensePosting.ResolveAsync(db, context, expense.BranchId, request.PaymentMethodId, request.CashSource, request.Reference, expense.Amount,
                request.PaidOn, Today, cancellationToken);
            var movement = DrawerEntry(source, expense, expense.Number!, category, request.IdempotencyKey, actor, approval);
            if (movement is not null)
            {
                db.CashMovements.Add(movement);
            }

            var payment = Guard.Domain(() => new ExpensePayment(expense.Id, request.PaidOn, expense.Amount, source.Method.Id, source.Cash, source.AccountId, movement?.Id,
                Text(request.Reference), Now, actor.User.Id, request.IdempotencyKey, approval?.Id));
            db.ExpensePayments.Add(payment);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                var payable = (await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken))[SystemAccounts.ExpensesPayable];
                await JournalAsync(db, expense, $"{expense.Number} paid: {category.Name}", payment.Id, request.PaidOn, payable, source.AccountId, actor, cancellationToken);
                AuditTrail.Record(db, Now, actor.Session, AuditActions.ExpensePaid, nameof(Expense), expense.Id.ToString(),
                    category.Privacy == ExpensePrivacy.Normal
                        ? $"{expense.Number} paid: {ExpenseText.Rs(expense.Amount)}, {source.Name}{Approved(approval)}."
                        : $"{expense.Number} paid{Approved(approval)}.");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                await using var fresh = dbFactory.CreateDbContext();
                return await fresh.ExpensePayments.AsNoTracking().SingleOrDefaultAsync(p => p.ExpenseId == expense.Id, cancellationToken) is { } first
                    ? AlreadyPaid(expense, first, request.IdempotencyKey)
                    : throw Busy(ex);
            }
        }

        logger.LogInformation("{User} paid expense {Number}", actor.Session.Username, expense.Number);
        return new ExpenseResult(expense.Id, expense.Number, false, $"{expense.Number} is paid: {ExpenseText.Rs(expense.Amount)}.");
    }

    private static ExpenseResult AlreadyPaid(Expense expense, ExpensePayment payment, Guid key) =>
        payment.IdempotencyKey == key
            ? new ExpenseResult(expense.Id, expense.Number, false, $"{expense.Number} is paid: {ExpenseText.Rs(expense.Amount)}.")
            : throw new AppValidationException($"{expense.Number} was already paid on {ExpenseText.Day(payment.PaidOn)}.");

    // ------------------------------------------------------------------ reversing

    /// <summary>
    /// Takes back a recorded expense with a new, numbered entry. The first entry stays as it was. Always with "Approve
    /// expense" (the person themselves or a manager).
    /// </summary>
    public Task<ExpenseResult> ReverseAsync(ReverseExpenseRequest request, CancellationToken cancellationToken = default) => ReverseAsync(request, staff: false, cancellationToken);

    /// <summary>Takes back a salary or commission, for the Employees page ("Approve and pay staff").</summary>
    internal Task<ExpenseResult> ReverseStaffAsync(ReverseExpenseRequest request, CancellationToken cancellationToken) => ReverseAsync(request, staff: true, cancellationToken);

    private async Task<ExpenseResult> ReverseAsync(ReverseExpenseRequest request, bool staff, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var (actor, access, canApprove) = await DemandAsync(db, staff, cancellationToken);
        if (await ByKeyAsync(db, request.IdempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var reason = Text(request.Reason) ?? throw new AppValidationException("Say why the expense is reversed.");
        var original = await VisibleAsync(db, access, request.ExpenseId, tracking: false, cancellationToken);
        if (original.Status != DocumentStatus.Posted)
        {
            throw new AppValidationException("This expense is not in the accounts, so there is nothing to reverse.");
        }

        if (original.IsReversal)
        {
            throw new AppValidationException("A reversal cannot itself be reversed. Enter the expense again instead.");
        }

        if (await db.Expenses.AnyAsync(e => e.ReversesExpenseId == original.Id, cancellationToken))
        {
            throw new AppValidationException($"{original.Number} was already reversed.");
        }

        var approval = canApprove
            ? null
            : await AskApprovalAsync(db, actor, "Reversing an expense must be approved.", "Reverse expense", original.Id, request.Approval, cancellationToken);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var category = await CategoryOfAsync(db, original, cancellationToken);
        var reversal = Guard.Domain(() => Expense.Reversal(original, reason, Today, actor.User.Id, request.IdempotencyKey, canApprove ? actor.User.Id : null, approval?.Id));
        string number;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                db.Expenses.Add(reversal);
                await db.SaveChangesAsync(cancellationToken);
                var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
                number = await NextNumberAsync(db, original.BranchId, cancellationToken);
                var backTo = accounts[SystemAccounts.ExpensesPayable];
                if (await db.ExpensePayments.AsNoTracking().SingleOrDefaultAsync(p => p.ExpenseId == original.Id, cancellationToken) is { } payment)
                {
                    (backTo, var movement) = await MoneyBackAsync(db, context, original, payment, number, request, approval, actor, accounts, cancellationToken);
                    if (movement is not null)
                    {
                        db.CashMovements.Add(movement);
                    }

                    db.ExpensePayments.Add(new ExpensePayment(reversal.Id, reversal.ExpenseDate, payment.Amount, payment.PaymentMethodId, payment.CashSource, backTo,
                        movement?.Id, payment.Reference, Now, actor.User.Id, Guid.CreateVersion7(), approval?.Id));
                }

                await JournalAsync(db, reversal, $"{number}: reversal of {original.Number} ({category.Name})", reversal.Id, reversal.ExpenseDate, backTo,
                    ExpensePosting.AccountOf(category, accounts), actor, cancellationToken);
                Guard.Domain(() => reversal.Post(number, Now, actor.User.Id));
                await Employees.CommissionPosting.ReversePayAsync(db, original.Id, reversal.Id, reason, actor.Session, Now, cancellationToken);
                AuditTrail.Record(db, Now, actor.Session, AuditActions.ExpenseReversed, nameof(Expense), original.Id.ToString(),
                    $"{original.Number} reversed by {number}"
                    + (category.Privacy == ExpensePrivacy.Normal ? $" ({Summary(original, category)}): {reason}" : string.Empty) + $"{Approved(approval)}.");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                await using var fresh = dbFactory.CreateDbContext();
                if (await ByKeyAsync(fresh, request.IdempotencyKey, cancellationToken) is { } first)
                {
                    return first;
                }

                throw await fresh.Expenses.AnyAsync(e => e.ReversesExpenseId == original.Id, cancellationToken)
                    ? new AppValidationException($"{original.Number} was already reversed.", ex)
                    : Busy(ex);
            }
        }

        logger.LogInformation("{User} reversed expense {Number} with {Reversal}", actor.Session.Username, original.Number, number);
        return new ExpenseResult(reversal.Id, number, false, $"{original.Number} is reversed by {number}. Both stay in the history.");
    }

    /// <summary>
    /// The account the money of a reversed expense goes back to, with the drawer entry for cash of the till. When that
    /// shift is already closed and the cash did not come back, the closing count has shown the difference: it is taken
    /// out of the cash differences again.
    /// </summary>
    private async Task<(Guid Account, CashMovement? Movement)> MoneyBackAsync(IAppDbContext db, BranchContext context, Expense original, ExpensePayment payment,
        string number, ReverseExpenseRequest request, ManagerApproval? approval, Actor actor, Dictionary<string, Guid> accounts, CancellationToken cancellationToken)
    {
        if (payment is not { CashSource: CashSource.Drawer, CashMovementId: { } movementId })
        {
            return (payment.AccountId, null);
        }

        var taken = await db.CashMovements.AsNoTracking().SingleAsync(m => m.Id == movementId, cancellationToken);
        if (await db.CashierShifts.AnyAsync(s => s.Id == taken.CashierShiftId && s.Status == ShiftStatus.Open, cancellationToken))
        {
            return (payment.AccountId, Guard.Domain(() => CashMovement.Reversal(taken, $"{original.Number} reversed by {number}", Now, actor.User.Id, Guid.CreateVersion7(),
                approval?.Id)));
        }

        if (!request.CashBackInDrawer)
        {
            return (accounts[SystemAccounts.CashShortages], null);
        }

        var open = original.BranchId == context.Branch.Id ? await ShiftService.OpenHereAsync(db, context.Branch, cancellationToken) : null;
        return open is null
            ? throw new AppValidationException("No shift is open on this computer, so cash cannot be put back into the drawer. Open a shift first.")
            : (payment.AccountId, Guard.Domain(() => new CashMovement(open.Value.Shift.Id, CashMovementType.Receipt, payment.Amount,
                $"Cash of {original.Number} put back ({number})", null, Now, actor.User.Id, Guid.CreateVersion7(), approval?.Id)));
    }

    // ------------------------------------------------------------------ posting

    private static Expense Draft(NewExpense request, Guid branchId, ExpenseCategory category, decimal amount, Guid userId)
    {
        var draft = new Expense(branchId, category.Id, Text(request.Description) ?? category.Name, amount, request.Date, Text(request.Payee), Text(request.Reference), userId,
            request.IdempotencyKey);
        draft.SetNotes(Text(request.Notes));
        if (request.IsPaid)
        {
            draft.SetPaid(request.PaymentMethodId ?? throw new DomainException("Choose how it was paid."), request.CashSource);
        }
        else
        {
            draft.SetUnpaid(request.DueDate is { } due && due < request.Date
                ? throw new DomainException("The \"pay by\" date is before the expense date.")
                : request.DueDate);
        }

        if (request is { RecurringExpenseId: { } id, RecurringDueDate: { } dueDate })
        {
            draft.SetRecurring(id, dueDate);
        }

        return draft;
    }

    /// <summary>Numbers and posts a saved draft with its payment, drawer entry and journal entry. Call it inside the transaction.</summary>
    private async Task<string> PostAsync(IAppDbContext db, BranchContext context, Expense expense, ExpenseCategory category, Actor actor, ManagerApproval? approval,
        CancellationToken cancellationToken)
    {
        var number = await NextNumberAsync(db, expense.BranchId, cancellationToken);
        var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
        var credit = accounts[SystemAccounts.ExpensesPayable];
        if (expense.PaidAtEntry)
        {
            var source = await ExpensePosting.ResolveAsync(db, context, expense.BranchId, expense.PaymentMethodId, expense.CashSource, expense.Reference, expense.Amount,
                expense.ExpenseDate, Today, cancellationToken);
            var movement = DrawerEntry(source, expense, number, category, expense.IdempotencyKey, actor, approval);
            if (movement is not null)
            {
                db.CashMovements.Add(movement);
            }

            db.ExpensePayments.Add(Guard.Domain(() => new ExpensePayment(expense.Id, expense.ExpenseDate, expense.Amount, source.Method.Id, source.Cash, source.AccountId,
                movement?.Id, expense.Reference, Now, actor.User.Id, expense.IdempotencyKey, approval?.Id)));
            credit = source.AccountId;
        }

        // A private category (salaries) shows only its name in the accounts: the voucher has the details.
        var text = category.Privacy == ExpensePrivacy.Normal && expense.Description != category.Name ? $"{category.Name} - {expense.Description}" : category.Name;
        await JournalAsync(db, expense, $"{number}: {text}", expense.Id, expense.ExpenseDate, ExpensePosting.AccountOf(category, accounts), credit, actor, cancellationToken);
        Guard.Domain(() => expense.Post(number, Now, actor.User.Id));
        return number;
    }

    /// <summary>
    /// Records a salary or commission as an expense of the shop, inside the caller's transaction: the caller checked the
    /// person's permission, which counts as the approval. Returns the expense and its number; the caller saves.
    /// </summary>
    internal async Task<(Guid Id, string Number)> PostStaffAsync(IAppDbContext db, BranchContext context, Guid branchId, Actor actor, string accountCode, DateOnly date, string description,
        decimal amount, string payee, string? notes, Employees.PayMoney? money, Guid key, CancellationToken cancellationToken)
    {
        var account = (await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken))[accountCode];
        var category = (await db.ExpenseCategories.AsNoTracking().Where(c => c.OrganizationId == context.Organization.Id && c.AccountId == account).ToListAsync(cancellationToken))
            .OrderByDescending(c => c.Privacy == ExpensePrivacy.Salary).ThenByDescending(c => c.IsActive).FirstOrDefault()
            ?? throw new AppValidationException("The expense category for salaries or commission is missing. Add it on the Expenses page first.");
        var expense = Guard.Domain(() =>
        {
            var draft = Draft(new NewExpense(branchId, date, category.Id, Short(description, Expense.DescriptionMaxLength), CheckAmount(amount), key)
            {
                IsPaid = money is not null,
                PaymentMethodId = money?.PaymentMethodId,
                CashSource = money?.CashSource,
                Reference = money?.Reference,
                Payee = Short(payee, Expense.PayeeMaxLength),
                Notes = notes,
            }, branchId, category, amount, actor.User.Id);
            draft.SetApproval(actor.User.Id, null);
            return draft;
        });
        db.Expenses.Add(expense);
        await db.SaveChangesAsync(cancellationToken);
        return (expense.Id, await PostAsync(db, context, expense, category, actor, null, cancellationToken));
    }

    private Task<string> JournalAsync(IAppDbContext db, Expense expense, string description, Guid sourceId, DateOnly date, Guid debit, Guid credit, Actor actor,
        CancellationToken cancellationToken) =>
        InventoryJournal.PostToAccountsAsync(db, expense.BranchId, date, description, DocumentType.Expense, sourceId, [(debit, credit, expense.Amount)], Now, actor.User.Id,
            cancellationToken);

    private static async Task<string> NextNumberAsync(IAppDbContext db, Guid branchId, CancellationToken cancellationToken) =>
        await DocumentNumbers.NextAsync(db, await db.Branches.SingleAsync(b => b.Id == branchId, cancellationToken), DocumentType.Expense, cancellationToken);

    /// <summary>The entry of the open shift for cash taken from its drawer; null for other money.</summary>
    private CashMovement? DrawerEntry(MoneySource source, Expense expense, string number, ExpenseCategory category, Guid key, Actor actor, ManagerApproval? approval)
    {
        if (source.Shift is not { } shift)
        {
            return null;
        }

        var isPrivate = category.Privacy != ExpensePrivacy.Normal;
        return Guard.Domain(() => new CashMovement(shift.Id, CashMovementType.Expense, expense.Amount,
            isPrivate ? $"{number}: expense" : Short($"{number}: {expense.Description}", CashMovement.ReasonMaxLength),
            isPrivate || expense.Payee is null ? null : Short(expense.Payee, CashMovement.ReferenceMaxLength), Now, actor.User.Id, key, approval?.Id));
    }

    // ------------------------------------------------------------------ approvals

    /// <summary>Whether the entry needs approving, and whether it waits for it or was approved on the spot.</summary>
    private async Task<(bool Needed, bool Wait, ManagerApproval? Approval)> EntryApprovalAsync(IAppDbContext db, Actor actor, NewExpense request, decimal amount,
        CancellationToken cancellationToken)
    {
        var limit = await SystemSettingsService.ReadExpenseApprovalLimitAsync(db, cancellationToken);
        var fromDrawer = request is { IsPaid: true, CashSource: CashSource.Drawer };
        var overLimit = amount > limit;
        if (!overLimit && !(fromDrawer && await DrawerNeedsApprovalAsync(db, actor, amount, cancellationToken)))
        {
            return (false, false, null);
        }

        if (actor.Permissions.Contains(Permissions.AccountsApproveExpense))
        {
            return (true, false, null);
        }

        if (request.SendForApproval && request.Approval is null)
        {
            return fromDrawer
                ? throw new AppValidationException(
                    "Cash can be taken from the drawer only once the expense is approved. Ask a manager to approve it now, or save it as not paid yet.")
                : (true, true, null);
        }

        var reason = !overLimit ? $"Taking {ExpenseText.Rs(amount)} from the drawer must be approved."
            : limit > 0 ? $"Expenses above {ExpenseText.Rs(limit)} must be approved." : "Expenses must be approved.";
        return (true, false, await AskApprovalAsync(db, actor, reason, "Record expense", null, request.Approval, cancellationToken));
    }

    /// <summary>The cash page's own limit for paying expenses from the drawer also applies here.</summary>
    private static async Task<bool> DrawerNeedsApprovalAsync(IAppDbContext db, Actor actor, decimal amount, CancellationToken cancellationToken) =>
        !actor.Permissions.Contains(Permissions.SalesApproveCash)
        && (await SystemSettingsService.ReadCashPolicyAsync(db, cancellationToken)).NeedsApproval(CashMovementType.Expense, amount);

    private async Task<ManagerApproval> AskApprovalAsync(IAppDbContext db, Actor actor, string reason, string action, Guid? expenseId, ManagerApprovalRequest? approval,
        CancellationToken cancellationToken)
    {
        if (approval is null)
        {
            throw new ManagerApprovalRequiredException(reason + " Ask someone who may approve expenses.", Permissions.AccountsApproveExpense);
        }

        var outcome = await ManagerApprovals.VerifyAsync(db, passwordHasher, Now,
            approval with { Permission = Permissions.AccountsApproveExpense, Action = action, EntityType = nameof(Expense), EntityId = expenseId?.ToString() },
            actor.User.Id, $"{actor.User.DisplayName} ({actor.User.Username})", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return outcome.Approval ?? throw new AppValidationException(outcome.Error!);
    }

    private static async Task<string?> ApproverAsync(IAppDbContext db, Expense expense, CancellationToken cancellationToken) =>
        expense.ApprovalId is { } approvalId
            ? await db.ManagerApprovals.AsNoTracking().Where(a => a.Id == approvalId).Select(a => a.ApprovedByName).FirstOrDefaultAsync(cancellationToken)
            : expense.ApprovedByUserId is { } userId ? await ShiftService.NameAsync(db, userId, cancellationToken) : null;

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// The person, what they may see, and whether they may approve. "Approve and pay staff" covers salaries and commission
    /// from the Employees page without the permissions of the Expenses page.
    /// </summary>
    private async Task<(Actor Actor, ExpenseAccess Access, bool CanApprove)> DemandAsync(IAppDbContext db, bool staff, CancellationToken cancellationToken)
    {
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, staff ? Permissions.EmployeesPay : Permissions.AccountsCreateExpense, cancellationToken);
        var access = ExpenseAccess.Of(actor);
        return staff
            ? (actor, new ExpenseAccess(All: true, access.Salaries, Confidential: false, actor.User.Id), true)
            : (actor, access, actor.Permissions.Contains(Permissions.AccountsApproveExpense));
    }

    /// <summary>Anyone who may enter or see expenses may open the page; what they see is limited by <see cref="ExpenseAccess"/>.</summary>
    private AuthenticatedUser DemandPage()
    {
        var session = userContext.DemandAuthenticated();
        return session.HasPermission(Permissions.AccountsCreateExpense) || session.HasPermission(Permissions.AccountsApproveExpense)
            ? session
            : userContext.Demand(Permissions.AccountsViewExpenses);
    }

    /// <summary>Recorded bills that are neither paid nor reversed.</summary>
    internal static IQueryable<Expense> Unpaid(IQueryable<Expense> expenses, IAppDbContext db) =>
        expenses.Where(e => e.Status == DocumentStatus.Posted && e.ReversesExpenseId == null && !db.ExpensePayments.Any(p => p.ExpenseId == e.Id)
            && !db.Expenses.Any(r => r.ReversesExpenseId == e.Id));

    private static async Task<Expense> VisibleAsync(IAppDbContext db, ExpenseAccess access, Guid expenseId, bool tracking, CancellationToken cancellationToken)
    {
        var query = tracking ? db.Expenses : db.Expenses.AsNoTracking();
        var expense = await query.SingleOrDefaultAsync(e => e.Id == expenseId, cancellationToken) ?? throw new NotFoundException("The expense no longer exists.");
        return access.CanSee((await CategoryOfAsync(db, expense, cancellationToken)).Privacy, expense.EnteredByUserId)
            ? expense
            : throw new PermissionDeniedException("You may not see this expense.") { Permission = Permissions.AccountsViewExpenses };
    }

    private static Task<ExpenseCategory> CategoryOfAsync(IAppDbContext db, Expense expense, CancellationToken cancellationToken) =>
        db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == expense.ExpenseCategoryId, cancellationToken);

    private static async Task<(Expense Expense, ExpenseCategory Category)> WaitingAsync(IAppDbContext db, Actor actor, Guid expenseId, CancellationToken cancellationToken)
    {
        var expense = await VisibleAsync(db, ExpenseAccess.Of(actor), expenseId, tracking: true, cancellationToken);
        return (expense, await CategoryOfAsync(db, expense, cancellationToken));
    }

    internal static async Task<ExpenseCategory> CategoryAsync(IAppDbContext db, Guid organizationId, ExpenseAccess access, Guid categoryId, CancellationToken cancellationToken)
    {
        var category = await db.ExpenseCategories.AsNoTracking().SingleOrDefaultAsync(c => c.Id == categoryId && c.OrganizationId == organizationId, cancellationToken);
        return category is { IsActive: true } && access.CanSee(category.Privacy) ? category : throw new AppValidationException("Choose what the expense is for.");
    }

    private async Task<RecurringExpense> EnsureTemplateAsync(IAppDbContext db, Guid templateId, Guid branchId, DateOnly? dueDate, bool tracking,
        CancellationToken cancellationToken)
    {
        var query = tracking ? db.RecurringExpenses : db.RecurringExpenses.AsNoTracking();
        var template = await query.SingleOrDefaultAsync(r => r.Id == templateId, cancellationToken)
            ?? throw new AppValidationException("This regular expense no longer exists. Refresh the page.");
        if (template.NextDueDate != dueDate)
        {
            throw new AppValidationException($"\"{template.Description}\" for that date was already entered or skipped. Refresh the page.");
        }

        if (template.BranchId != branchId)
        {
            throw new AppValidationException("This regular expense belongs to another branch.");
        }

        return template.IsDue(Today.AddDays(ExpenseSetupService.DueSoonDays))
            ? template
            : throw new AppValidationException($"\"{template.Description}\" is not due until {ExpenseText.Day(template.NextDueDate)}.");
    }

    /// <summary>Regular expenses that are due, or will be within a few days, oldest first.</summary>
    internal static async Task<List<RecurringExpense>> DueAsync(IAppDbContext db, ExpenseAccess access, DateOnly today, CancellationToken cancellationToken)
    {
        var soon = today.AddDays(ExpenseSetupService.DueSoonDays);
        var due = await db.RecurringExpenses.AsNoTracking().Where(r => r.IsActive && r.NextDueDate <= soon).OrderBy(r => r.NextDueDate).ToListAsync(cancellationToken);
        var ids = due.Select(r => r.ExpenseCategoryId).Distinct().ToList();
        var privacy = await db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Privacy, cancellationToken);
        return [.. due.Where(r => !r.IsFinished && access.CanSee(privacy[r.ExpenseCategoryId]))];
    }

    private static async Task WarnDuplicateAsync(IAppDbContext db, Guid branchId, ExpenseCategory category, decimal amount, DateOnly date, CancellationToken cancellationToken)
    {
        var same = await db.Expenses.AsNoTracking().Where(e => e.BranchId == branchId && e.ExpenseCategoryId == category.Id && e.ExpenseDate == date && e.Amount == amount
                && e.Status != DocumentStatus.Cancelled && e.ReversesExpenseId == null && !db.Expenses.Any(r => r.ReversesExpenseId == e.Id))
            .Select(e => new { e.Number, e.Description }).FirstOrDefaultAsync(cancellationToken);
        if (same is not null)
        {
            throw new PossibleDuplicateExpenseException(
                $"{category.Name} of {ExpenseText.Rs(amount)} for {ExpenseText.Day(date)} is already entered ({same.Number ?? "waiting for approval"}: {same.Description}).");
        }
    }

    private static async Task<ExpenseResult?> ByKeyAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken) =>
        await db.Expenses.AsNoTracking().SingleOrDefaultAsync(e => e.IdempotencyKey == key, cancellationToken) switch
        {
            null => null,
            { Status: DocumentStatus.Posted } e => new ExpenseResult(e.Id, e.Number, false, Recorded(e.Number!, e.Amount, e.PaidAtEntry)),
            { } e => new ExpenseResult(e.Id, null, true, SentForApproval),
        };

    private static async Task<List<ExpenseItem>> ItemsAsync(IAppDbContext db, IReadOnlyList<Expense> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var categories = await db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var branches = await db.Branches.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
        var methods = await db.PaymentMethods.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var userIds = rows.Select(r => r.EnteredByUserId).Distinct().ToList();
        var users = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        var payments = new Dictionary<Guid, (Guid Method, CashSource? Cash)>();
        var reversed = new HashSet<Guid>();
        var withReceipt = new HashSet<Guid>();
        foreach (var chunk in rows.Select(r => r.Id).Chunk(500))
        {
            foreach (var p in await db.ExpensePayments.AsNoTracking().Where(p => chunk.Contains(p.ExpenseId))
                         .Select(p => new { p.ExpenseId, p.PaymentMethodId, p.CashSource }).ToListAsync(cancellationToken))
            {
                payments[p.ExpenseId] = (p.PaymentMethodId, p.CashSource);
            }

            reversed.UnionWith(await db.Expenses.AsNoTracking().Where(e => e.ReversesExpenseId != null && chunk.Contains(e.ReversesExpenseId.Value))
                .Select(e => e.ReversesExpenseId!.Value).ToListAsync(cancellationToken));
            withReceipt.UnionWith(await db.ExpenseAttachments.AsNoTracking().Where(a => chunk.Contains(a.ExpenseId)).Select(a => a.ExpenseId).Distinct()
                .ToListAsync(cancellationToken));
        }

        string Method(Guid id, CashSource? cash) => ExpenseText.PaidBy(methods.GetValueOrDefault(id) ?? "Unknown", cash);
        return [.. rows.Select(e =>
        {
            var paid = payments.TryGetValue(e.Id, out var payment);
            var state = e.Status switch
            {
                DocumentStatus.Draft => ExpenseState.Waiting,
                DocumentStatus.Cancelled => ExpenseState.NotApproved,
                _ => e.IsReversal ? ExpenseState.Reversal : reversed.Contains(e.Id) ? ExpenseState.Reversed : paid ? ExpenseState.Paid : ExpenseState.Unpaid,
            };
            var paidBy = paid ? Method(payment.Method, payment.Cash) : e.PaymentMethodId is { } planned ? Method(planned, e.CashSource) : "Not paid yet";
            return new ExpenseItem(e.Id, e.Number, e.ExpenseDate, e.ExpenseCategoryId, categories.GetValueOrDefault(e.ExpenseCategoryId) ?? "Unknown", e.Description, e.Payee,
                e.Amount, state, paidBy, e.DueDate, users.GetValueOrDefault(e.EnteredByUserId) ?? "Unknown", withReceipt.Contains(e.Id),
                branches.GetValueOrDefault(e.BranchId) ?? "Unknown");
        })];
    }

    private static async Task<string> NameAsync(IAppDbContext db, Guid? userId, CancellationToken cancellationToken) =>
        userId is { } id ? await ShiftService.NameAsync(db, id, cancellationToken) : "Unknown";

    /// <summary>A plain message when someone else saved at the same moment; any other database error stays as it is.</summary>
    private static Exception Busy(DbUpdateException ex) =>
        ex is DbUpdateConcurrencyException
            ? new AppValidationException("Someone else saved at the same moment. Nothing was recorded; please try again.", ex)
            : ex;

    private static string Recorded(string number, decimal amount, bool paid) => $"{number} recorded: {ExpenseText.Rs(amount)}" + (paid ? "." : ", not paid yet.");

    /// <summary>For the activity log, which people who may not see salaries can read.</summary>
    private static string Summary(Expense expense, ExpenseCategory category) =>
        category.Privacy == ExpensePrivacy.Normal
            ? $"{category.Name} {ExpenseText.Rs(expense.Amount)} on {ExpenseText.Day(expense.ExpenseDate)}"
              + (expense.Description == category.Name ? string.Empty : $", {expense.Description}")
            : $"private expense on {ExpenseText.Day(expense.ExpenseDate)}";

    private static string Approved(ManagerApproval? approval) => approval is null ? string.Empty : $", approved by {approval.ApprovedByName}";

    internal static decimal CheckAmount(decimal amount) =>
        amount <= 0
            ? throw new AppValidationException("Type the amount.")
            : amount > MaxAmount || decimal.Round(amount, 2) != amount
                ? throw new AppValidationException("Type the amount in rupees (up to 2 decimals).")
                : amount;

    private void CheckDate(DateOnly date)
    {
        if (date > Today)
        {
            throw new AppValidationException("The expense date cannot be in the future. For a bill to pay later, use the bill's date and choose \"Not paid yet\".");
        }

        if (date < Today.AddYears(-5))
        {
            throw new AppValidationException("Check the expense date: it is more than 5 years ago.");
        }
    }

    internal static void CheckKey(Guid key)
    {
        if (key == Guid.Empty)
        {
            throw new ArgumentException("The entry needs its key.", nameof(key));
        }
    }

    internal static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Short(string text, int length) => PurchaseText.Truncate(text, length);
}
