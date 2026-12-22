using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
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

/// <summary>A way a customer can pay what they owe, or buy a gift card.</summary>
public sealed record ReceiptOption(Guid MethodId, string Name, bool IsCash, bool RequiresReference, string? Hint)
{
    public override string ToString() => Name;
}

/// <param name="Balance">What the customer owes; below zero it is credit the customer has in hand.</param>
public sealed record CustomerBalanceItem(Guid Id, string Code, string Name, string? Phone, decimal Balance, decimal CreditLimit, bool HasOpeningBalance);

/// <summary>What a customer owes by how long ago it was bought, oldest paid first. <see cref="Advance"/> is credit in hand.</summary>
public sealed record CustomerAgeingRow(Guid CustomerId, string Code, string Name, string? Phone, decimal Days30, decimal Days60, decimal Days90, decimal Older, decimal Advance)
{
    public decimal Owed => Days30 + Days60 + Days90 + Older;
}

/// <param name="Change">Above zero the customer owes more.</param>
/// <param name="PaymentId">Set on a payment that can still be taken back.</param>
public sealed record CustomerStatementLine(DateOnly Date, string Kind, string? Number, string Description, decimal Change, decimal Balance, Guid? PaymentId);

public sealed record CustomerStatement(CustomerBalanceItem Customer, DateOnly From, DateOnly To, decimal BroughtForward, IReadOnlyList<CustomerStatementLine> Lines, decimal Closing);

public sealed record CustomerPaymentRequest(Guid IdempotencyKey, Guid CustomerId, Guid PaymentMethodId, decimal Amount, DateOnly Date, string? Reference);

/// <param name="Balance">What the customer still owes after the payment (below zero: credit in hand).</param>
/// <summary>Everything the receipt of a customer's payment shows.</summary>
public sealed record CustomerPaymentReceipt(Guid PaymentId, string Number, DateTime PostedAtUtc, DateOnly Date, string Customer, string CustomerCode, string? CustomerPhone,
    string Method, string? Reference, decimal Amount, decimal BalanceBefore, decimal BalanceAfter, string ReceivedBy, bool IsTakenBack, bool IsReprint)
{
    /// <summary>The shop's details of the day of the payment.</summary>
    public Domain.Settings.BusinessDetails? Business { get; init; }
}

public sealed record CustomerPaymentResult(Guid Id, string Number, decimal Amount, decimal Balance, bool AlreadyRecorded);

/// <summary>One change of a customer's balance, whatever document made it.</summary>
internal sealed record CustomerEvent(Guid CustomerId, DateOnly Date, DateTime AtUtc, string Kind, string? Number, string Description, decimal Change, Guid? PaymentId = null,
    Guid? TakesBack = null);

/// <summary>The operations of <see cref="CustomerAccountService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ICustomerAccountService
{
    Task<IReadOnlyList<CustomerBalanceItem>> GetListAsync(string? search = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReceiptOption>> GetPaymentOptionsAsync(CancellationToken cancellationToken = default);
    Task<CustomerPaymentResult> ReceivePaymentAsync(CustomerPaymentRequest request, CancellationToken cancellationToken = default);
    Task<CustomerPaymentReceipt> GetPaymentReceiptAsync(Guid paymentId, bool again, CancellationToken cancellationToken = default);
    Task<string> ReversePaymentAsync(Guid paymentId, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default);
    Task<string> SetOpeningBalanceAsync(Guid customerId, decimal amount, DateOnly asOf, Guid idempotencyKey, CancellationToken cancellationToken = default);
    Task<string> WriteOffAsync(Guid customerId, decimal amount, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default);
    Task<CustomerStatement> GetStatementAsync(Guid customerId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CustomerAgeingRow>> GetAgeingAsync(CancellationToken cancellationToken = default);
    Task<(decimal Ledgers, decimal Account)> ReconcileAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// What customers owe: payments they make, balances from before the system, and amounts written off. A payment is money
/// against the Customers account; it is never a second sale.
/// </summary>
public sealed class CustomerAccountService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<CustomerAccountService> logger) : ICustomerAccountService
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    private void DemandRead()
    {
        if (!userContext.HasPermission(Permissions.AccountsReceivePayments) && !userContext.HasPermission(Permissions.CustomersView))
        {
            AccountsAccess.DemandFigures(userContext);
        }
    }

    /// <summary>The customers with a balance, most owed first; with <paramref name="search"/>, also customers who owe nothing.</summary>
    public async Task<IReadOnlyList<CustomerBalanceItem>> GetListAsync(string? search = null, CancellationToken cancellationToken = default)
    {
        DemandRead();
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var customers = await db.Customers.AsNoTracking().Where(c => c.OrganizationId == organizationId).ToListAsync(cancellationToken);
        var balances = await SaleService.CustomerBalancesAsync(db, [.. customers.Select(c => c.Id)], cancellationToken);
        var opening = (await db.CustomerAccountEntries.AsNoTracking().Where(e => e.Kind == CustomerEntryKind.OpeningBalance).Select(e => e.CustomerId)
            .ToListAsync(cancellationToken)).ToHashSet();
        var text = ExpenseService.Text(search);
        var digits = text is null ? string.Empty : new string([.. text.Where(char.IsAsciiDigit)]);
        return [.. customers
            .Where(c => text is null
                ? balances[c.Id] != 0
                : c.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || c.Code.Contains(text, StringComparison.OrdinalIgnoreCase)
                  || (digits.Length >= 3 && c.Phone is { } phone && new string([.. phone.Where(char.IsAsciiDigit)]).Contains(digits, StringComparison.Ordinal)))
            .OrderByDescending(c => balances[c.Id]).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Take(500)
            .Select(c => new CustomerBalanceItem(c.Id, c.Code, c.Name, c.Phone, balances[c.Id], c.CreditLimit, opening.Contains(c.Id)))];
    }

    /// <summary>How customers can pay here and now: cash only while a shift is open on this computer.</summary>
    public async Task<IReadOnlyList<ReceiptOption>> GetPaymentOptionsAsync(CancellationToken cancellationToken = default)
    {
        DemandRead();
        await using var db = dbFactory.CreateDbContext();
        return await ReceiptMoney.OptionsAsync(db, await BranchContext.GetAsync(db, tracking: false, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Records money a customer paid towards what they owe. More than is owed becomes credit in hand. The same request
    /// (same key) is recorded once: sending it again returns the first payment.
    /// </summary>
    public async Task<CustomerPaymentResult> ReceivePaymentAsync(CustomerPaymentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ExpenseService.CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsReceivePayments, cancellationToken);
        if (await PaymentByKeyAsync(db, request.IdempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var amount = ExpenseService.CheckAmount(request.Amount);
        CheckDate(request.Date);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        CustomerPaymentResult result;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var customer = await CustomerAsync(db, context, request.CustomerId, cancellationToken);
            var (method, accountId) = await ReceiptMoney.ResolveAsync(db, context, request.PaymentMethodId, request.Reference, cancellationToken);
            var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
            try
            {
                var shift = method.Kind == PaymentKind.Cash ? await ShiftService.OpenHereAsync(db, context.Branch, cancellationToken) : null;
                var payment = Guard.Domain(() => new CustomerPayment(context.Branch.Id, customer.Id, method.Id, shift?.Shift.Id, amount, request.Date,
                    ExpenseService.Text(request.Reference), request.IdempotencyKey));
                db.CustomerPayments.Add(payment);
                await Receipts.ReceiptSnapshots.AddAsync(db, ReceiptDocumentKind.CustomerPayment, payment.Id, payment.BranchId, Now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                var number = await StockService.NextNumberAsync(db, context.Branch.Id, DocumentType.CustomerPayment, cancellationToken);
                if (method.Kind == PaymentKind.Cash)
                {
                    await AccountsDrawer.PutInAsync(db, context, amount, $"{number}: {customer.Name} paid their account", payment.Reference, request.IdempotencyKey, request.Date,
                        Today, actor.User.Id, Now, cancellationToken);
                    payment.SetCashMovement(db.CashMovements.Local.Single(m => m.IdempotencyKey == request.IdempotencyKey).Id);
                }

                var journal = await InventoryJournal.PostToAccountsAsync(db, context.Branch.Id, request.Date, $"{number}: {customer.Name} paid by {method.Name}",
                    DocumentType.CustomerPayment, payment.Id, [(accountId, accounts[SystemAccounts.Customers], amount)], Now, actor.User.Id, cancellationToken);
                Guard.Domain(() => payment.Post(number, Now, actor.User.Id));
                await db.SaveChangesAsync(cancellationToken);
                var balance = await SaleService.CustomerBalanceAsync(db, customer.Id, cancellationToken);
                AuditTrail.Record(db, Now, actor.Session, AuditActions.CustomerPaymentReceived, nameof(CustomerPayment), payment.Id.ToString(),
                    $"{number}: {Ledger.Rs(amount)} from {customer.Code} {customer.Name} by {method.Name}; balance {Ledger.Rs(balance)}; journal {journal}.")
                    .With(newValues: AuditValues.Of(("Number", number), ("Customer", customer.Code), ("Amount", amount), ("Method", method.Name), ("Customer balance", balance)));
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                result = new CustomerPaymentResult(payment.Id, number, amount, balance, AlreadyRecorded: false);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                await using var fresh = dbFactory.CreateDbContext();
                return await PaymentByKeyAsync(fresh, request.IdempotencyKey, cancellationToken) ?? throw Busy(ex);
            }
        }

        logger.LogInformation("{User} recorded customer payment {Number}", actor.Session.Username, result.Number);
        return result;
    }

    /// <summary>
    /// The receipt of a customer's payment, with what the customer owed before and after it. Printed again later it shows
    /// the same figures and the shop's details of that day; a reprint is written in the activity log.
    /// </summary>
    public async Task<CustomerPaymentReceipt> GetPaymentReceiptAsync(Guid paymentId, bool again, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.AccountsReceivePayments);
        await using var db = dbFactory.CreateDbContext();
        var payment = await db.CustomerPayments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == paymentId && p.Status == DocumentStatus.Posted, cancellationToken)
            ?? throw new NotFoundException("The payment no longer exists.");
        var customer = await db.Customers.AsNoTracking().IgnoreQueryFilters().SingleAsync(c => c.Id == payment.CustomerId, cancellationToken);
        var method = await db.PaymentMethods.AsNoTracking().IgnoreQueryFilters().Where(m => m.Id == payment.PaymentMethodId).Select(m => m.Name).SingleAsync(cancellationToken);
        var receivedBy = await db.Users.AsNoTracking().Where(u => u.Id == payment.PostedByUserId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken);
        var events = await EventsAsync(db, customer.Id, cancellationToken);
        var before = events.Where(e => e.AtUtc < payment.PostedAtUtc!.Value).Sum(e => e.Change);
        var takenBack = await db.CustomerAccountEntries.AnyAsync(e => e.PaymentId == payment.Id, cancellationToken);
        var business = await Receipts.ReceiptSnapshots.FindAsync(db, ReceiptDocumentKind.CustomerPayment, payment.Id, payment.BranchId, cancellationToken);
        if (again)
        {
            AuditTrail.Record(db, Now, session, AuditActions.ReceiptPrinted, nameof(CustomerPayment), payment.Id.ToString(), $"Receipt {payment.Number} printed again.");
            await db.SaveChangesAsync(cancellationToken);
        }

        return new CustomerPaymentReceipt(payment.Id, payment.Number!, payment.PostedAtUtc!.Value, payment.PaymentDate, customer.Name, customer.Code, customer.Phone, method,
            payment.Reference, payment.Amount, before, before - payment.Amount, receivedBy ?? string.Empty, takenBack, again)
        {
            Business = business,
        };
    }

    /// <summary>Takes back a payment entered by mistake: the customer owes the amount again. The payment stays in the history.</summary>
    public Task<string> ReversePaymentAsync(Guid paymentId, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        EntryAsync(idempotencyKey, AuditActions.CustomerPaymentReversed, async (db, context, accounts, actor, id) =>
        {
            var why = ExpenseService.Text(reason) ?? throw new AppValidationException("Say why the payment is taken back.");
            var payment = await db.CustomerPayments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == paymentId && p.Status == DocumentStatus.Posted, cancellationToken)
                ?? throw new NotFoundException("The payment no longer exists.");
            if (await db.CustomerAccountEntries.AnyAsync(e => e.PaymentId == payment.Id, cancellationToken))
            {
                throw new AppValidationException($"{payment.Number} was already taken back.");
            }

            await AccountsDrawer.TakeBackAsync(db, context, payment.IdempotencyKey, $"{payment.Number} taken back", actor.User.Id, Now, cancellationToken);
            var entryId = await db.JournalEntries.Where(j => j.SourceDocumentType == DocumentType.CustomerPayment && j.SourceDocumentId == payment.Id && j.ReversesEntryId == null)
                .Select(j => j.Id).SingleAsync(cancellationToken);
            var date = Today < payment.PaymentDate ? payment.PaymentDate : Today;
            var entry = await InventoryJournal.ReverseEntryAsync(db, entryId, date, $"{payment.Number} taken back: {why}", Now, actor.User.Id, cancellationToken);
            return (new CustomerAccountEntry(id, payment.BranchId, payment.CustomerId, CustomerEntryKind.PaymentReversal, date, payment.Amount,
                Short($"{payment.Number} taken back: {why}"), payment.Id, entry.Number!, Now, actor.User.Id, idempotencyKey), $"{payment.Number} taken back: {why}");
        }, cancellationToken);

    /// <summary>
    /// What the customer owed (or, below zero, had in hand) when the shop started using the system, against opening
    /// balance equity. Once per customer.
    /// </summary>
    public Task<string> SetOpeningBalanceAsync(Guid customerId, decimal amount, DateOnly asOf, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        EntryAsync(idempotencyKey, AuditActions.CustomerOpeningBalancePosted, async (db, context, accounts, actor, id) =>
        {
            CheckDate(asOf);
            var customer = await CustomerAsync(db, context, customerId, cancellationToken);
            if (await db.CustomerAccountEntries.AnyAsync(e => e.CustomerId == customer.Id && e.Kind == CustomerEntryKind.OpeningBalance, cancellationToken))
            {
                throw new AppValidationException($"The opening balance of {customer.Name} was already entered.");
            }

            return await OpeningAsync(db, context, accounts, customer, amount, asOf, id, idempotencyKey, Now, actor.User.Id, cancellationToken);
        }, cancellationToken);

    /// <summary>The opening balance of a customer with its journal, inside the caller's transaction (the caller adds and saves the entry).</summary>
    internal static async Task<(CustomerAccountEntry Entry, string Details)> OpeningAsync(IAppDbContext db, BranchContext context, Dictionary<string, Guid> accounts,
        Customer customer, decimal amount, DateOnly asOf, Guid id, Guid idempotencyKey, DateTime now, Guid userId, CancellationToken cancellationToken)
    {
        ExpenseService.CheckAmount(Math.Abs(amount));
        var description = amount > 0 ? "Owed before the system was used" : "Credit in hand before the system was used";
        var (customers, equity) = (accounts[SystemAccounts.Customers], accounts[SystemAccounts.OpeningBalanceEquity]);
        var journal = await InventoryJournal.PostToAccountsAsync(db, context.Branch.Id, asOf, $"Opening balance of {customer.Name}", DocumentType.OpeningBalance, id,
            [amount > 0 ? (customers, equity, amount) : (equity, customers, -amount)], now, userId, cancellationToken);
        return (new CustomerAccountEntry(id, context.Branch.Id, customer.Id, CustomerEntryKind.OpeningBalance, asOf, amount, description, null, journal, now, userId,
            idempotencyKey), $"{customer.Code} {customer.Name}: {Ledger.Rs(amount)} on {asOf:dd-MMM-yyyy}; journal {journal}.");
    }

    /// <summary>Gives up an amount the customer will never pay: it leaves their account and becomes a bad debt expense.</summary>
    public Task<string> WriteOffAsync(Guid customerId, decimal amount, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        EntryAsync(idempotencyKey, AuditActions.CustomerBalanceWrittenOff, async (db, context, accounts, actor, id) =>
        {
            ExpenseService.CheckAmount(amount);
            var why = ExpenseService.Text(reason) ?? throw new AppValidationException("Say why the amount is written off.");
            var customer = await CustomerAsync(db, context, customerId, cancellationToken);
            var owed = await SaleService.CustomerBalanceAsync(db, customer.Id, cancellationToken);
            if (amount > owed)
            {
                throw new AppValidationException($"{customer.Name} owes only {Ledger.Rs(Math.Max(owed, 0))}.");
            }

            var journal = await InventoryJournal.PostToAccountsAsync(db, context.Branch.Id, Today, $"Written off for {customer.Name}: {why}", DocumentType.CustomerAccount, id,
                [(accounts[SystemAccounts.BadDebts], accounts[SystemAccounts.Customers], amount)], Now, actor.User.Id, cancellationToken);
            return (new CustomerAccountEntry(id, context.Branch.Id, customer.Id, CustomerEntryKind.WriteOff, Today, -amount, Short($"Written off: {why}"), null, journal, Now,
                actor.User.Id, idempotencyKey), $"{customer.Code} {customer.Name}: {Ledger.Rs(amount)} written off: {why}; journal {journal}.");
        }, cancellationToken);

    /// <summary>Everything that changed a customer's balance in a period, with the balance before and after.</summary>
    public async Task<CustomerStatement> GetStatementAsync(Guid customerId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        DemandRead();
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == customerId && c.OrganizationId == context.Organization.Id, cancellationToken)
            ?? throw new NotFoundException("The customer no longer exists.");
        var events = await EventsAsync(db, customerId, cancellationToken);
        var takenBack = events.Select(e => e.TakesBack).OfType<Guid>().ToHashSet();
        var balance = events.Where(e => e.Date < from).Sum(e => e.Change);
        var (broughtForward, lines) = (balance, new List<CustomerStatementLine>());
        foreach (var e in events.Where(e => e.Date >= from && e.Date <= to))
        {
            balance += e.Change;
            var canTakeBack = e.PaymentId is { } id && !takenBack.Contains(id);
            lines.Add(new CustomerStatementLine(e.Date, e.Kind, e.Number, e.Description, e.Change, balance, canTakeBack ? e.PaymentId : null));
        }

        return new CustomerStatement(new CustomerBalanceItem(customer.Id, customer.Code, customer.Name, customer.Phone, events.Sum(e => e.Change), customer.CreditLimit,
            events.Any(e => e.Kind == OpeningKind)), from, to, broughtForward, lines, balance);
    }

    /// <summary>How long ago the amounts customers owe were bought (payments settle the oldest first).</summary>
    public async Task<IReadOnlyList<CustomerAgeingRow>> GetAgeingAsync(CancellationToken cancellationToken = default)
    {
        DemandRead();
        await using var db = dbFactory.CreateDbContext();
        return await AgeingAsync(db, Today, cancellationToken);
    }

    /// <summary>The customers' balances must add up to the Customers account.</summary>
    public async Task<(decimal Ledgers, decimal Account)> ReconcileAsync(CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        var accounts = await Ledger.AccountsAsync(db, (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id, cancellationToken);
        return ((await EventsAsync(db, null, cancellationToken)).Sum(e => e.Change),
            (await Ledger.BalancesAsync(db, null, cancellationToken)).GetValueOrDefault(Ledger.ByCode(accounts, SystemAccounts.Customers).Id));
    }

    // ------------------------------------------------------------------ reading, shared with the reports

    private const string OpeningKind = "Opening balance";

    /// <summary>Every change of the balance of one customer (or of all), oldest first.</summary>
    internal static async Task<List<CustomerEvent>> EventsAsync(IAppDbContext db, Guid? customerId, CancellationToken cancellationToken)
    {
        var sales = await (
            from p in db.SalePayments.AsNoTracking()
            join s in db.Sales.AsNoTracking() on p.SaleId equals s.Id
            where p.Kind == PaymentKind.CustomerAccount && s.Status == DocumentStatus.Posted && s.CustomerId != null && (customerId == null || s.CustomerId == customerId)
            select new { CustomerId = s.CustomerId!.Value, s.BusinessDate, s.PostedAtUtc, s.Number, p.Amount }).ToListAsync(cancellationToken);
        var payments = await (
            from p in db.CustomerPayments.AsNoTracking()
            join m in db.PaymentMethods.IgnoreQueryFilters().AsNoTracking() on p.PaymentMethodId equals m.Id
            where p.Status == DocumentStatus.Posted && (customerId == null || p.CustomerId == customerId)
            select new { p.Id, p.CustomerId, p.PaymentDate, p.PostedAtUtc, p.Number, p.Amount, p.Reference, m.Name }).ToListAsync(cancellationToken);
        var returns = await db.SaleReturns.AsNoTracking()
            .Where(r => r.Status == DocumentStatus.Posted && r.RefundMethod == RefundMethod.StoreCredit && r.CustomerId != null && (customerId == null || r.CustomerId == customerId))
            .Select(r => new { CustomerId = r.CustomerId!.Value, r.BusinessDate, r.PostedAtUtc, r.Number, r.RefundPaid }).ToListAsync(cancellationToken);
        var entries = await db.CustomerAccountEntries.AsNoTracking().Where(e => customerId == null || e.CustomerId == customerId).ToListAsync(cancellationToken);
        return [.. sales.Select(s => new CustomerEvent(s.CustomerId, s.BusinessDate, s.PostedAtUtc!.Value, "Bought on credit", s.Number, "Bought on credit", s.Amount))
            .Concat(payments.Select(p => new CustomerEvent(p.CustomerId, p.PaymentDate, p.PostedAtUtc!.Value, "Payment", p.Number,
                $"Paid by {p.Name}" + (p.Reference is null ? string.Empty : $" ({p.Reference})"), -p.Amount, p.Id)))
            .Concat(returns.Select(r => new CustomerEvent(r.CustomerId, r.BusinessDate, r.PostedAtUtc!.Value, "Return", r.Number, "Return put on the account", -r.RefundPaid)))
            .Concat(entries.Select(e => new CustomerEvent(e.CustomerId, e.Date, e.RecordedAtUtc,
                e.Kind switch { CustomerEntryKind.OpeningBalance => OpeningKind, CustomerEntryKind.WriteOff => "Written off", _ => "Payment taken back" },
                e.JournalNumber, e.Description, e.Change, TakesBack: e.PaymentId)))
            .Where(e => e.Change != 0).OrderBy(e => e.Date).ThenBy(e => e.AtUtc)];
    }

    internal static async Task<List<CustomerAgeingRow>> AgeingAsync(IAppDbContext db, DateOnly asOf, CancellationToken cancellationToken)
    {
        var events = (await EventsAsync(db, null, cancellationToken)).Where(e => e.Date <= asOf).ToLookup(e => e.CustomerId);
        var ids = events.Select(g => g.Key).ToList();
        var customers = await db.Customers.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync(cancellationToken);
        var rows = new List<CustomerAgeingRow>();
        foreach (var customer in customers)
        {
            // A payment taken back and its correction cancel each other out.
            var list = events[customer.Id].ToList();
            var takenBack = list.Select(e => e.TakesBack).OfType<Guid>().ToHashSet();
            list.RemoveAll(e => e.TakesBack is not null || (e.PaymentId is { } id && takenBack.Contains(id)));
            var paid = -list.Where(e => e.Change < 0).Sum(e => e.Change);
            decimal d30 = 0, d60 = 0, d90 = 0, older = 0;
            foreach (var bought in list.Where(e => e.Change > 0))
            {
                var settled = Math.Min(paid, bought.Change);
                paid -= settled;
                var open = bought.Change - settled;
                switch (asOf.DayNumber - bought.Date.DayNumber)
                {
                    case <= 30: d30 += open; break;
                    case <= 60: d60 += open; break;
                    case <= 90: d90 += open; break;
                    default: older += open; break;
                }
            }

            if (d30 + d60 + d90 + older + paid != 0)
            {
                rows.Add(new CustomerAgeingRow(customer.Id, customer.Code, customer.Name, customer.Phone, d30, d60, d90, older, paid));
            }
        }

        return [.. rows.OrderByDescending(r => r.Older).ThenByDescending(r => r.Owed).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Saves one entry of a customer's account with its journal, in one transaction. Returns the journal number.</summary>
    private async Task<string> EntryAsync(Guid key, string auditAction,
        Func<IAppDbContext, BranchContext, Dictionary<string, Guid>, Actor, Guid, Task<(CustomerAccountEntry Entry, string Details)>> build, CancellationToken cancellationToken)
    {
        ExpenseService.CheckKey(key);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        if (await EntryByKeyAsync(db, key, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
            var (entry, details) = await build(db, context, accounts, actor, Guid.CreateVersion7());
            db.CustomerAccountEntries.Add(entry);
            AuditTrail.Record(db, Now, actor.Session, auditAction, nameof(CustomerAccountEntry), entry.Id.ToString(), details);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("{User} recorded {Kind} on a customer account, journal {Number}", actor.Session.Username, entry.Kind, entry.JournalNumber);
            return entry.JournalNumber;
        }
        catch (DomainException ex)
        {
            throw new AppValidationException(ex.Message, ex);
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            await using var fresh = dbFactory.CreateDbContext();
            return await EntryByKeyAsync(fresh, key, cancellationToken) ?? throw Busy(ex);
        }
    }

    private static Task<string?> EntryByKeyAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken) =>
        db.CustomerAccountEntries.AsNoTracking().Where(e => e.IdempotencyKey == key).Select(e => (string?)e.JournalNumber).FirstOrDefaultAsync(cancellationToken);

    private static async Task<CustomerPaymentResult?> PaymentByKeyAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken) =>
        await db.CustomerPayments.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == key && p.Status == DocumentStatus.Posted, cancellationToken) is { } payment
            ? new CustomerPaymentResult(payment.Id, payment.Number!, payment.Amount, await SaleService.CustomerBalanceAsync(db, payment.CustomerId, cancellationToken), true)
            : null;

    private static async Task<Customer> CustomerAsync(IAppDbContext db, BranchContext context, Guid id, CancellationToken cancellationToken) =>
        await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.OrganizationId == context.Organization.Id, cancellationToken)
            ?? throw new AppValidationException("Choose the customer.");

    private void CheckDate(DateOnly date)
    {
        if (date > Today || date < Today.AddYears(-10))
        {
            throw new AppValidationException("Check the date: it cannot be in the future.");
        }
    }

    private static string Short(string text) =>
        text.Length <= CustomerAccountEntry.DescriptionMaxLength ? text : text[..(CustomerAccountEntry.DescriptionMaxLength - 1)] + "…";

    private static AppValidationException Busy(Exception ex) => new("Someone else saved at the same moment. Nothing was recorded; please try again.", ex);
}

/// <summary>The ways money comes in through Accounts: from customers for what they owe, or for a gift card.</summary>
internal static class ReceiptMoney
{
    private static bool IsMoney(PaymentKind kind) => kind is PaymentKind.Cash or PaymentKind.Card or PaymentKind.BankTransfer or PaymentKind.MobileWallet;

    public static async Task<List<ReceiptOption>> OptionsAsync(IAppDbContext db, BranchContext context, CancellationToken cancellationToken)
    {
        var methods = await db.PaymentMethods.AsNoTracking().Where(m => m.OrganizationId == context.Organization.Id && m.IsActive
                && (m.UsedFor == PaymentUse.Sales || m.UsedFor == PaymentUse.Both)).OrderBy(m => m.SortOrder).ThenBy(m => m.Name).ToListAsync(cancellationToken);
        var open = await ShiftService.OpenHereAsync(db, context.Branch, cancellationToken);
        return [.. methods.Where(m => IsMoney(m.Kind)).Select(m => new ReceiptOption(m.Id, m.Name, m.Kind == PaymentKind.Cash, m.RequiresReference,
            m.Kind != PaymentKind.Cash ? null
                : open is null ? "Open a shift on the Cash and Shifts page first: the cash goes into the drawer."
                : $"Put the cash into the drawer of {open.Value.Counter.Name} (shift {open.Value.Shift.Number})."))];
    }

    public static async Task<(PaymentMethod Method, Guid AccountId)> ResolveAsync(IAppDbContext db, BranchContext context, Guid methodId, string? reference,
        CancellationToken cancellationToken)
    {
        var method = await db.PaymentMethods.AsNoTracking().SingleOrDefaultAsync(m => m.Id == methodId && m.OrganizationId == context.Organization.Id, cancellationToken);
        if (method is not { IsActive: true } || method.UsedFor is not (PaymentUse.Sales or PaymentUse.Both) || !IsMoney(method.Kind))
        {
            throw new AppValidationException("Choose how the customer paid.");
        }

        if (method.RequiresReference && string.IsNullOrWhiteSpace(reference))
        {
            throw new AppValidationException($"Type the {method.Name} reference (slip or transaction number).");
        }

        if (method.Kind == PaymentKind.Card && SalePayment.LooksLikeCardNumber(reference))
        {
            throw new AppValidationException("Do not type the card number. Type only the slip or approval number from the card machine.");
        }

        var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
        return (method, method.Kind == PaymentKind.Cash ? accounts[SystemAccounts.CashInShop] : method.AccountId ?? accounts[SaleService.DefaultAccount(method.Kind)]);
    }
}
